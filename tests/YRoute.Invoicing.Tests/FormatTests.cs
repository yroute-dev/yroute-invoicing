using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using UglyToad.PdfPig;

namespace YRoute.Invoicing.Tests;

public class FormatTests
{
    private static string Utf8(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    [Fact]
    public void Unknown_files_are_refused()
    {
        foreach (var text in new[] { "", "hello", "<html/>", "<?xml version=\"1.0\"?><a><b></a>" })
            Assert.Throws<InvoiceFormatException>(() => InvoiceConverter.DetectFormat(Encoding.UTF8.GetBytes(text)));
    }

    [Fact]
    public async Task Json_that_is_no_invoice_is_refused() => await Assert.ThrowsAsync<InvoiceFormatException>(() => Samples.Read("{\"a\":1}"));

    [Fact]
    public async Task External_entities_are_not_resolved() => await Assert.ThrowsAsync<InvoiceFormatException>(() => Samples.Read(
        "<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///c:/windows/win.ini\">]><Invoice xmlns=\"urn:oasis:names:specification:ubl:schema:xsd:Invoice-2\">&e;</Invoice>"));

    [Theory]
    [InlineData(InvoiceFormat.XRechnungUbl)]
    [InlineData(InvoiceFormat.XRechnungCii)]
    public void Reduced_rate_is_category_s_in_en16931_and_stays_aa_in_edifact(InvoiceFormat format)
    {
        var invoice = Samples.Invoice();
        (invoice.LineItems![1].Tax!.Category, invoice.TaxSummaries![1].Category) = ("AA", "AA");
        Assert.DoesNotContain(">AA<", Utf8(Samples.Write(format, invoice)));
        Assert.Contains("TAX+7+VAT+++:::7+AA'", Encoding.Latin1.GetString(Samples.Write(InvoiceFormat.Edifact, invoice)));
    }

    [Fact]
    public async Task Vat_scheme_vat_is_read_as_va()
    {
        var xml = Utf8(Samples.Write(InvoiceFormat.ZugferdXml)).Replace("schemeID=\"VA\">DE123456789", "schemeID=\"VAT\">DE 123 456 789");
        Assert.Equal("DE123456789", (await Samples.Read(xml)).Seller!.VatId);
    }

    [Fact]
    public async Task Unknown_tax_category_is_kept_and_reported()
    {
        var invoice = await Samples.Read(Utf8(Samples.Write(InvoiceFormat.XRechnungUbl)).Replace("<cbc:ID>S</cbc:ID>", "<cbc:ID>Q</cbc:ID>"));
        Assert.Equal("Q", invoice.TaxSummaries![0].Category);
        Assert.Contains(InvoiceValidator.CheckTarget(invoice, InvoiceFormat.ZugferdXml), i => i.Code == "UNKNOWN_TAX_CATEGORY");
    }

    [Fact]
    public void Zugferd_is_a_pdf_with_readable_text_and_the_xml()
    {
        var invoice = Samples.Invoice();
        for (var i = 3; i < 90; i++)
            invoice.LineItems!.Add(new LineItem { Id = $"{i}", Name = $"Artikel {i}", Quantity = 1, Unit = "H87", UnitPrice = 0, NetAmount = 0, Tax = new LineItemTax { Category = "S", Rate = 19 } });
        var bytes = Samples.Write(InvoiceFormat.Zugferd, invoice);
        if (Environment.GetEnvironmentVariable("INVOICING_ARTIFACTS") is { } folder) File.WriteAllBytes(Path.Combine(folder, "zugferd-long.pdf"), bytes);

        using var pdf = PdfDocument.Open(bytes);
        var text = string.Join(" ", pdf.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));
        Assert.True(pdf.NumberOfPages > 1);
        Assert.Contains("RE-2026-0042", text);
        Assert.Contains("Käufer & Söhne KG", text);
        Assert.Contains("103,21 EUR", text);
        Assert.Contains("Artikel 89", text);
        Assert.Contains($"Seite 1 von {pdf.NumberOfPages}", text);
        Assert.True(pdf.TryGetXmpMetadata(out var xmp));
        Assert.Contains("EN 16931", XDocument.Parse(Utf8(xmp.GetXmlBytes().ToArray()).Trim('\uFEFF')).ToString());
        Assert.True(bytes.Length < 100_000, $"{bytes.Length} bytes: the fonts are not subset");
    }

