using System.Text;
using System.Text.RegularExpressions;

namespace YRoute.Invoicing.Tests;

/// <summary>Invented companies and numbers only.</summary>
internal static class Samples
{
    public static readonly DateTimeOffset Now = new(2026, 1, 31, 10, 30, 0, TimeSpan.FromHours(1));
    public static readonly InvoiceWriteOptions Options = new() { Timestamp = Now };

    /// <summary>Two rates, a discount on a line, one on the invoice, a cash discount: complete for every format.</summary>
    public static Invoice Invoice() => new()
    {
        InvoiceNumber = "RE-2026-0042",
        InvoiceType = "380",
        IssueDate = "2026-01-31",
        DeliveryDate = "2026-01-28",
        CurrencyCode = "EUR",
        Language = "DE",
        Note = "Vielen Dank für Ihren Auftrag.",
        Notes = [new InvoiceNote { Text = "Muster Werkzeug GmbH, Amtsgericht München", SubjectCode = "REG" }],
        PaymentReference = "RE-2026-0042",
        RoutingId = "04011000-12345-34",
        PurchaseOrderReference = "B-4711",
        SalesOrderReference = "A-815",
        ContractReference = "V-9",
        Seller = new Party
        {
            Name = "Muster Werkzeug GmbH", Gln = "4000001000005", 
            TaxRegistrations = [new TaxRegistration { SchemeId = "VA", Value = "DE123456789" }, new TaxRegistration { SchemeId = "FC", Value = "123/456/78901" }],
            ElectronicAddress = "rechnung@muster.example", ElectronicAddressScheme = "EM",
            ContactName = "Kim Beispiel", ContactPhone = "+49 89 123456", ContactEmail = "kim@muster.example",
            Address = new Address { Street = "Hauptstraße 1", PostalCode = "80331", City = "München", CountryCode = "DE" },
        },
        Buyer = new Party
        {
            Name = "Käufer & Söhne KG", Gln = "4000002000004", PartyId = "K-100",
            TaxRegistrations = [new TaxRegistration { SchemeId = "VA", Value = "DE987654321" }],
            ElectronicAddress = "eingang@kaeufer.example", ElectronicAddressScheme = "EM",
            Address = new Address { Street = "Am Markt 5", PostalCode = "20095", City = "Hamburg", CountryCode = "DE" },
        },
        LineItems =
        [
            new LineItem
            {
                Id = "1", Name = "Schraube M8: verzinkt + gehärtet", Quantity = 2.5m, Unit = "KGM", UnitPrice = 12.345m, NetAmount = 27.78m,
                Tax = new LineItemTax { Category = "S", Rate = 19 }, Gtin = "4000001000012", ArticleNumber = "S-8", BuyerReference = "900",
                AllowancesAndCharges = [new AllowanceOrCharge { Amount = 3.08m, Percent = 10, BaseAmount = 30.86m, Reason = "Rabatt", Qualifier = "95" }],
            },
            new LineItem
            {
                Id = "2", Name = "Fachbuch", Quantity = 3, Unit = "H87", UnitPrice = 20, NetAmount = 60, Tax = new LineItemTax { Category = "S", Rate = 7 },
                Gtin = "4000001000029", ArticleNumber = "B-1",
            },
        ],
        AllowancesAndCharges = [new AllowanceOrCharge { Type = "C", Amount = 5, Reason = "Versand", Qualifier = "FC", TaxCategory = "S", TaxRate = 19 }],
        TaxSummaries =
        [
            new TaxSummary { Category = "S", Rate = 19, TaxableAmount = 32.78m, TaxAmount = 6.23m },
            new TaxSummary { Category = "S", Rate = 7, TaxableAmount = 60, TaxAmount = 4.20m },
        ],
        Totals = new InvoiceTotals { LineNetTotal = 87.78m, ChargeTotal = 5, TaxExclusiveAmount = 92.78m, TaxTotal = 10.43m, TaxInclusiveAmount = 103.21m, PayableAmount = 103.21m },
        Payment = new PaymentInformation
        {
            MeansCode = "58",
            BankAccount = new BankAccount { Iban = "DE89370400440532013000", Bic = "COBADEFFXXX", AccountName = "Muster Werkzeug GmbH" },
            Terms = new PaymentTerms { Description = "Zahlbar innerhalb von 30 Tagen.", DueDate = "2026-03-02", CashDiscounts = [new CashDiscount { Days = 14, Percent = 2 }] },
        },
    };

    public static byte[] Write(InvoiceFormat format, Invoice? invoice = null) =>
        InvoiceConverter.Write(invoice ?? Invoice(), format, Options).Content;

    public static Task<Invoice> Read(byte[] content) => new InvoiceConverter().ReadAsync(content)!;

    public static Task<Invoice> Read(string content) => Read(Encoding.UTF8.GetBytes(content));

    /// <summary>For comparisons: 60 and 60.00 are the same amount.</summary>
    public static string Json(Invoice invoice) =>
        Regex.Replace(Encoding.UTF8.GetString(Write(InvoiceFormat.Json, invoice)), @"(: \d+)(?:\.0+|(\.\d*[1-9])0+)(?=,|\s)", "$1$2");
}
