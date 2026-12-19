using System.IO.Compression;
using System.Text;
using YRoute.Invoicing.Internal;

namespace YRoute.Invoicing.DsfinvK;

/// <summary>
/// Reads a DSFinV-K 2.x export: each sale ("Beleg") becomes one invoice. Orders, training and aborted transactions are
/// part of the export but no invoices, and are left out.
/// </summary>
internal static class DsfinvKReader
{
    private const long MaxFileSize = 512L * 1024 * 1024;

    public static bool IsExport(ReadOnlyMemory<byte> content)
    {
        try
        {
            using var zip = Open(content);
            return Find(zip, "transactions.csv") is not null && Find(zip, "lines.csv") is not null;
        }
        catch (InvalidDataException) { return false; }
    }

    public static IReadOnlyList<Invoice> Read(ReadOnlyMemory<byte> content)
    {
        using var zip = Open(content);
        var closings = ByKey(zip, "cashpointclosing.csv", Closing);
        var registers = ByKey(zip, "cashregister.csv", Closing);
        var rates = ByKey(zip, "vat.csv", Closing);
        var lines = ByKey(zip, "lines.csv", Receipt);
        var lineTaxes = ByKey(zip, "lines_vat.csv", r => (Receipt(r), r.Get("POS_ZEILE")));
        var taxes = ByKey(zip, "transactions_vat.csv", Receipt);
        var payments = ByKey(zip, "datapayment.csv", Receipt);
        var signatures = ByKey(zip, "transactions_tse.csv", Receipt);

        var invoices = Table(zip, "transactions.csv").Where(r => r.Get("BON_TYP") is null or "Beleg").Select(r =>
        {
            var key = Receipt(r);
            var closing = closings[Closing(r)].FirstOrDefault();
            var rateOf = rates[Closing(r)].ToLookup(v => v.Get("UST_SCHLUESSEL"), v => v.Num("UST_SATZ"));
            var tse = signatures[key].FirstOrDefault();
            var invoice = new Invoice
            {
                InvoiceNumber = r.Get("BON_NR") ?? r.Get("BON_ID"),
                InvoiceType = DocumentTypeCodes.Invoice,
                IssueDate = Text.Iso(r.Get("BON_ENDE") ?? r.Get("BON_START") ?? r.Get("Z_ERSTELLUNG")),
                CurrencyCode = registers[Closing(r)].FirstOrDefault()?.Get("KASSE_BASISWAEH_CODE") ?? "EUR",
                Seller = closing is null ? null : new Party
                {
                    Name = closing.Get("NAME"),
                    TaxRegistrations = TaxIds(closing.Get("USTID"), closing.Get("STNR")),
                    Address = Address(closing, ""),
                },
                Buyer = r.Get("KUNDE_NAME") is not { } customer ? null : new Party
                {
                    Name = customer,
                    PartyId = r.Get("KUNDE_ID"),
                    TaxRegistrations = TaxIds(r.Get("KUNDE_USTID"), null),
                    Address = Address(r, "KUNDE_"),
                },
                CashRegister = new CashRegisterData
                {
                    RegisterId = r.Get("Z_KASSE_ID"),
                    ClosingNumber = r.Get("Z_NR"),
                    ReceiptId = r.Get("BON_ID"),
                    ReceiptType = r.Get("BON_TYP"),
                    TseTransactionNumber = tse?.Get("TSE_TANR"),
                    TseStart = tse?.Get("TSE_TA_START"),
                    TseEnd = tse?.Get("TSE_TA_ENDE"),
                    TseSignature = tse?.Get("TSE_TA_SIG"),
                },
                LineItems = lines[key].SelectMany(l => ReadLine(l, lineTaxes[(key, l.Get("POS_ZEILE"))].ToList(), rateOf)).ToList(),
                TaxSummaries = taxes[key].Select(t =>
                {
                    var (category, rate) = Tax(t.Get("UST_SCHLUESSEL"), rateOf);
                    return new TaxSummary
                    {
                        Category = category ?? "",
                        Rate = rate ?? 0,
                        TaxableAmount = Round(t.Num("BON_NETTO")) ?? 0,
                        TaxAmount = Round(t.Num("BON_UST")) ?? 0,
                    };
                }).ToList(),
            };
            invoice.AddNote(r.Get("BON_NOTIZ"));

            var tax = invoice.Taxes().Sum(t => t.TaxAmount);
            var net = invoice.Taxes().Count > 0 ? invoice.Taxes().Sum(t => t.TaxableAmount) : invoice.Lines().Sum(l => l.NetAmount ?? 0);
            var gross = Round(r.Num("UMS_BRUTTO")) ?? net + tax;
            // "Keine" means: not paid at the till.
            var paid = Round(payments[key].Where(p => p.Get("ZAHLART_TYP") != "Keine").Sum(p => p.Num("BASISWAEH_BETRAG") ?? 0)) ?? 0;
            invoice.Totals = new InvoiceTotals
            {
                LineNetTotal = invoice.Lines().Sum(l => l.NetAmount ?? 0),
                TaxExclusiveAmount = net,
                TaxTotal = tax,
                TaxInclusiveAmount = gross,
                PrepaidAmount = paid,
                PayableAmount = gross - paid,
            };
            return invoice;
        }).ToList();
        return invoices.Count > 0 ? invoices : throw new InvoiceFormatException("The DSFinV-K export holds no sales.");
    }

