using BitMiracle.LibTiff.Classic;
using Microsoft.Extensions.AI;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Writer;
using YRoute.Invoicing.Ai;

namespace YRoute.Invoicing.Tests;

public class AiInvoiceReaderTests
{
    private const string Answer = """
        ```json
        {"typeCode":"381","number":"G-1","issueDate":"2026-01-31","currency":"eur","pricesIncludeVat":true,
         "seller":{"name":"Muster GmbH","vatId":"DE 123456789"},"buyer":{"name":"Kunde"},
         "lines":[{"id":"1","name":"Buch","quantity":2,"unitPrice":10.70,"discountAmount":1.07,"netAmount":20.33,"taxRate":7}],
         "allowancesCharges":[{"isCharge":false,"amount":-1,"reason":"Treue"}],
         "taxes":[{"taxRate":7,"taxableAmount":18.00,"taxAmount":1.26}],"grossTotal":19.26,
         "iban":"DE89 3704 0044 0532 0130 00","uncertainFields":["number"]}
        ```
        """;

    private static byte[] PlainPdf()
    {
        var builder = new PdfDocumentBuilder();
        builder.AddPage(PageSize.A4);
        return builder.Build();
    }

    [Fact]
    public async Task Reads_a_pdf_through_the_model()
    {
        var client = new FakeClient(Answer);
        var result = await new AiInvoiceReader(client).ReadAsync(PlainPdf());

        Assert.Equal("application/pdf", client.Files.Single().MediaType);
        Assert.IsType<ChatResponseFormatJson>(client.Options!.ResponseFormat);
        var i = result.Invoice;
        Assert.Equal(["number"], result.UncertainFields);
        Assert.Equal(("381", "EUR", "DE123456789", "DE89370400440532013000"), (i.TypeCode, i.Currency, i.Seller!.VatId, i.Payment!.Iban));
        // Gross prices become net, and the discount is counted once.
        Assert.Equal((10m, 19m, 1m), (i.Lines[0].UnitPrice, i.Lines[0].NetAmount, i.Lines[0].AllowancesCharges.Single().Amount));
        Assert.Equal((19m, 1m, 18m, 1.26m, 19.26m), (i.Totals!.LineTotal, i.Totals.AllowanceTotal, i.Totals.NetTotal, i.Totals.TaxTotal, i.Totals.Payable));
        Assert.DoesNotContain(InvoiceValidator.Validate(i), x => x.Severity == IssueSeverity.Error);
    }

    [Fact]
    public async Task Converter_uses_the_reader_for_files_without_data()
    {
        Assert.Equal(InvoiceFormat.Pdf, InvoiceConverter.DetectFormat(PlainPdf()));
        Assert.Equal("G-1", (await new InvoiceConverter(new AiInvoiceReader(new FakeClient(Answer))).ReadAsync(PlainPdf())).Number);
        await Assert.ThrowsAsync<InvoiceFormatException>(() => Samples.Read(PlainPdf()));
    }

    [Fact]
    public async Task Tiff_pages_are_sent_as_png()
    {
        var client = new FakeClient(Answer);
        await new AiInvoiceReader(client).ReadAsync(TwoPageTiff());

        Assert.Equal(["image/png", "image/png"], client.Files.Select(f => f.MediaType));
        Assert.Equal(new byte[] { 0, 0, 0, 30, 0, 0, 0, 20 }, client.Files[0].Data.ToArray()[16..24]); // width and height
    }

    [Theory]
    [InlineData("I cannot read this.")]
    [InlineData("{\"number\": }")]
    public async Task Useless_answers_are_errors(string answer) =>
        await Assert.ThrowsAsync<InvoiceFormatException>(() => new AiInvoiceReader(new FakeClient(answer)).ReadAsync(PlainPdf()));

    [Fact]
    public async Task Answers_that_were_cut_off_are_errors() => await Assert.ThrowsAsync<InvoiceFormatException>(
        () => new AiInvoiceReader(new FakeClient(Answer, ChatFinishReason.Length)).ReadAsync(PlainPdf()));

    private static byte[] TwoPageTiff()
    {
        var stream = new MemoryStream();
        using (var tiff = Tiff.ClientOpen("test", "w", stream, new TiffStream()))
        {
            for (var page = 0; page < 2; page++)
            {
                tiff.SetField(TiffTag.IMAGEWIDTH, 30);
                tiff.SetField(TiffTag.IMAGELENGTH, 20);
                tiff.SetField(TiffTag.BITSPERSAMPLE, 1);
                tiff.SetField(TiffTag.SAMPLESPERPIXEL, 1);
                tiff.SetField(TiffTag.ROWSPERSTRIP, 20);
                tiff.SetField(TiffTag.PHOTOMETRIC, Photometric.MINISWHITE);
                tiff.SetField(TiffTag.COMPRESSION, Compression.CCITTFAX4);
                for (var row = 0; row < 20; row++) tiff.WriteScanline(new byte[] { 0x0F, 0xF0, 0, 0 }, row);
                tiff.WriteDirectory();
            }
            return stream.ToArray();
        }
    }

    private sealed class FakeClient(string answer, ChatFinishReason? reason = null) : IChatClient
    {
        public List<DataContent> Files { get; private set; } = [];
        public ChatOptions? Options { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            (Files, Options) = (messages.SelectMany(m => m.Contents).OfType<DataContent>().ToList(), options);
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)) { FinishReason = reason ?? ChatFinishReason.Stop });
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
