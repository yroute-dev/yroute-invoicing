using System.Xml;
using System.Xml.Linq;
using UglyToad.PdfPig;
using YRoute.Invoicing.Cii;
using YRoute.Invoicing.DsfinvK;

namespace YRoute.Invoicing.Internal;

internal static class FormatDetector
{
    public static InvoiceFormat Detect(ReadOnlyMemory<byte> content)
    {
        var span = content.Span;
        switch (MediaTypes.Of(span))
        {
            case "application/pdf": return PdfAttachments.FindInvoiceXml(content) is null ? InvoiceFormat.Pdf : InvoiceFormat.Zugferd;
            case not null: return InvoiceFormat.Image;
        }
        if (span.StartsWith("PK"u8) && DsfinvKReader.IsExport(content)) return InvoiceFormat.DsfinvK;

        var text = span.StartsWith("\uFEFF"u8) ? span[3..] : span;
        text = text.TrimStart(" \t\r\n"u8);
        if (text.StartsWith("UNA"u8) || text.StartsWith("UNB"u8)) return InvoiceFormat.Edifact;
        if (text.StartsWith("{"u8)) return InvoiceFormat.Json;
        // UTF-16 starts with a byte order mark instead of "<".
        if (text.StartsWith("<"u8) || span.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || span.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
            return DetectXml(content.ToArray());
        throw new InvoiceFormatException("The file is in no known invoice format.");
    }

    private static InvoiceFormat DetectXml(byte[] xml)
    {
        XElement root;
        try { root = XmlText.Parse(xml); }
        catch (XmlException e) { throw new InvoiceFormatException($"The XML is damaged: {e.Message}", e); }

        switch (root.Name.LocalName)
        {
            case "Invoice" or "CreditNote" when root.Name.NamespaceName.StartsWith("urn:oasis:names:specification:ubl:", StringComparison.Ordinal):
                return InvoiceFormat.XRechnungUbl;
            case "Interchange": return InvoiceFormat.EdifactXml;
            case "CrossIndustryInvoice":
                var guideline = root.Descendants(Ns.Ram + "GuidelineSpecifiedDocumentContextParameter").FirstOrDefault()?.Value ?? "";
                return guideline.Contains("xrechnung", StringComparison.OrdinalIgnoreCase) ? InvoiceFormat.XRechnungCii : InvoiceFormat.ZugferdXml;
            case "CrossIndustryDocument": return InvoiceFormat.ZugferdXml; // ZUGFeRD 1.0, the reader explains
            default: throw new InvoiceFormatException($"The XML document <{root.Name.LocalName}> is in no known invoice format.");
        }
    }
}

internal static class MediaTypes
{
    /// <summary>The MIME type of PDFs and images, null for everything else.</summary>
    public static string? Of(ReadOnlySpan<byte> content)
    {
        // Some programs put bytes before the header; readers accept it within the first kilobyte.
        if (content[..Math.Min(content.Length, 1024)].IndexOf("%PDF-"u8) >= 0) return "application/pdf";
        if (content.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G'])) return "image/png";
        if (content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return "image/jpeg";
        if (content.StartsWith("II*\0"u8) || content.StartsWith("MM\0*"u8)) return "image/tiff";
        return null;
    }
}

internal static class PdfAttachments
{
    /// <summary>The CII XML embedded in a ZUGFeRD / Factur-X PDF, whatever its file name; null if there is none.</summary>
    public static byte[]? FindInvoiceXml(ReadOnlyMemory<byte> pdf)
    {
        try
        {
            using var document = PdfDocument.Open(pdf.ToArray());
            if (!document.Advanced.TryGetEmbeddedFiles(out var files)) return null;
            return files.Select(f => f.Memory.ToArray()).FirstOrDefault(IsInvoice);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Damaged or encrypted: it can still be read as an image.
            return null;
        }
    }

    private static bool IsInvoice(byte[] file)
    {
        try { return XmlText.Parse(file).Name.LocalName is "CrossIndustryInvoice" or "CrossIndustryDocument"; }
        catch (XmlException) { return false; }
    }
}
