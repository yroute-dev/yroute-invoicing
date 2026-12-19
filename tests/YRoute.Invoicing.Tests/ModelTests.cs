using System.Text;
using System.Text.Json;

namespace YRoute.Invoicing.Tests;

/// <summary>Applications store the model as JSON and derive from it. Both must keep working from version to version.</summary>
public class ModelTests
{
    private sealed class StoredInvoice : Invoice
    {
        public string InternalId { get; set; } = "secret";
    }

    [Fact]
    public void Optional_fields_only_show_up_when_used()
    {
        var json = JsonSerializer.Serialize(new Invoice { InvoiceType = "380", Payment = new PaymentInformation(), Seller = new Party(), LineItems = [new LineItem { Id = "1" }] });
        Assert.StartsWith("{\"invoice_number\":null,\"invoice_type\":\"380\",", json);
        foreach (var name in new[] { "notes", "sales_order_reference", "edifact", "cash_register", "price_base_quantity", "mandate_reference", "party_id_scheme", "vat" })
            Assert.DoesNotContain($"\"{name}", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Fields_of_a_derived_class_never_leave_the_application()
    {
        var json = Encoding.UTF8.GetString(InvoiceConverter.Write(new StoredInvoice { InvoiceType = "380", InvoiceNumber = "1" }, InvoiceFormat.Json).Content);
        Assert.DoesNotContain("secret", json);
        Assert.Equal("1", (await Samples.Read(json)).InvoiceNumber);
    }

    [Theory]
    [InlineData(InvoiceFormat.Json)]
    [InlineData(InvoiceFormat.Csv)]
    [InlineData(InvoiceFormat.Excel)]
    public void An_empty_invoice_breaks_nothing(InvoiceFormat format)
    {
        var empty = new Invoice { InvoiceType = null };
        Assert.NotEmpty(Samples.Write(format, empty));
        Assert.NotEmpty(InvoiceValidator.Validate(empty));
        foreach (var target in Enum.GetValues<InvoiceFormat>()) InvoiceValidator.CheckTarget(empty, target);
    }

    /// <summary>Every reference that is not marked as something else is a preceding invoice, whatever an application wrote there.</summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData("380", true)]
    [InlineData(InvoiceReference.Order, false)]
    [InlineData(InvoiceReference.DeliveryNote, false)]
    [InlineData(InvoiceReference.Other, false)]
    public void Preceding_invoices_are_recognised(string? type, bool expected) => Assert.Equal(expected, new InvoiceReference { DocumentType = type }.IsInvoice);

    [Fact]
    public void Tax_ids_are_set_replaced_and_removed()
    {
        var party = new Party();
        party.SetTaxId(TaxRegistration.Vat, "DE1");
        party.SetTaxId(TaxRegistration.TaxNumber, "12/3");
        party.SetTaxId(TaxRegistration.Vat, "DE2");
        Assert.Equal(("DE2", "12/3", 2), (party.VatId, party.TaxNumber, party.TaxRegistrations!.Count));
        party.SetTaxId(TaxRegistration.Vat, null);
        Assert.Null(party.VatId);
    }

    [Theory]
    [InlineData(InvoiceFormat.ZugferdXml)]
    [InlineData(InvoiceFormat.XRechnungUbl)]
    public async Task Payment_reference_of_the_payment_comes_first(InvoiceFormat format)
    {
        var invoice = Samples.Invoice();
        invoice.Payment!.PaymentReference = "RF18";
        Assert.Equal("RF18", (await Samples.Read(Samples.Write(format, invoice))).PaymentReference);
    }
}
