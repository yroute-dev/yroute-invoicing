using YRoute.Invoicing.Ai;
using YRoute.Invoicing.Cii;
using YRoute.Invoicing.DsfinvK;
using YRoute.Invoicing.Edifact;
using YRoute.Invoicing.Internal;
using YRoute.Invoicing.Tables;
using YRoute.Invoicing.Ubl;

namespace YRoute.Invoicing;

/// <summary>Formats the library reads and writes.</summary>
public enum InvoiceFormat
{
    /// <summary>ZUGFeRD / Factur-X: PDF/A-3 with embedded CII XML. Read and write.</summary>
    Zugferd,
    /// <summary>CII XML of ZUGFeRD / Factur-X without the PDF. Read and write.</summary>
    ZugferdXml,
    /// <summary>XRechnung in UBL 2.1 syntax. Read and write.</summary>
    XRechnungUbl,
    /// <summary>XRechnung in CII syntax. Read and write.</summary>
    XRechnungCii,
    /// <summary>EDIFACT INVOIC D96A / EAN008. Read and write.</summary>
    Edifact,
    /// <summary>EDIFACT INVOIC as XML, one element per segment, as EDI gateways produce it. Read and write.</summary>
    EdifactXml,
    /// <summary>DSFinV-K cash register export (ZIP). Read only.</summary>
    DsfinvK,
    /// <summary>The <see cref="Invoice"/> itself as JSON. Read and write, lossless.</summary>
    Json,
    /// <summary>CSV with one row per line. Write only.</summary>
    Csv,
    /// <summary>Excel workbook (XLSX). Write only.</summary>
    Excel,
    /// <summary>PDF without embedded XML. Read only, through an AI model.</summary>
    Pdf,
    /// <summary>TIFF, PNG or JPEG. Read only, through an AI model.</summary>
    Image,
}

/// <summary>Settings for writing.</summary>
public sealed class InvoiceWriteOptions
{
    /// <summary>Heading of the ZUGFeRD PDF. By default "Rechnung", "Gutschrift" and so on, depending on the type.</summary>
    public Func<Invoice, string>? PdfTitle { get; set; }
    /// <summary>Delimiter for CSV.</summary>
    public char CsvDelimiter { get; set; } = ';';
    /// <summary>Time used for the EDIFACT interchange and the PDF. Defaults to now.</summary>
    public DateTimeOffset? Timestamp { get; set; }
}

/// <summary>A written invoice.</summary>
/// <param name="Content">The file.</param>
/// <param name="ContentType">MIME type.</param>
/// <param name="FileExtension">File extension with the dot.</param>
/// <param name="Warnings">What the format could not carry, or what a validator will complain about.</param>
public sealed record InvoiceDocument(byte[] Content, string ContentType, string FileExtension, IReadOnlyList<InvoiceIssue> Warnings);

/// <summary>The input could not be read as an invoice.</summary>
public sealed class InvoiceFormatException : Exception
{
    /// <summary>Creates the exception.</summary>
    public InvoiceFormatException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// The invoice lacks something the target format cannot do without. The library never fills in invented values.
/// </summary>
public sealed class InvoiceIncompleteException : Exception
{
    /// <summary>Creates the exception.</summary>
    public InvoiceIncompleteException(IReadOnlyList<InvoiceIssue> issues)
        : base("The invoice cannot be written: " + string.Join(" ", issues.Select(i => i.Message))) => Issues = issues;

    /// <summary>What is missing.</summary>
    public IReadOnlyList<InvoiceIssue> Issues { get; }
}

/// <summary>Reads, writes and converts invoices. Thread-safe.</summary>
public sealed class InvoiceConverter
{
    private readonly IInvoiceImageReader? _imageReader;

    /// <summary>Creates a converter.</summary>
    /// <param name="imageReader">Reads PDFs without XML and scans; without one, those formats are refused.</param>
    public InvoiceConverter(IInvoiceImageReader? imageReader = null) => _imageReader = imageReader;

    /// <summary>Detects the format from the content; the file name is not needed.</summary>
    /// <exception cref="InvoiceFormatException">The content is no known invoice format.</exception>
    public static InvoiceFormat DetectFormat(ReadOnlyMemory<byte> content) => FormatDetector.Detect(content);

    /// <summary>Reads one invoice.</summary>
    /// <returns>The invoice, or null if there is none in it: a PDF or scan of something else, or a cash register export without invoices.</returns>
    /// <exception cref="InvoiceFormatException">The content cannot be read, or holds more than one invoice.</exception>
    public async Task<Invoice?> ReadAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
    {
        var all = await ReadAllAsync(content, cancellationToken).ConfigureAwait(false);
        return all.Count <= 1
            ? all.FirstOrDefault()
            : throw new InvoiceFormatException($"The file holds {all.Count} invoices. Use ReadAllAsync.");
    }

