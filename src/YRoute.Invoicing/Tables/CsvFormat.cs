using System.Text;
using YRoute.Invoicing.Internal;

namespace YRoute.Invoicing.Tables;

/// <summary>One row per invoice line, with the header data repeated. German column names, "." as decimal separator.</summary>
internal static class CsvFormat
{
    private static readonly (string Name, Func<Invoice, LineItem?, object?> Value)[] Columns =
    [
        ("Rechnungsnummer", (i, _) => i.InvoiceNumber),
        ("Rechnungsart", (i, _) => i.InvoiceType),
        ("Rechnungsdatum", (i, _) => Text.Iso(i.IssueDate)),
        ("Fälligkeitsdatum", (i, _) => Text.Iso(i.Payment?.Terms?.DueDate)),
        ("Währung", (i, _) => i.CurrencyCode),
        ("Lieferant", (i, _) => i.Seller?.Name),
        ("Lieferant_USt-IdNr", (i, _) => i.Seller?.VatId),
        ("Kunde", (i, _) => i.Buyer?.Name),
        ("Positions-ID", (_, l) => l?.Id),
        ("Artikelnummer", (_, l) => l?.ArticleNumber),
        ("GTIN", (_, l) => l?.Gtin),
        ("Bezeichnung", (_, l) => l?.Name ?? l?.Description),
        ("Menge", (_, l) => l?.Quantity),
        ("Einheit", (_, l) => l?.Unit),
        ("Einzelpreis_Netto", (_, l) => l?.UnitPrice),
        ("Nettobetrag", (_, l) => l?.NetAmount),
        ("Steuersatz", (_, l) => l?.TaxRate()),
        ("Gesamtnetto", (i, _) => i.Totals?.TaxExclusiveAmount),
        ("Gesamtsteuer", (i, _) => i.Totals?.TaxTotal),
        ("Gesamtbrutto", (i, _) => i.Totals?.TaxInclusiveAmount),
        ("Zahlbetrag", (i, _) => i.Totals?.PayableAmount),
        ("IBAN", (i, _) => i.Payment?.BankAccount?.Iban),
        ("Zahlungsreferenz", (i, _) => i.Remittance()),
    ];

    public static byte[] Write(Invoice invoice, char delimiter)
    {
        var text = new StringBuilder().AppendJoin(delimiter, Columns.Select(c => c.Name)).Append("\r\n");
        foreach (var line in invoice.Lines().Cast<LineItem?>().DefaultIfEmpty())
            text.AppendJoin(delimiter, Columns.Select(c => Cell(c.Value(invoice, line), delimiter))).Append("\r\n");
        // The byte order mark makes Excel read it as UTF-8.
        return [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    private static string Cell(object? value, char delimiter)
    {
        if (value is decimal number) return Text.Number(number);
        var text = value as string ?? "";
        // Invoices come from strangers: Excel would run a text such as =HYPERLINK(...) as a formula.
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t') text = "'" + text;
        return text.AsSpan().IndexOfAny([delimiter, '"', '\r', '\n']) < 0 ? text : $"\"{text.Replace("\"", "\"\"")}\"";
    }
}
