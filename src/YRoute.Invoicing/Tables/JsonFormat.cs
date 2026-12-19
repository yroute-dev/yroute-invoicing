using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace YRoute.Invoicing.Tables;

/// <summary>
/// The invoice itself as JSON: lossless, and the format to store invoices in. Fields that applications add in derived classes
/// are neither written nor read here.
/// </summary>
internal static class JsonFormat
{
    public static byte[] Write(Invoice invoice) => JsonSerializer.SerializeToUtf8Bytes(invoice, InvoiceJson.Readable.Invoice);

    public static Invoice Read(ReadOnlySpan<byte> json)
    {
        if (json.StartsWith("\uFEFF"u8)) json = json[3..];
        var invoice = JsonSerializer.Deserialize(json, InvoiceJson.Readable.Invoice);
        return invoice is { InvoiceNumber: null, LineItems: null or { Count: 0 }, Totals: null } or null
            ? throw new InvoiceFormatException("The JSON document is not an invoice written by this library.")
            : invoice;
    }
}

[JsonSerializable(typeof(Invoice))]
[JsonSerializable(typeof(Ai.ExtractedInvoice))]
internal sealed partial class InvoiceJson : JsonSerializerContext
{
    public static InvoiceJson Readable { get; } = new(new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Keeps umlauts readable. The output is a file, never part of an HTML page.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}
