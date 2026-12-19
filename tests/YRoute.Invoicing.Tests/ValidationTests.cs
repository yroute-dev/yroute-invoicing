namespace YRoute.Invoicing.Tests;

public class ValidationTests
{
    private static string[] Codes(Action<Invoice> change)
    {
        var invoice = Samples.Invoice();
        change(invoice);
        return InvoiceValidator.Validate(invoice).Select(i => i.Code).ToArray();
    }

    [Fact]
    public void A_correct_invoice_has_no_issues()
    {
        Assert.Empty(Codes(_ => { }));
        foreach (var format in Enum.GetValues<InvoiceFormat>())
            Assert.DoesNotContain(InvoiceValidator.CheckTarget(Samples.Invoice(), format), i => i.Severity == IssueSeverity.Error);
    }

    public static TheoryData<string, Action<Invoice>> Mistakes => new()
    {
        { "MISSING_INVOICE_NUMBER", i => i.Number = " " },
        { "MISSING_ISSUE_DATE", i => i.IssueDate = null },
        { "MISSING_SELLER", i => i.Seller = null },
        { "MISSING_SELLER_NAME", i => i.Seller!.Name = null },
        { "MISSING_BUYER", i => i.Buyer = null },
        { "MISSING_CURRENCY", i => i.Currency = null },
        { "MISSING_PAYABLE_AMOUNT", i => i.Totals!.Payable = null },
        { "MISSING_INVOICE_TYPE", i => i.TypeCode = null },
        { "UNKNOWN_INVOICE_TYPE", i => i.TypeCode = "rechnung" },
        { "FUTURE_ISSUE_DATE", i => (i.IssueDate, i.Payment) = (DateOnly.FromDateTime(DateTime.Today).AddDays(2), null) },
        { "DUE_DATE_BEFORE_ISSUE_DATE", i => i.Payment!.DueDate = i.IssueDate!.Value.AddDays(-1) },
        { "PERIOD_INVALID", i => (i.PeriodStart, i.PeriodEnd) = (new DateOnly(2026, 2, 1), new DateOnly(2026, 1, 1)) },
        { "UNKNOWN_CURRENCY_CODE", i => i.Currency = "EURO" },
        { "TAX_MISMATCH", i => i.Taxes[0].TaxAmount += 1 },
        { "NEGATIVE_TAX_RATE", i => i.Taxes[0].Rate = -19 },
        { "NET_TOTAL_MISMATCH", i => i.Totals!.ChargeTotal = 50 },
        { "GROSS_TOTAL_MISMATCH", i => (i.Totals!.GrossTotal, i.Totals.Payable) = (110, 110) },
        { "PAYABLE_AMOUNT_MISMATCH", i => i.Totals!.Payable = 1 },
        { "NO_LINE_ITEMS", i => i.Lines.Clear() },
        { "LINE_ITEM_AMOUNT_MISMATCH", i => i.Lines[0].AllowancesCharges.Clear() },
        { "LINE_SUM_MISMATCH", i => i.Totals!.LineTotal = null == i.Totals.LineTotal ? 0 : 80 },
        { "INVALID_VAT_ID_FORMAT", i => i.Seller!.VatId = "1" },
        { "INVALID_IBAN", i => i.Payment!.Iban = "DE89370400440532013001" },
    };

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void Finds(string code, Action<Invoice> mistake) => Assert.Contains(code, Codes(mistake));

    [Fact]
    public void Rounding_differences_are_accepted() => Assert.Empty(Codes(i => i.Totals!.TaxTotal += 0.05m));

    [Fact]
    public void Price_per_hundred_is_understood() => Assert.Empty(Codes(i => (i.Lines[1].UnitPrice, i.Lines[1].PriceBaseQuantity) = (2000, 100)));