    /// <summary>One line per VAT key: a set menu may contain food and drinks at different rates.</summary>
    private static IEnumerable<LineItem> ReadLine(Row line, List<Row> taxes, ILookup<string?, decimal?> rateOf)
    {
        for (var i = 0; i < taxes.Count; i++)
        {
            var (category, rate) = Tax(taxes[i].Get("UST_SCHLUESSEL"), rateOf);
            var quantity = line.Num("MENGE") is { } q and not 0 ? q : 1;
            var net = taxes[i].Num("POS_NETTO");
            yield return new LineItem
            {
                Id = taxes.Count == 1 ? line.Get("POS_ZEILE") ?? "1" : $"{line.Get("POS_ZEILE")}.{i + 1}",
                Name = line.Get("ARTIKELTEXT") ?? line.Get("GV_NAME") ?? line.Get("GV_TYP"),
                ArticleNumber = line.Get("ART_NR"),
                Gtin = line.Get("GTIN"),
                Quantity = quantity,
                Unit = line.Get("EINHEIT"),
                // The export states gross prices only; the net price follows from the net amount of the line.
                UnitPrice = net is { } n ? Math.Round(n / quantity, 6) : null,
                NetAmount = Round(net),
                Tax = LineTax(category, rate, Round(taxes[i].Num("POS_UST")), taxes[i].Get("UST_SCHLUESSEL")),
            };
        }
    }

    private static LineItemTax? LineTax(string? category, decimal? rate, decimal? amount, string? key)
    {
        var tax = ModelAccess.LineTax(category, rate, amount);
        if (tax is not null && int.TryParse(key, out var code)) tax.TaxCode = code;
        return tax;
    }

    private static List<TaxRegistration>? TaxIds(string? vatId, string? taxNumber)
    {
        var party = new Party();
        party.SetTaxId(TaxRegistration.Vat, vatId);
        party.SetTaxId(TaxRegistration.TaxNumber, taxNumber);
        return party.TaxRegistrations;
    }

    /// <summary>
    /// The rates are part of the export (vat.csv). The fixed meaning of the keys is only used when that file is missing;
    /// key 3 (farmers, § 24 UStG) has changed almost every year and is not guessed.
    /// </summary>
    private static (string? Category, decimal? Rate) Tax(string? key, ILookup<string?, decimal?> rateOf) => key switch
    {
        "5" => (TaxCategories.NotSubject, 0),
        "6" => (TaxCategories.Exempt, 0),
        _ when (rateOf[key].FirstOrDefault() ?? key switch { "1" => 19m, "2" => 7m, "4" => 5.5m, _ => null }) is { } rate =>
            (rate > 0 ? TaxCategories.Standard : null, rate),
        _ => (null, null),
    };

    private static Address Address(Row r, string prefix) => new()
    {
        Street = r.Get(prefix + "STRASSE"),
        PostalCode = r.Get(prefix + "PLZ"),
        City = r.Get(prefix + "ORT"),
        // ISO 3166-1 alpha-3 in the export, alpha-2 in invoices.
        CountryCode = r.Get(prefix + "LAND") is { Length: 3 } code
            ? System.Globalization.CultureInfo.GetCultures(System.Globalization.CultureTypes.SpecificCultures)
                .Select(c => new System.Globalization.RegionInfo(c.Name))
                .FirstOrDefault(x => x.ThreeLetterISORegionName.Equals(code, StringComparison.OrdinalIgnoreCase))?.TwoLetterISORegionName
            : r.Get(prefix + "LAND"),
    };

    private static decimal? Round(decimal? value) => value is { } v ? Math.Round(v, 2, MidpointRounding.AwayFromZero) : null;

    private static (string?, string?) Closing(Row r) => (r.Get("Z_KASSE_ID"), r.Get("Z_NR"));
    private static (string?, string?, string?) Receipt(Row r) => (r.Get("Z_KASSE_ID"), r.Get("Z_NR"), r.Get("BON_ID"));

    private static ILookup<TKey, Row> ByKey<TKey>(ZipArchive zip, string file, Func<Row, TKey> key) => Table(zip, file).ToLookup(key);

    private static ZipArchive Open(ReadOnlyMemory<byte> content) => new(new MemoryStream(content.ToArray()), ZipArchiveMode.Read);

    private static ZipArchiveEntry? Find(ZipArchive zip, string file) =>
        zip.Entries.FirstOrDefault(e => e.Name.Equals(file, StringComparison.OrdinalIgnoreCase));

    private static List<Row> Table(ZipArchive zip, string file)
    {
        if (Find(zip, file) is not { } entry) return [];
        if (entry.Length > MaxFileSize) throw new InvoiceFormatException($"{file} is larger than {MaxFileSize / 1024 / 1024} MB.");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        var records = Records(reader.ReadToEnd());
        if (records.Count == 0) return [];
        var columns = records[0].Select((name, i) => (name.Trim(), i)).ToDictionary(x => x.Item1, x => x.i, StringComparer.OrdinalIgnoreCase);
        return records.Skip(1).Select(values => new Row(columns, values)).ToList();
    }

    private static List<List<string>> Records(string text)
    {
        var records = new List<List<string>>();
        var record = new List<string>();
        var value = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') value.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { value.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c == ';') { record.Add(value.ToString()); value.Clear(); }
            else if (c == '\n') End();
            else if (c != '\r') value.Append(c);
        }
        End();
        return records;

        void End()
        {
            record.Add(value.ToString());
            value.Clear();
            if (record.Count > 1 || record[0].Length > 0) records.Add(record);
            record = [];
        }
    }

    private sealed class Row(Dictionary<string, int> columns, List<string> values)
    {
        public string? Get(string column) => columns.TryGetValue(column, out var i) && i < values.Count ? Text.Clean(values[i]) : null;
        /// <summary>Decimal comma; some registers also write dots between the thousands.</summary>
        public decimal? Num(string column) => Get(column) is { } v
            ? Text.Decimal(v.Contains(',') ? v.Replace(".", "") : v) ?? throw new InvoiceFormatException($"{column} is no number: {v}")
            : null;
    }
}
