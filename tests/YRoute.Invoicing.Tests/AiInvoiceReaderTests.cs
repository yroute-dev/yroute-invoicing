using System.Runtime.CompilerServices;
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
         "purchaseOrderReference":"B-7","salesOrderReference":" MX4Q2LK9ZT ",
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
        // Claude refuses a schema of this size as ResponseFormat, so it has to be in the prompt.
        Assert.Null(client.Options!.ResponseFormat);
        Assert.Contains("\"uncertainFields\"", client.Text);
        var i = result!.Invoice;
        Assert.Equal(["number"], result.UncertainFields);
        // The seller's order number is how shops and payment services name a purchase; it is asked for and kept apart.
        Assert.Contains("\"salesOrderReference\"", client.Text);
        Assert.Equal(("B-7", "MX4Q2LK9ZT"), (i.PurchaseOrderReference, i.SalesOrderReference));
        Assert.Equal(("381", "EUR", "DE123456789", "DE89370400440532013000"), (i.InvoiceType, i.CurrencyCode, i.Seller!.VatId, i.Payment!.BankAccount!.Iban));
        // Gross prices become net, and the discount is counted once.
        Assert.Equal((10m, 19m, 1m), (i.LineItems![0].UnitPrice, i.LineItems![0].NetAmount, i.LineItems![0].AllowancesAndCharges!.Single().Amount));
        Assert.Equal((19m, 1m, 18m, 1.26m, 19.26m), (i.Totals!.LineNetTotal, i.Totals.AllowanceTotal, i.Totals.TaxExclusiveAmount, i.Totals.TaxTotal, i.Totals.PayableAmount));
        Assert.DoesNotContain(InvoiceValidator.Validate(i), x => x.Severity == IssueSeverity.Error);
    }

    [Fact]
    public async Task Converter_uses_the_reader_for_files_without_data()
    {
        Assert.Equal(InvoiceFormat.Pdf, InvoiceConverter.DetectFormat(PlainPdf()));
        Assert.Equal("G-1", (await new InvoiceConverter(new AiInvoiceReader(new FakeClient(Answer))).ReadAsync(PlainPdf()))!.InvoiceNumber);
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

    [Fact]
    public async Task Options_of_the_caller_are_kept()
    {
        var client = new FakeClient(Answer);
        await new AiInvoiceReader(client, new ChatOptions { ModelId = "m", ResponseFormat = ChatResponseFormat.Json }).ReadAsync(PlainPdf());
        Assert.Equal(("m", ChatResponseFormat.Json), (client.Options!.ModelId, client.Options.ResponseFormat));
    }

    /// <summary>Without an enforced schema a model may write numbers as text or leave a field empty.</summary>
    [Fact]
    public async Task Small_deviations_from_the_schema_are_read()
    {
        var answer = """Here it is: {"number":"1","grossTotal":"19.26","allowancesCharges":[{"isCharge":null,"amount":"2"}],"extra":1}""";
        var invoice = (await new AiInvoiceReader(new FakeClient(answer)).ReadAsync(PlainPdf()))!.Invoice;
        Assert.Equal((19.26m, 2m, false), (invoice.Totals!.TaxInclusiveAmount, invoice.AllowancesAndCharges![0].Amount, invoice.AllowancesAndCharges![0].IsCharge));
    }

    [Theory]
    [InlineData("I cannot read this.")]
    [InlineData("{\"number\": }")]
    [InlineData("{}")]
    [InlineData("{\"documentType\":\"unreadable\"}")]
    [InlineData("{\"documentType\":\"invoice\",\"number\":\"1\"}")]
    public async Task Useless_answers_are_errors(string answer) =>
        await Assert.ThrowsAsync<InvoiceFormatException>(() => new AiInvoiceReader(new FakeClient(answer)).ReadAsync(PlainPdf()));

    [Theory]
    [InlineData("offer")]
    [InlineData("Payment_Reminder")]
    [InlineData("something new")]
    public async Task Other_documents_are_null_even_with_a_total(string type)
    {
        var reader = new AiInvoiceReader(new FakeClient($$"""{"documentType":"{{type}}","seller":{"name":"Muster GmbH"},"grossTotal":19.26}"""));
        Assert.Null(await reader.ReadAsync(PlainPdf()));
        Assert.Null(await new InvoiceConverter(reader).ReadAsync(PlainPdf()));
        Assert.Empty(await new InvoiceConverter(reader).ReadAllAsync(PlainPdf()));
        await Assert.ThrowsAsync<InvoiceFormatException>(() => new InvoiceConverter(reader).ConvertAsync(PlainPdf(), InvoiceFormat.Json));
    }

    /// <summary>A bad scan of an invoice must not get lost: it comes back with what is legible, and the validator names the rest.</summary>
    [Theory]
    [InlineData("invoice")]
    [InlineData("credit_note")]
    [InlineData("receipt")]
    public async Task Incomplete_invoices_are_returned(string type)
    {
        var result = await new AiInvoiceReader(new FakeClient($$"""{"documentType":"{{type}}","seller":{"name":"Muster GmbH"} }""")).ReadAsync(PlainPdf());
        Assert.Equal("Muster GmbH", result!.Invoice.Seller!.Name);
        Assert.Contains(InvoiceValidator.Validate(result.Invoice), i => i.Severity == IssueSeverity.Error);
    }

    [Theory]
    [InlineData("""[{"taxRate":19,"taxAmount":10.85}]""", "57.11")]
    [InlineData("""[{"taxRate":19,"taxAmount":0.80},{"taxRate":7,"taxAmount":0.54}]""", null)]
    public async Task A_net_amount_that_is_not_printed_is_never_zero(string taxes, string? net)
    {
        var answer = $$"""{"documentType":"receipt","grossTotal":67.96,"taxes":{{taxes}}}""";
        var invoice = (await new AiInvoiceReader(new FakeClient(answer)).ReadAsync(PlainPdf()))!.Invoice;
        Assert.Equal(net is null ? null : decimal.Parse(net, System.Globalization.CultureInfo.InvariantCulture), invoice.Totals!.TaxExclusiveAmount);
        Assert.Equal("380", invoice.InvoiceType);
    }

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
        public string Text { get; private set; } = "";
        public ChatOptions? Options { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var contents = messages.SelectMany(m => m.Contents).ToList();
            (Files, Text, Options) = (contents.OfType<DataContent>().ToList(), string.Concat(contents.OfType<TextContent>()), options);
            await Task.Yield();
            var half = answer.Length / 2;
            yield return new ChatResponseUpdate(ChatRole.Assistant, answer[..half]);
            yield return new ChatResponseUpdate(ChatRole.Assistant, answer[half..]) { FinishReason = reason ?? ChatFinishReason.Stop };
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