    [Fact]
    public void Characters_the_font_lacks_do_not_break_the_pdf()
    {
        var invoice = Samples.Invoice();
        invoice.LineItems![0].Name = "日本 \u0001 " + new string('x', 400);
        Assert.NotEmpty(Samples.Write(InvoiceFormat.Zugferd, invoice));
    }

    [Fact]
    public void Csv_has_a_row_per_line_and_no_formulas()
    {
        var invoice = Samples.Invoice();
        invoice.LineItems![0].Name = "=HYPERLINK(\"http://x\";\"y\")";
        var bytes = Samples.Write(InvoiceFormat.Csv, invoice);
        var rows = Utf8(bytes[3..]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal(3, rows.Length);
        Assert.StartsWith("Rechnungsnummer;", rows[0]);
        Assert.Contains("\"'=HYPERLINK(\"\"http://x\"\";\"\"y\"\")\"", rows[1]);
        Assert.Contains(";2.5;KGM;12.345;27.78;19;", rows[1]);
    }

    [Fact]
    public void Excel_has_three_sheets_with_real_numbers()
    {
        var bytes = Samples.Write(InvoiceFormat.Excel);
        if (Environment.GetEnvironmentVariable("INVOICING_ARTIFACTS") is { } folder) File.WriteAllBytes(Path.Combine(folder, "invoice.xlsx"), bytes);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        string Part(string name) { using var r = new StreamReader(zip.GetEntry(name)!.Open()); return r.ReadToEnd(); }

        Assert.Equal(["Kopfdaten", "Positionen", "Steuern"], XDocument.Parse(Part("xl/workbook.xml")).Descendants().Where(e => e.Name.LocalName == "sheet").Select(e => (string)e.Attribute("name")!));
        Assert.Contains("<v>12.345</v>", Part("xl/worksheets/sheet2.xml"));
        Assert.Contains("<v>46053</v>", Part("xl/worksheets/sheet1.xml")); // 31 January 2026
    }

    [Fact]
    public async Task Dsfinvk_sales_become_invoices()
    {
        var content = Zip(
            ("transactions.csv", """"
                "Z_KASSE_ID";"Z_ERSTELLUNG";"Z_NR";"BON_ID";"BON_NR";"BON_TYP";"BON_START";"BON_ENDE";"UMS_BRUTTO";"KUNDE_NAME";"KUNDE_LAND"
                "K1";"2026-01-31T22:00:00";1;"a";101;"Beleg";"2026-01-31T12:00:00";"2026-01-31T12:30:00";21,40;"Gast; ""Stamm""";"DEU"
                "K1";"2026-01-31T22:00:00";1;"b";102;"AVBestellung";"2026-01-31T13:00:00";"2026-01-31T13:30:00";5,00;"";""
                "K2";"2026-01-31T22:00:00";1;"a";7;"Beleg";"2026-01-31T14:00:00";"2026-01-31T14:30:00";10,00;"";""
                """"),
            ("lines.csv", """
                Z_KASSE_ID;Z_NR;BON_ID;POS_ZEILE;ARTIKELTEXT;GV_TYP;ART_NR;MENGE;EINHEIT;STK_BR
                K1;1;a;1;Mittagsmenü;Umsatz;M1;2,000;Stk;10,70
                K2;1;a;1;Gutschein;MehrzweckgutscheinKauf;;1;;10,00
                """),
            ("lines_vat.csv", """
                Z_KASSE_ID;Z_NR;BON_ID;POS_ZEILE;UST_SCHLUESSEL;POS_BRUTTO;POS_NETTO;POS_UST
                K1;1;a;1;2;10,70;10,00000;0,70000
                K1;1;a;1;1;10,70;8,99160;1,70840
                K2;1;a;1;5;10,00;10,00000;0,00000
                """),
            ("transactions_vat.csv", """
                Z_KASSE_ID;Z_NR;BON_ID;UST_SCHLUESSEL;BON_BRUTTO;BON_NETTO;BON_UST
                K1;1;a;2;10,70;10,00000;0,70000
                K1;1;a;1;10,70;8,99160;1,70840
                K2;1;a;5;10,00;10,00000;0,00000
                """),
            ("datapayment.csv", """
                Z_KASSE_ID;Z_NR;BON_ID;ZAHLART_TYP;BASISWAEH_BETRAG
                K1;1;a;Bar;21,40
                K2;1;a;Keine;10,00
                """),
            ("cashpointclosing.csv", """
                Z_KASSE_ID;Z_NR;NAME;STRASSE;PLZ;ORT;LAND;STNR;USTID
                K1;1;Gasthaus Muster;Weg 1;80331;München;DEU;123/456;DE123456789
                """),
            ("transactions_tse.csv", "Z_KASSE_ID;Z_NR;BON_ID;TSE_TANR;TSE_TA_SIG\nK1;1;a;55;SIG=="));

        var invoices = await new InvoiceConverter().ReadAllAsync(content);

        Assert.Equal(InvoiceFormat.DsfinvK, InvoiceConverter.DetectFormat(content));
        Assert.Equal(["101", "7"], invoices.Select(i => i.InvoiceNumber));
        var first = invoices[0];
        Assert.Equal(("Gasthaus Muster", "DE", "Gast; \"Stamm\""), (first.Seller!.Name, first.Seller.Address!.CountryCode, first.Buyer!.Name));
        Assert.Equal([("1.1", 7m, 10m, 5m), ("1.2", 19m, 8.99m, 4.4958m)], first.LineItems!.Select(l => (l.Id, l.Tax!.Rate, l.NetAmount!.Value, l.UnitPrice!.Value)));
        Assert.Equal((18.99m, 2.41m, 21.4m, 0m), (first.Totals!.TaxExclusiveAmount, first.Totals.TaxTotal, first.Totals.TaxInclusiveAmount, first.Totals.PayableAmount));
        Assert.Equal(("55", "SIG=="), (first.CashRegister!.TseTransactionNumber, first.CashRegister.TseSignature));
        Assert.DoesNotContain(InvoiceValidator.Validate(first), i => i.Severity == IssueSeverity.Error);
        // Key 5 is "not subject to VAT", and a sale on account is still to be paid.
        Assert.Equal((TaxCategories.NotSubject, 10m), (invoices[1].LineItems!.Single().Tax!.Category, invoices[1].Totals!.PayableAmount));
    }

    [Fact]
    public async Task Dsfinvk_amounts_may_have_thousands_separators()
    {
        static byte[] Export(string gross) => Zip(
            ("transactions.csv", $"Z_KASSE_ID;Z_NR;BON_ID;BON_NR;BON_TYP;UMS_BRUTTO\nK1;1;a;1;Beleg;{gross}"),
            ("lines.csv", "Z_KASSE_ID;Z_NR;BON_ID;POS_ZEILE;ARTIKELTEXT;MENGE\nK1;1;a;1;Feier;1,000"),
            ("lines_vat.csv", "Z_KASSE_ID;Z_NR;BON_ID;POS_ZEILE;UST_SCHLUESSEL;POS_NETTO;POS_UST\nK1;1;a;1;1;1.000,00000;190,00000"),
            ("transactions_vat.csv", "Z_KASSE_ID;Z_NR;BON_ID;UST_SCHLUESSEL;BON_NETTO;BON_UST\nK1;1;a;1;1.000,00000;190,00000"),
            ("vat.csv", "Z_KASSE_ID;Z_NR;UST_SCHLUESSEL;UST_SATZ\nK1;1;1;19,00"));

        var invoice = await Samples.Read(Export("1.190,00"));
        Assert.Equal((1190m, 1000m, 19m), (invoice.Totals!.TaxInclusiveAmount, invoice.LineItems![0].NetAmount, invoice.LineItems![0].Tax!.Rate));
        // An unreadable amount is an error, not an empty field.
        await Assert.ThrowsAsync<InvoiceFormatException>(() => Samples.Read(Export("abc")));
    }

    private static byte[] Zip(params (string Name, string Content)[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(content));
            }
        }
        return stream.ToArray();
    }
}
