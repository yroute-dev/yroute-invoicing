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
        Number = "RE-2026-0042",
        TypeCode = "380",
        IssueDate = new DateOnly(2026, 1, 31),
        DeliveryDate = new DateOnly(2026, 1, 28),
        Currency = "EUR",
        Language = "DE",
        Notes = [new InvoiceNote("Vielen Dank für Ihren Auftrag.", "AAI")],
        BuyerReference = "04011000-12345-34",
        PurchaseOrderReference = "B-4711",
        SalesOrderReference = "A-815",
        ContractReference = "V-9",
        Seller = new Party
        {
            Name = "Muster Werkzeug GmbH", Gln = "4000001000005", VatId = "DE123456789", TaxNumber = "123/456/78901",
            ElectronicAddress = "rechnung@muster.example", ElectronicAddressScheme = "EM",
            ContactName = "Kim Beispiel", ContactPhone = "+49 89 123456", ContactEmail = "kim@muster.example",
            Address = new Address { Street = "Hauptstraße 1", PostalCode = "80331", City = "München", CountryCode = "DE" },
        },
        Buyer = new Party
        {
            Name = "Käufer & Söhne KG", Gln = "4000002000004", Id = "K-100", VatId = "DE987654321",
            ElectronicAddress = "eingang@kaeufer.example", ElectronicAddressScheme = "EM",
            Address = new Address { Street = "Am Markt 5", PostalCode = "20095", City = "Hamburg", CountryCode = "DE" },
        },
        Lines =
        [
            new InvoiceLine
            {
                Id = "1", Name = "Schraube M8: verzinkt + gehärtet", Quantity = 2.5m, Unit = "KGM", UnitPrice = 12.345m, NetAmount = 27.78m,
                TaxCategory = "S", TaxRate = 19, Gtin = "4000001000012", SellerItemId = "S-8", BuyerItemId = "900",
                AllowancesCharges = [new AllowanceCharge { Amount = 3.08m, Percent = 10, BaseAmount = 30.86m, Reason = "Rabatt", ReasonCode = "95" }],
            },
            new InvoiceLine
            {
                Id = "2", Name = "Fachbuch", Quantity = 3, Unit = "H87", UnitPrice = 20, NetAmount = 60, TaxCategory = "S", TaxRate = 7,
                Gtin = "4000001000029", SellerItemId = "B-1",
            },
        ],
        AllowancesCharges = [new AllowanceCharge { IsCharge = true, Amount = 5, Reason = "Versand", ReasonCode = "FC", TaxCategory = "S", TaxRate = 19 }],
        Taxes =
        [
            new TaxSubtotal { Category = "S", Rate = 19, TaxableAmount = 32.78m, TaxAmount = 6.23m },
            new TaxSubtotal { Category = "S", Rate = 7, TaxableAmount = 60, TaxAmount = 4.20m },
        ],
        Totals = new InvoiceTotals { LineTotal = 87.78m, ChargeTotal = 5, NetTotal = 92.78m, TaxTotal = 10.43m, GrossTotal = 103.21m, Payable = 103.21m },
        Payment = new Payment
        {
            MeansCode = "58", Iban = "DE89370400440532013000", Bic = "COBADEFFXXX", AccountName = "Muster Werkzeug GmbH", Reference = "RE-2026-0042",
            Terms = "Zahlbar innerhalb von 30 Tagen.", DueDate = new DateOnly(2026, 3, 2), CashDiscounts = [new CashDiscount { Days = 14, Percent = 2 }],
        },
    };

    public static byte[] Write(InvoiceFormat format, Invoice? invoice = null) =>
        InvoiceConverter.Write(invoice ?? Invoice(), format, Options).Content;

    public static Task<Invoice> Read(byte[] content) => new InvoiceConverter().ReadAsync(content);

    public static Task<Invoice> Read(string content) => Read(Encoding.UTF8.GetBytes(content));

    /// <summary>For comparisons: 60 and 60.00 are the same amount.</summary>
    public static string Json(Invoice invoice) =>
        Regex.Replace(Encoding.UTF8.GetString(Write(InvoiceFormat.Json, invoice)), @"(: \d+)(?:\.0+|(\.\d*[1-9])0+)(?=,|\s)", "$1$2");
}
