using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using YRoute.Invoicing.Internal;

namespace YRoute.Invoicing.Tables;

/// <summary>A workbook with the sheets "Kopfdaten", "Positionen" and "Steuern". Numbers are numbers, not texts.</summary>
internal static class ExcelFormat
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string OfficeRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

    /// <summary>A heading, written in bold.</summary>
    private sealed record Head(string Text);

    public static byte[] Write(Invoice invoice)
    {
        (string Name, double[] Widths, List<object?[]> Rows)[] sheets =
        [
            ("Kopfdaten", [24, 50], HeaderRows(invoice)),
            ("Positionen", [8, 18, 18, 40, 40, 10, 10, 14, 14, 12], LineRows(invoice)),
            ("Steuern", [12, 12, 16, 16, 40], TaxRows(invoice)),
        ];

        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            XNamespace types = "http://schemas.openxmlformats.org/package/2006/content-types";
            const string prefix = "application/vnd.openxmlformats-officedocument.spreadsheetml.";
            Put(zip, "[Content_Types].xml", new XElement(types + "Types",
                new XElement(types + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(types + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                new XElement(types + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", prefix + "sheet.main+xml")),
                new XElement(types + "Override", new XAttribute("PartName", "/xl/styles.xml"), new XAttribute("ContentType", prefix + "styles+xml")),
                sheets.Select((_, i) => new XElement(types + "Override",
                    new XAttribute("PartName", $"/xl/worksheets/sheet{i + 1}.xml"), new XAttribute("ContentType", prefix + "worksheet+xml")))));
            Put(zip, "_rels/.rels", new XElement(PackageRel + "Relationships", Relation("rId1", "officeDocument", "xl/workbook.xml")));
            Put(zip, "xl/workbook.xml", new XElement(Main + "workbook", new XAttribute(XNamespace.Xmlns + "r", Rel),
                new XElement(Main + "sheets", sheets.Select((s, i) => new XElement(Main + "sheet",
                    new XAttribute("name", s.Name), new XAttribute("sheetId", i + 1), new XAttribute(Rel + "id", $"rId{i + 1}"))))));
            Put(zip, "xl/_rels/workbook.xml.rels", new XElement(PackageRel + "Relationships",
                sheets.Select((_, i) => Relation($"rId{i + 1}", "worksheet", $"worksheets/sheet{i + 1}.xml")),
                Relation("rIdStyles", "styles", "styles.xml")));
            Put(zip, "xl/styles.xml", Styles());
            for (var i = 0; i < sheets.Length; i++) Put(zip, $"xl/worksheets/sheet{i + 1}.xml", Sheet(sheets[i].Widths, sheets[i].Rows));
        }
        return stream.ToArray();
    }

    private static List<object?[]> HeaderRows(Invoice i)
    {
        var rows = new List<object?[]>
        {
            new object?[] { new Head("Rechnungsdaten") },
            new object?[] { "Rechnungsnummer", i.InvoiceNumber },
            new object?[] { "Rechnungsart", i.InvoiceType },
            new object?[] { "Rechnungsdatum", Text.Date(i.IssueDate) },
            new object?[] { "Lieferdatum", Text.Date(i.DeliveryDate) },
            new object?[] { "Währung", i.CurrencyCode },
            new object?[] { "Bestellnummer", i.PurchaseOrderReference },
            new object?[] { "Käuferreferenz", i.RoutingId },
        };
        foreach (var (title, party) in new[] { ("Lieferant", i.Seller), ("Empfänger", i.Buyer) })
        {
            rows.AddRange(
            [
                [], [new Head(title)],
                ["Name", party?.Name],
                ["Straße", party?.Address?.Street],
                ["PLZ/Ort", Text.Clean($"{party?.Address?.PostalCode} {party?.Address?.City}")],
                ["Land", party?.Address?.CountryCode],
                ["USt-IdNr.", party?.VatId],
                ["Steuernummer", party?.TaxNumber],
            ]);
        }
        rows.AddRange(
        [
            [], [new Head("Summen")],
            ["Nettobetrag", i.Totals?.TaxExclusiveAmount],
            ["Steuerbetrag", i.Totals?.TaxTotal],
            ["Bruttobetrag", i.Totals?.TaxInclusiveAmount],
            ["Zahlbetrag", i.Totals?.PayableAmount],
            [], [new Head("Zahlung")],
            ["Fällig am", Text.Date(i.Payment?.Terms?.DueDate)],
            ["IBAN", i.Payment?.BankAccount?.Iban],
            ["BIC", i.Payment?.BankAccount?.Bic],
            ["Referenz", i.Remittance()],
        ]);
        return rows;
    }

    private static List<object?[]> LineRows(Invoice i) =>
    [
        Heads("Pos.", "Artikelnummer", "GTIN", "Bezeichnung", "Beschreibung", "Menge", "Einheit", "Einzelpreis", "Nettobetrag", "Steuersatz %"),
        .. i.Lines().Select(l => new object?[]
            { l.Id, l.ArticleNumber, l.Gtin, l.Name, l.Description, l.Quantity, l.Unit, l.UnitPrice, l.NetAmount, l.TaxRate() }),
    ];

    private static List<object?[]> TaxRows(Invoice i) =>
    [
        Heads("Kategorie", "Steuersatz %", "Nettobetrag", "Steuerbetrag", "Befreiungsgrund"),
        .. i.Taxes().Select(t => new object?[] { t.Category, t.KnownRate(), t.TaxableAmount, t.TaxAmount, t.ExemptionReason }),
    ];

    private static object?[] Heads(params string[] names) => names.Select(n => (object?)new Head(n)).ToArray();

    private static XElement Sheet(double[] widths, List<object?[]> rows) => new(Main + "worksheet",
        new XElement(Main + "cols", widths.Select((w, i) => new XElement(Main + "col",
            new XAttribute("min", i + 1), new XAttribute("max", i + 1), new XAttribute("width", w), new XAttribute("customWidth", 1)))),
        new XElement(Main + "sheetData", rows.Select((row, r) => new XElement(Main + "row", new XAttribute("r", r + 1),
            row.Select((value, c) => Cell(value, $"{(char)('A' + c)}{r + 1}"))))));

    /// <summary>Styles: 0 plain, 1 bold, 2 date. Texts are inline strings, which Excel never takes for formulas.</summary>
    private static XElement? Cell(object? value, string reference)
    {
        XElement Number(string text, int style) => new(Main + "c", new XAttribute("r", reference), new XAttribute("s", style), new XElement(Main + "v", text));
        XElement Inline(string text, int style)
        {
            var t = new XElement(Main + "is");
            t.Put(Main + "t", text);
            return new XElement(Main + "c", new XAttribute("r", reference), new XAttribute("s", style), new XAttribute("t", "inlineStr"), t);
        }
        return value switch
        {
            null or "" => null,
            decimal d => Number(d.ToString(CultureInfo.InvariantCulture), 0),
            DateOnly d => Number((d.DayNumber - new DateOnly(1899, 12, 30).DayNumber).ToString(CultureInfo.InvariantCulture), 2),
            Head h => Inline(h.Text, 1),
            _ => Inline((string)value, 0),
        };
    }

    private static XElement Styles()
    {
        XElement Xf(int font, int format) => new(Main + "xf", new XAttribute("numFmtId", format), new XAttribute("fontId", font),
            new XAttribute("fillId", 0), new XAttribute("borderId", 0), new XAttribute("applyNumberFormat", 1), new XAttribute("applyFont", 1));
        XElement Font(bool bold) => new(Main + "font", bold ? new XElement(Main + "b") : null,
            new XElement(Main + "sz", new XAttribute("val", 11)), new XElement(Main + "name", new XAttribute("val", "Calibri")));
        XElement Fill(string pattern) => new(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", pattern)));
        return new XElement(Main + "styleSheet",
            new XElement(Main + "fonts", new XAttribute("count", 2), Font(false), Font(true)),
            new XElement(Main + "fills", new XAttribute("count", 2), Fill("none"), Fill("gray125")),
            new XElement(Main + "borders", new XAttribute("count", 1), new XElement(Main + "border")),
            new XElement(Main + "cellStyleXfs", new XAttribute("count", 1), Xf(0, 0)),
            new XElement(Main + "cellXfs", new XAttribute("count", 3), Xf(0, 0), Xf(1, 0), Xf(0, 14)),
            new XElement(Main + "cellStyles", new XAttribute("count", 1), new XElement(Main + "cellStyle",
                new XAttribute("name", "Normal"), new XAttribute("xfId", 0), new XAttribute("builtinId", 0))));
    }

    private static XElement Relation(string id, string type, string target) => new(PackageRel + "Relationship",
        new XAttribute("Id", id), new XAttribute("Type", OfficeRel + type), new XAttribute("Target", target));

    private static void Put(ZipArchive zip, string name, XElement content)
    {
        using var stream = zip.CreateEntry(name).Open();
        stream.Write(XmlText.Write(content));
    }
}
