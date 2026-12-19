using System.Globalization;
using YRoute.Invoicing.Internal;

namespace YRoute.Invoicing.Edifact;

/// <summary>Writes an INVOIC D.96A / EAN008 message as segments, in the order of the message description.</summary>
internal static class EdifactWriter
{
    public static IReadOnlyList<Segment> Write(Invoice invoice, DateTimeOffset now)
    {
        var segments = new List<Segment>();
        void Add(string tag, params string?[][] elements) =>
            segments.Add(new Segment(tag, elements.Select(e => (IReadOnlyList<string>)e.Select(v => v ?? "").ToArray()).ToArray()));
        void Date(string qualifier, DateOnly? date)
        {
            if (date is { } d) Add("DTM", [qualifier, Text.Compact(d), "102"]);
        }
        void Amount(string qualifier, decimal? amount)
        {
            if (amount is { } a) Add("MOA", [qualifier, Text.Amount(a)]);
        }
        void Reference(string qualifier, string? id, DateOnly? date = null)
        {
            if (id is null) return;
            Add("RFF", [qualifier, id]);
            Date("171", date);
        }
        void Allowance(AllowanceCharge ac, string? sequence)
        {
            // Two code lists, two places: 5189 for the reason of an allowance, 7161 for the kind of service.
            var isReason = !ac.IsCharge && Allowances.IsAllowanceReason(ac.ReasonCode);
            Add("ALC", [ac.IsCharge ? "C" : "A"],
                [null, isReason ? ac.ReasonCode : null], [], [sequence], [isReason ? null : ac.ReasonCode, null, null, Cut(ac.Reason, 35)]);
            if (ac.Percent is { } percent) Add("PCD", ["3", Text.Number(percent)]);
            Amount("8", ac.Amount);
            Amount("25", ac.BaseAmount);
        }

        var envelope = invoice.Edifact ?? new EdifactEnvelope();
        var prepared = envelope.PreparedAt ?? now.DateTime;
        // At most 14 characters. The end of an invoice number varies, the beginning often does not.
        var control = envelope.ControlReference ?? (invoice.Number is { Length: > 14 } n ? n[^14..] : invoice.Number);
        var messageReference = envelope.MessageReference ?? "1";
        var (sender, senderQualifier) = Sender(invoice);
        var (recipient, recipientQualifier) = Recipient(invoice);
        Add("UNB", ["UNOC", "3"], [sender, senderQualifier], [recipient, recipientQualifier],
            [prepared.ToString("yyMMdd", CultureInfo.InvariantCulture), prepared.ToString("HHmm", CultureInfo.InvariantCulture)],
            [control], [], [envelope.ApplicationReference]);
        Add("UNH", [messageReference], ["INVOIC", "D", "96A", "UN", "EAN008"]);
        Add("BGM", [invoice.TypeCode], [invoice.Number], ["9"]);
        Date("137", invoice.IssueDate);
        Date("35", invoice.DeliveryDate);
        Date("194", invoice.PeriodStart);
        Date("206", invoice.PeriodEnd);
        foreach (var note in invoice.Notes)
        {
            foreach (var part in Wrap(note.Text, 70).Chunk(5))
                Add("FTX", [note.SubjectCode ?? "AAI"], [], [], part, [invoice.Language]);
        }

        Reference("YC1", invoice.BuyerReference);
        if (invoice.References.All(r => r.Kind != ReferenceKind.Order || r.Id != invoice.PurchaseOrderReference))
            Reference("ON", invoice.PurchaseOrderReference);
        Reference("VN", invoice.SalesOrderReference);
        Reference("CT", invoice.ContractReference);
        Reference("AEP", invoice.ProjectReference);
        foreach (var r in invoice.References) Reference(QualifierOf(r), r.Id, r.Date);

        WriteParty("BY", invoice.Buyer);
        WriteParty("IV", invoice.Invoicee);
        WriteParty("SU", invoice.Seller);
        WriteParty("DP", invoice.DeliveryParty);

        if (invoice.Taxes is [var only]) Tax(only.Category, only.Rate);
        Add("CUX", ["2", invoice.Currency, "4"]);
        if (invoice.Payment is { } payment)
        {
            if (payment.ValueDate is not null) { Add("PAT", ["3"]); Date("209", payment.ValueDate); }
            if (payment.DueDate is not null) { Add("PAT", ["3"]); Date("13", payment.DueDate); }
            foreach (var d in payment.CashDiscounts)
            {
                if (d.Days is { } days) Add("PAT", ["22"], ["6"], ["5", null, "D", days.ToString(CultureInfo.InvariantCulture)]);
                else Add("PAT", ["22"]);
                Date("12", d.Until);
                if (d.Percent is { } percent) Add("PCD", ["12", Text.Number(percent)]);
            }
        }
        if (invoice.DeliveryTerms is not null) Add("TOD", [], [], [invoice.DeliveryTerms]);
        for (var i = 0; i < invoice.AllowancesCharges.Count; i++)
            Allowance(invoice.AllowancesCharges[i], (i + 1).ToString(CultureInfo.InvariantCulture));

        for (var i = 0; i < invoice.Lines.Count; i++) WriteLine(invoice.Lines[i], i + 1);

        Add("UNS", ["S"]);
        if (invoice.Totals is { } t)
        {
            Amount("79", t.LineTotal);
            if (t.ChargeTotal is not null || t.AllowanceTotal is not null) Amount("131", (t.ChargeTotal ?? 0) - (t.AllowanceTotal ?? 0));
            Amount("125", t.NetTotal);
            Amount("124", t.TaxTotal);
            Amount("86", t.GrossTotal);
            Amount("113", t.Prepaid);
            if (t.Payable != t.GrossTotal) Amount("9", t.Payable);
        }
        foreach (var tax in invoice.Taxes)
        {
            Tax(tax.Category, tax.Rate);
            Amount("124", tax.TaxAmount);
            Amount("125", tax.TaxableAmount);
        }
        // UNH to UNT inclusive: UNB is not counted, UNT itself is.
        Add("UNT", [segments.Count.ToString(CultureInfo.InvariantCulture)], [messageReference]);
        Add("UNZ", ["1"], [control]);
        return segments;

        void Tax(string? category, decimal? rate) => Add("TAX", ["7"], ["VAT"], [], [], [null, null, null, Text.Number(rate)], [category]);

        void WriteParty(string qualifier, Party? party)
        {
            if (party is null) return;
            var a = party.Address;
            Add("NAD", [qualifier],
                party.Gln is not null ? [party.Gln, null, "9"] : party.Id is not null ? [party.Id, null, party.IdScheme is { Length: <= 3 } s ? s : "92"] : [],
                [], Wrap(party.Name, 35).Take(5).ToArray(),
                new[] { Cut(a?.Street, 35), Cut(a?.Additional, 35) },
                [Cut(a?.City, 35)], [Cut(a?.Region, 9)], [Cut(a?.PostalCode, 9)], [a?.CountryCode]);
            if (qualifier == "SU" && invoice.Payment is { Iban: not null } p)
                Add("FII", ["BK"], [p.Iban.Replace(" ", ""), Cut(p.AccountName, 35)], [p.Bic, null, null, null, null, null, Cut(p.BankName, 70)]);
            Reference("VA", party.VatId);
            Reference("FC", party.TaxNumber);
            Reference("XA", party.RegistrationId);
            if (party.Gln is not null) Reference(qualifier == "BY" ? "IT" : "API", party.Id);
            if (party.ElectronicAddressScheme == "EM")
            {
                Add("CTA"); // without a name: the address of the company
                Add("COM", [party.ElectronicAddress, "EM"]);
            }
            if (party.ContactName is null && party.ContactPhone is null && (party.ContactEmail is null || party.ElectronicAddressScheme == "EM")) return;
            Add("CTA", [], [null, Cut(party.ContactName, 35)]);
            if (party.ContactPhone is not null) Add("COM", [party.ContactPhone, "TE"]);
            if (party.ContactEmail is not null) Add("COM", [party.ContactEmail, "EM"]);
        }

        void WriteLine(InvoiceLine line, int number)
        {
            Add("LIN", [line.Id ?? number.ToString(CultureInfo.InvariantCulture)], [], line.Gtin is null ? [] : [line.Gtin, "EN"]);
            if (line.SellerItemId is not null) Add("PIA", ["1"], [line.SellerItemId, "SA"]);
            if (line.BuyerItemId is not null) Add("PIA", ["1"], [line.BuyerItemId, "BP"]);
            // Cut hard, not at words: the reader puts the parts back together without a space.
            foreach (var part in (line.Name ?? line.Description ?? "").Chunk(35).Select(c => new string(c)).Chunk(2))
                Add("IMD", ["A"], [], [null, null, null, part[0], part.ElementAtOrDefault(1)]);
            var unit = Units.ToEdifact(line.Unit);
            if (line.Quantity is { } q) Add("QTY", ["47", Text.Number(q), unit]);
            if (line.DeliveredQuantity is { } dq) Add("QTY", ["46", Text.Number(dq), unit]);
            foreach (var part in Wrap(line.Note, 70).Chunk(5)) Add("FTX", ["AAI"], [], [], part, [invoice.Language]);
            Amount("203", line.NetAmount);
            if (line.UnitPrice is { } price)
            {
                Add("PRI", line.PriceBaseQuantity is { } basis
                    ? ["AAA", Text.Number(price), null, null, Text.Number(basis), unit]
                    : ["AAA", Text.Number(price)]);
            }
            foreach (var r in line.References) Reference(QualifierOf(r), r.Id, r.Date);
            Tax(line.TaxCategory, line.TaxRate);
            Amount("124", line.TaxAmount);
            foreach (var ac in line.AllowancesCharges) Allowance(ac, null);
        }
    }