    [Theory]
    [InlineData(null, true)]
    [InlineData("DE89 3704 0044 0532 0130 00", true)]
    [InlineData("gb82west12345698765432", true)]
    [InlineData("DE89370400440532013001", false)]
    [InlineData("DE8937", false)]
    [InlineData("DEXX370400440532013000", false)]
    [InlineData("DE89370400440532-13000", false)]
    public void Iban_check(string? iban, bool valid) => Assert.Equal(valid, Iban.Problem(iban) is null);

    public static TheoryData<string, Action<Invoice>> Gaps => new()
    {
        { "MISSING_BUYER_REFERENCE", i => i.BuyerReference = null },
        { "MISSING_SELLER_CONTACT", i => i.Seller!.ContactName = null },
        { "MISSING_SELLER_PHONE", i => i.Seller!.ContactPhone = null },
        { "MISSING_SELLER_EMAIL", i => i.Seller!.ContactEmail = null },
        { "MISSING_BUYER_CITY", i => i.Buyer!.Address!.City = null },
        { "MISSING_PAYMENT_MEANS", i => (i.Payment!.Iban, i.Payment.MeansCode) = (null, null) },
        { "MISSING_IBAN", i => i.Payment!.Iban = null },
        { "MISSING_MANDATE", i => i.Payment!.MeansCode = "59" },
        { "MISSING_CREDITOR_ID", i => i.Payment!.MeansCode = "59" },
        { "MISSING_DEBITED_IBAN", i => i.Payment!.MeansCode = "59" },
        { "MISSING_CARD_NUMBER", i => i.Payment!.MeansCode = "48" },
        { "MISSING_PAYMENT_TERMS", i => (i.Payment!.DueDate, i.Payment.Terms) = (null, null) },
        { "MISSING_BUYER_ELECTRONIC_ADDRESS", i => (i.Buyer!.ElectronicAddress, i.Buyer.VatId) = (null, null) },
        { "MISSING_TAX_CATEGORY", i => i.Lines[0].TaxCategory = null },
        { "MISSING_EXEMPTION_REASON", i => (i.Taxes[0].Category, i.Taxes[0].Rate) = ("AE", 0) },
        { "MISSING_ALLOWANCE_REASON", i => (i.AllowancesCharges[0].Reason, i.AllowancesCharges[0].ReasonCode) = (null, null) },
        { "UNKNOWN_UNIT", i => i.Lines[0].Unit = "Karton" },
        { "NEGATIVE_LINE_PRICE", i => i.Lines[0].UnitPrice = -1 },
        { "MISSING_INVOICE_TYPE", i => i.TypeCode = null },
    };

    [Theory]
    [MemberData(nameof(Gaps))]
    public void XRechnung_refuses_gaps_instead_of_filling_them(string code, Action<Invoice> gap)
    {
        var invoice = Samples.Invoice();
        gap(invoice);
        foreach (var format in new[] { InvoiceFormat.XRechnungUbl, InvoiceFormat.XRechnungCii })
            Assert.Contains(code, Assert.Throws<InvoiceIncompleteException>(() => Samples.Write(format, invoice)).Issues.Select(i => i.Code));
    }

    [Fact]
    public void Unusual_types_are_a_warning_in_xrechnung()
    {
        var invoice = Samples.Invoice();
        invoice.TypeCode = InvoiceTypeCodes.DebitNote;
        Assert.Equal("TYPE_NOT_RECOMMENDED", Assert.Single(InvoiceConverter.Write(invoice, InvoiceFormat.XRechnungUbl).Warnings).Code);
        Assert.Empty(InvoiceConverter.Write(invoice, InvoiceFormat.ZugferdXml).Warnings);
    }

    [Theory]
    [InlineData(InvoiceFormat.DsfinvK)]
    [InlineData(InvoiceFormat.Pdf)]
    [InlineData(InvoiceFormat.Image)]
    public void Some_formats_can_only_be_read(InvoiceFormat format) => Assert.Throws<NotSupportedException>(() => InvoiceConverter.Write(Samples.Invoice(), format));
}