    /// <summary>Reads all invoices: EDIFACT interchanges and DSFinV-K exports often hold several.</summary>
    /// <returns>The invoices; empty if there is none in it, e.g. for a PDF or scan of something else.</returns>
    /// <exception cref="InvoiceFormatException">The content cannot be read.</exception>
    public async Task<IReadOnlyList<Invoice>> ReadAllAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
    {
        var format = FormatDetector.Detect(content);
        try
        {
            switch (format)
            {
                case InvoiceFormat.Zugferd: return [CiiReader.Read(PdfAttachments.FindInvoiceXml(content)!)];
                case InvoiceFormat.ZugferdXml or InvoiceFormat.XRechnungCii: return [CiiReader.Read(content.ToArray())];
                case InvoiceFormat.XRechnungUbl: return [UblReader.Read(content.ToArray())];
                case InvoiceFormat.Edifact: return EdifactReader.Read(EdifactSyntax.Parse(content.Span));
                case InvoiceFormat.EdifactXml: return EdifactReader.Read(EdifactXmlSyntax.Parse(content.ToArray()));
                case InvoiceFormat.DsfinvK: return DsfinvKReader.Read(content);
                case InvoiceFormat.Json: return [JsonFormat.Read(content.Span)];
                default:
                    if (_imageReader is null)
                        throw new InvoiceFormatException(
                            "The file has no machine-readable invoice. Pass an IInvoiceImageReader, e.g. AiInvoiceReader, to read PDFs and scans.");
                    return await _imageReader.ReadAsync(content, MediaTypes.Of(content.Span), cancellationToken).ConfigureAwait(false) is { } read ? [read] : [];
            }
        }
        catch (Exception e) when (e is System.Xml.XmlException or FormatException or InvalidDataException or System.Text.Json.JsonException)
        {
            throw new InvoiceFormatException($"The {format} file is damaged: {e.Message}", e);
        }
    }

    /// <summary>Writes an invoice.</summary>
    /// <exception cref="InvoiceIncompleteException">Mandatory data is missing.</exception>
    /// <exception cref="NotSupportedException">The format can only be read.</exception>
    public static InvoiceDocument Write(Invoice invoice, InvoiceFormat format, InvoiceWriteOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        options ??= new InvoiceWriteOptions();
        var now = options.Timestamp ?? DateTimeOffset.Now;
        var issues = InvoiceValidator.CheckTarget(invoice, format);
        var errors = issues.Where(i => i.Severity == IssueSeverity.Error).ToList();
        if (errors.Count > 0) throw new InvoiceIncompleteException(errors);

        const string xml = "application/xml";
        return format switch
        {
            InvoiceFormat.Zugferd => new(
                InvoicePdf.Create(invoice, CiiWriter.Write(invoice, xrechnung: false), now, options.PdfTitle?.Invoke(invoice)),
                "application/pdf", ".pdf", issues),
            InvoiceFormat.ZugferdXml => new(CiiWriter.Write(invoice, xrechnung: false), xml, ".xml", issues),
            InvoiceFormat.XRechnungCii => new(CiiWriter.Write(invoice, xrechnung: true), xml, ".xml", issues),
            InvoiceFormat.XRechnungUbl => new(UblWriter.Write(invoice), xml, ".xml", issues),
            InvoiceFormat.Edifact => new(EdifactSyntax.Write(EdifactWriter.Write(invoice, now)), "application/edifact", ".edi", issues),
            InvoiceFormat.EdifactXml => new(EdifactXmlSyntax.Write(EdifactWriter.Write(invoice, now)), xml, ".xml", issues),
            InvoiceFormat.Json => new(JsonFormat.Write(invoice), "application/json", ".json", issues),
            InvoiceFormat.Csv => new(CsvFormat.Write(invoice, options.CsvDelimiter), "text/csv", ".csv", issues),
            InvoiceFormat.Excel => new(ExcelFormat.Write(invoice),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ".xlsx", issues),
            _ => throw new NotSupportedException($"{format} can only be read."),
        };
    }

    /// <summary>Reads one invoice and writes it in another format.</summary>
    /// <exception cref="InvoiceFormatException">The content cannot be read, or does not hold exactly one invoice.</exception>
    public async Task<InvoiceDocument> ConvertAsync(
        ReadOnlyMemory<byte> content, InvoiceFormat target, InvoiceWriteOptions? options = null, CancellationToken cancellationToken = default) =>
        Write(await ReadAsync(content, cancellationToken).ConfigureAwait(false) ?? throw new InvoiceFormatException("The document is no invoice."), target, options);
}