    public static (string? Id, string? Qualifier) Sender(Invoice invoice) =>
        invoice.Edifact?.Sender is { } id ? (id, invoice.Edifact.SenderQualifier) : (invoice.Seller?.Gln, "14");

    public static (string? Id, string? Qualifier) Recipient(Invoice invoice) =>
        invoice.Edifact?.Recipient is { } id ? (id, invoice.Edifact.RecipientQualifier) : (invoice.Buyer?.Gln, "14");

    private static string QualifierOf(DocumentReference r) => r.Qualifier ?? r.Kind switch
    {
        ReferenceKind.Order => "ON",
        ReferenceKind.DeliveryNote => "DQ",
        ReferenceKind.Invoice => "OI",
        _ => "ZZZ",
    };

    private static string? Cut(string? text, int length) => text is { } t && t.Length > length ? t[..length] : text;

    /// <summary>Splits at spaces; words longer than a line are cut.</summary>
    private static List<string> Wrap(string? text, int length)
    {
        var lines = new List<string>();
        foreach (var word in (text ?? "").Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)
                     .SelectMany(w => w.Chunk(length).Select(c => new string(c))))
        {
            if (lines.Count > 0 && lines[^1].Length + 1 + word.Length <= length) lines[^1] += " " + word;
            else lines.Add(word);
        }
        return lines;
    }
}
