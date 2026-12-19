using System.Globalization;

namespace YRoute.Invoicing.Internal;

/// <summary>The readable side of a ZUGFeRD invoice: a plain German A4 layout with everything the XML says.</summary>
internal static class InvoicePdf
{
    private const double Left = 56, Right = PdfA3Writer.Width - 45, Top = 60, Bottom = PdfA3Writer.Height - 70;

    // Right edges of the numeric columns.
    private const double QuantityRight = 340, PriceRight = 435, TaxRight = 472;

    // Set by hand: servers often run without culture data.
    private static readonly NumberFormatInfo German = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = ".", NumberGroupSizes = [3] };

    public static byte[] Create(Invoice invoice, byte[] xml, DateTimeOffset now, string? title)
    {
        title ??= invoice.InvoiceType switch
        {
            DocumentTypeCodes.Partial => "Teilrechnung",
            DocumentTypeCodes.CreditNote => "Gutschrift (Rechnungskorrektur)",
            DocumentTypeCodes.Corrected => "Rechnungskorrektur",
            DocumentTypeCodes.Prepayment => "Anzahlungsrechnung",
            DocumentTypeCodes.SelfBilled => "Gutschrift (Gutschriftverfahren)",
            _ => "Rechnung",
        };
        var page = new Layout();
        Head(page, invoice, title);
        Lines(page, invoice);
        Totals(page, invoice);
        PaymentInfo(page, invoice);
        foreach (var note in invoice.AllNotes()) page.Paragraph(note.Text);
        page.Footer($"{title} {invoice.InvoiceNumber}");
        return page.Pdf.Build($"{title} {invoice.InvoiceNumber}", invoice.Seller?.Name ?? "", xml, now);
    }

    private static void Head(Layout page, Invoice invoice, string title)
    {
        var (seller, buyer) = (invoice.Seller, invoice.Buyer);
        page.Write(Left, seller?.Name, 13, bold: true);
        page.Y += 13;
        foreach (var line in new[] { seller?.TradingName, OneLine(seller?.Address), Join(" · ", seller?.ContactName, seller?.ContactPhone, seller?.ContactEmail),
                     Join(" · ", Label("USt-IdNr.", seller?.VatId), Label("Steuernummer", seller?.TaxNumber), seller?.RegistrationId), seller?.Description })
            page.Paragraph(line, 8, gap: 0);

        page.Y = Math.Max(page.Y + 24, 150);
        var start = page.Y;
        foreach (var line in new[] { buyer?.Name, buyer?.TradingName, buyer?.Address?.Street, buyer?.Address?.Additional,
                     Join(" ", buyer?.Address?.PostalCode, buyer?.Address?.City), buyer?.Address?.CountryCode, Label("USt-IdNr.", buyer?.VatId) })
            page.Paragraph(line, 10, gap: 0, right: 310);

        var end = page.Y;
        page.Y = start;
        foreach (var (label, value) in new (string, string?)[]
                 {
                     ("Nummer", invoice.InvoiceNumber), ("Datum", Date(invoice.IssueDate)), ("Lieferdatum", Join(" – ", Date(invoice.DeliveryDate), Date(invoice.DeliveryDateEnd))),
                     ("Zeitraum", Join(" – ", Date(invoice.BillingPeriodStart), Date(invoice.BillingPeriodEnd))), ("Kundennummer", buyer?.PartyId),
                     ("Bestellung", invoice.PurchaseOrderReference), ("Auftrag", invoice.SalesOrderReference), ("Vertrag", invoice.ContractReference),
                     ("Projekt", invoice.ProjectReference), ("Käuferreferenz", invoice.RoutingId),
                     ("Bezug", Join(", ", invoice.Documents().Where(r => r.IsInvoice).Select(r => r.DocumentId).ToArray())),
                 })
        {
            if (value is null) continue;
            page.Write(330, label, 9);
            page.Paragraph(value, 9, gap: 0, left: 415);
        }

        page.Y = Math.Max(page.Y, end) + 26;
        page.Write(Left, title, 15, bold: true);
        page.Y += 22;
        if (invoice.DeliveryParty is { Name: not null } or { Address: not null })
            page.Paragraph("Lieferung an: " + Join(", ", invoice.DeliveryParty.Name, OneLine(invoice.DeliveryParty.Address)), 9);
    }

    private static void Lines(Layout page, Invoice invoice)
    {
        page.OnNewPage = () => Header(page);
        Header(page);
        for (var i = 0; i < invoice.Lines().Count; i++)
        {
            var line = invoice.Lines()[i];
            var ids = Join(" · ", Label("Art.-Nr.", line.ArticleNumber), Label("Ihre Art.-Nr.", line.BuyerReference), Label("GTIN", line.Gtin));
            page.Reserve(ids is null ? 14 : 26);
            page.Write(Left, line.Id ?? (i + 1).ToString(CultureInfo.InvariantCulture), 9);
            page.Write(QuantityRight, Join(" ", Number(line.Quantity), Unit(line.Unit)), 9, right: true);
            page.Write(PriceRight, Join(" / ", Number(line.UnitPrice, 2), line.PriceBaseQuantity is null or 1 ? null : Number(line.PriceBaseQuantity)), 9, right: true);
            page.Write(TaxRight, line.TaxRate() is null ? null : Number(line.TaxRate()) + " %", 9, right: true);
            page.Write(Right, Number(line.NetAmount, 2), 9, right: true);
            page.Paragraph(line.Name ?? line.Description, 9, gap: 0, left: 84, right: 280);
            foreach (var text in new[] { ids, line.Name is null ? null : line.Description, line.Note })
                page.Paragraph(text, 7.5, gap: 0, left: 84, right: 280);
            foreach (var ac in line.Allowances()) page.Paragraph(Describe(ac) + ": " + Signed(ac), 7.5, gap: 0, left: 84, right: 280);
            page.Y += 5;
        }
        page.OnNewPage = null;
        page.Pdf.Line(Left, Right, page.Y - 6);
        page.Y += 8;

        static void Header(Layout page)
        {
            page.Write(Left, "Pos.", 8, bold: true);
            page.Write(84, "Bezeichnung", 8, bold: true);
            page.Write(QuantityRight, "Menge", 8, bold: true, right: true);
            page.Write(PriceRight, "Einzelpreis", 8, bold: true, right: true);
            page.Write(TaxRight, "USt.", 8, bold: true, right: true);
            page.Write(Right, "Netto", 8, bold: true, right: true);
            page.Pdf.Line(Left, Right, page.Y + 4);
            page.Y += 17;
        }
    }

    private static void Totals(Layout page, Invoice invoice)
    {
        if (invoice.Totals is not { } t) return;
        var rows = new List<(string Label, string? Value, bool Bold)>();
        if (invoice.Allowances().Count > 0) rows.Add(("Summe der Positionen", Number(t.LineNetTotal, 2), false));
        rows.AddRange(invoice.Allowances().Select(ac => (Describe(ac), (string?)Signed(ac), false)));
        rows.Add(("Summe netto", Number(t.TaxExclusiveAmount, 2), false));
        rows.AddRange(invoice.Taxes().Select(x => ($"USt. {Number(x.Rate)} % auf {Number(x.TaxableAmount, 2)}", Number(x.TaxAmount, 2), false)));
        rows.Add(("Gesamtbetrag", Number(t.TaxInclusiveAmount, 2), true));
        if (t.PrepaidAmount is not (null or 0)) rows.Add(("Bereits gezahlt", Number(-t.PrepaidAmount, 2), false));
        if (t.RoundingAmount is not (null or 0)) rows.Add(("Rundung", Number(t.RoundingAmount, 2), false));
        if (t.PayableAmount != t.TaxInclusiveAmount) rows.Add(("Zahlbetrag", Number(t.PayableAmount, 2), true));

        page.Reserve(13 * rows.Count);
        foreach (var (label, value, bold) in rows)
        {
            page.Write(Right, value is null ? null : $"{value} {invoice.CurrencyCode}", 9.5, bold, right: true);
            page.Paragraph(label, 9.5, gap: 0, left: 300, right: Right - 85, bold: bold);
        }
        page.Y += 10;
        foreach (var tax in invoice.Taxes()) page.Paragraph(tax.ExemptionReason);
    }

    private static void PaymentInfo(Layout page, Invoice invoice)
    {
        if (invoice.Payment is not { } p) return;
        if (Date(p.Terms?.DueDate) is { } due) page.Paragraph($"Zahlbar bis {due}.", gap: 2);
        page.Paragraph(p.Terms?.Description, gap: 2);
        foreach (var d in p.Discounts().Where(d => d.Percent > 0))
        {
            var until = Skonto.DaysOf(d, invoice) is { } days && d.DiscountDate is null ? $"innerhalb von {days} Tagen" : $"bis {Date(d.DiscountDate)}";
            page.Paragraph($"{Number(d.Percent)} % Skonto bei Zahlung {until}.", gap: 2);
        }
        if (PaymentMeans.IsDirectDebit(p.MeansCode))
            page.Paragraph(Join(" · ", "Zahlung per Lastschrift", Label("von IBAN", p.DebitedIban), Label("Mandatsreferenz", p.MandateReference), Label("Gläubiger-ID", p.CreditorId)), gap: 2);
        else if (PaymentMeans.IsCard(p.MeansCode))
            page.Paragraph(Join(" · ", "Zahlung per Karte", p.CardNumber, p.CardHolder), gap: 2);
        else
            page.Paragraph(Join(" · ", Label("IBAN", p.BankAccount?.Iban), Label("BIC", p.BankAccount?.Bic), p.BankAccount?.BankName, Label("Kontoinhaber", p.BankAccount?.AccountName)), gap: 2);
        page.Paragraph(Label("Verwendungszweck", invoice.Remittance()), gap: 2);
        page.Y += 6;
    }

    private static string Describe(AllowanceOrCharge ac) =>
        (ac.Reason ?? (ac.IsCharge ? "Zuschlag" : "Nachlass")) + (ac.Percent is { } p ? $" ({Number(p)} %)" : "");

    private static string Signed(AllowanceOrCharge ac) => (ac.IsCharge ? "" : "−") + Number(ac.Amount ?? 0, 2);

    private static string? Number(decimal? value, int minimumDecimals = 0) =>
        value?.ToString(minimumDecimals == 2 ? "#,0.00####" : "#,0.######", German).Replace("-", "−");

    private static string? Date(string? date) => Internal.Text.Date(date)?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    private static string? Label(string label, string? value) => value is null ? null : $"{label} {value}";

    private static string? Join(string separator, params string?[] parts) =>
        Internal.Text.Clean(string.Join(separator, parts.Where(p => !string.IsNullOrWhiteSpace(p))));

    private static string? OneLine(Address? a) => a is null ? null : Join(", ", a.Street, a.Additional, Join(" ", a.PostalCode, a.City), a.CountryCode);

    private static string Unit(string? unit) => Units.ToCode(unit) switch
    {
        "H87" => "Stk.", "C62" => "", "HUR" => "Std.", "DAY" => "Tage", "MON" => "Monate", "KGM" => "kg", "GRM" => "g", "TNE" => "t", "MTR" => "m",
        "KMT" => "km", "MTK" => "m²", "MTQ" => "m³", "LTR" => "l", "KWH" => "kWh", "LS" => "pausch.", var other => other,
    };

    /// <summary>A pen that moves down the page and starts a new one when needed.</summary>
    private sealed class Layout
    {
        public Layout() => Pdf.AddPage();

        public PdfA3Writer Pdf { get; } = new();
        public double Y { get; set; } = Top;
        public Action? OnNewPage { get; set; }

        public void Reserve(double height)
        {
            if (Y + height <= Bottom) return;
            Pdf.AddPage();
            Y = Top;
            OnNewPage?.Invoke();
        }

        public void Write(double x, string? text, double size, bool bold = false, bool right = false) => Pdf.Text(x, Y, text ?? "", size, bold, right);

        public void Paragraph(string? text, double size = 9, double gap = 6, double left = Left, double right = Right, bool bold = false)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            foreach (var line in text.ReplaceLineEndings("\n").Split('\n').SelectMany(l => Wrap(l, size, right - left, bold)))
            {
                Reserve(size);
                Write(left, line, size, bold);
                Y += size * 1.35;
            }
            Y += gap;
        }

        public void Footer(string text)
        {
            for (var i = 0; i < Pdf.PageCount; i++)
            {
                Pdf.Text(Left, PdfA3Writer.Height - 36, text, 7.5, page: i);
                Pdf.Text(Right, PdfA3Writer.Height - 36, $"Seite {i + 1} von {Pdf.PageCount}", 7.5, right: true, page: i);
            }
        }

        private static IEnumerable<string> Wrap(string text, double size, double width, bool bold)
        {
            var line = "";
            foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Length > 0 && PdfA3Writer.Measure($"{line} {word}", size, bold) > width)
                {
                    yield return line;
                    line = "";
                }
                line = line.Length == 0 ? word : $"{line} {word}";
                while (PdfA3Writer.Measure(line, size, bold) > width && line.Length > 1)
                {
                    var length = line.Length - 1;
                    while (length > 1 && PdfA3Writer.Measure(line[..length], size, bold) > width) length--;
                    if (char.IsHighSurrogate(line[length - 1]) && length > 1) length--;
                    yield return line[..length];
                    line = line[length..];
                }
            }
            if (line.Length > 0) yield return line;
        }
    }
}
