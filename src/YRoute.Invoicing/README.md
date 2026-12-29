# YRoute.Invoicing

Read, validate, write and convert invoices in .NET: **ZUGFeRD / Factur-X, XRechnung, EDIFACT INVOIC, DSFinV-K, JSON, CSV and Excel**, plus PDFs and scans through an AI model of your choice. Fully managed (net8.0, net10.0), no native dependencies, no web service.

```
dotnet add package YRoute.Invoicing
```

## Convert

```csharp
using YRoute.Invoicing;

var converter = new InvoiceConverter();
InvoiceDocument result = await converter.ConvertAsync(File.ReadAllBytes("invoice.edi"), InvoiceFormat.Zugferd);
File.WriteAllBytes("invoice" + result.FileExtension, result.Content);
```

The source format is detected from the content. Every conversion goes through one model, `Invoice`, so you can also look at the data, change it, or create it yourself:

```csharp
Invoice invoice = await converter.ReadAsync(bytes);
invoice.RoutingId = "04011000-12345-34";   // buyer reference, Leitweg-ID
InvoiceDocument xrechnung = InvoiceConverter.Write(invoice, InvoiceFormat.XRechnungUbl);
```

`Invoice` is made to be stored and extended. Its JSON names are stable, dates are texts (`yyyy-MM-dd`), and your own fields go into a derived class; the writers never put them into a file:

```csharp
public class StoredInvoice : Invoice
{
    public Guid Id { get; set; }
}
```

EDIFACT interchanges and DSFinV-K exports can hold several invoices; use `ReadAllAsync` for those.

## Formats

| `InvoiceFormat` | Read | Write | |
|---|---|---|---|
| `Zugferd` | ✔ | ✔ | PDF/A-3 with embedded CII XML (profile EN 16931) |
| `ZugferdXml` | ✔ | ✔ | the same XML without the PDF |
| `XRechnungUbl` | ✔ | ✔ | UBL 2.1, `Invoice` and `CreditNote` |
| `XRechnungCii` | ✔ | ✔ | CII |
| `Edifact` | ✔ | ✔ | INVOIC D96A / EAN008 |
| `EdifactXml` | ✔ | ✔ | the same message as XML, as some EDI gateways deliver it |
| `Json` | ✔ | ✔ | the `Invoice` model itself, lossless |
| `DsfinvK` | ✔ | | cash register export (ZIP), one invoice per receipt |
| `Csv`, `Excel` | | ✔ | for people and spreadsheets |
| `Pdf`, `Image` | ✔ | | PDF without XML, TIFF, PNG, JPEG; needs an AI model |

The text of the generated ZUGFeRD PDF is German.

## Missing data

The library never fills in invented values. If the target format requires something the invoice does not have, `Write` throws and tells you what:

```csharp
try
{
    InvoiceConverter.Write(invoice, InvoiceFormat.XRechnungUbl);
}
catch (InvoiceIncompleteException e)
{
    foreach (InvoiceIssue issue in e.Issues)
        Console.WriteLine($"{issue.Code}: {issue.Message}");   // MISSING_BUYER_REFERENCE: …
}
```

`InvoiceValidator.CheckTarget(invoice, format)` gives the same answer without writing. `InvoiceValidator.Validate(invoice)` checks the invoice itself: totals, tax, dates, IBAN, VAT ID.

`Write` refuses missing data, but not wrong data, so that a faulty invoice can still be converted. For ZUGFeRD and XRechnung it reports wrong totals, VAT amounts and IBANs, and credit notes without the invoice they refer to, in `InvoiceDocument.Warnings`. Look at them before you send an invoice of your own:

```csharp
InvoiceDocument document = InvoiceConverter.Write(invoice, InvoiceFormat.XRechnungUbl);
foreach (InvoiceIssue warning in document.Warnings)
    Console.WriteLine($"{warning.Code}: {warning.Message}");   // TAX_AMOUNT_MISMATCH: …
```

These warnings are as strict as the official rules: totals have to match to the cent, VAT amounts within 1.00. `Validate` is meant for invoices you receive and accepts rounding differences of up to 0.05 in the totals.

The generated files were tested with the official validators: KoSIT (XRechnung 3.0.2, EN 16931) and veraPDF (PDF/A-3b). The built-in checks catch the common problems, but they do not replace those validators for your own data.

## PDFs and scans

A PDF without embedded XML, or a scan, is read by any model that accepts files and is available as a [`Microsoft.Extensions.AI`](https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai) `IChatClient`:

```csharp
using YRoute.Invoicing.Ai;

var reader = new AiInvoiceReader(chatClient);
var converter = new InvoiceConverter(reader);          // reads every format now

AiInvoiceResult? scan = await reader.ReadAsync(bytes); // or directly
// scan.Invoice, scan.UncertainFields
```

The same call tells whether the document is an invoice at all: the result is `null` for offers, delivery notes, reminders, advertising and anything else that is no invoice, credit note or receipt. `null` never means "could not be read"; an illegible document is an `InvoiceFormatException`. `InvoiceConverter.ReadAsync` answers the same way, and recognises e-invoices without asking the model:

```csharp
Invoice? invoice = await converter.ReadAsync(bytes);
if (invoice is null) { /* no invoice */ }
```

The document is sent to that model, and to nobody else. Models make mistakes: run `InvoiceValidator.Validate` on the result, let somebody check it, and do not delete a document only because the answer was `null`. Without a reader, such files are refused with an `InvoiceFormatException`.

## License

MIT. The package embeds [Noto Sans](https://fonts.google.com/noto) (SIL Open Font License 1.1, included in the package).
