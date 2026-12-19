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
        { "MISSING_INVOICE_NUMBER", i => i.InvoiceNumber = " " },
        { "MISSING_ISSUE_DATE", i => i.IssueDate = null },
        { "MISSING_SELLER", i => i.Seller = null },
        { "MISSING_SELLER_NAME", i => i.Seller!.Name = null },
        { "MISSING_BUYER", i => i.Buyer = null },
        { "MISSING_CURRENCY", i => i.CurrencyCode = null },
        { "MISSING_PAYABLE_AMOUNT", i => i.Totals!.PayableAmount = null },
        { "MISSING_INVOICE_TYPE", i => i.InvoiceType = null },
        { "UNKNOWN_INVOICE_TYPE", i => i.InvoiceType = "rechnung" },
        { "FUTURE_ISSUE_DATE", i => (i.IssueDate, i.Payment) = (DateTime.Today.AddDays(2).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), null) },
        { "DUE_DATE_BEFORE_ISSUE_DATE", i => i.Payment!.Terms!.DueDate = "2026-01-30" },
        { "INVALID_DATE", i => i.IssueDate = "31. Januar" },
        { "INVALID_DATE", i => i.Payment!.Terms!.CashDiscounts![0].DiscountDate = "2026-02-30" },
        { "PERIOD_INVALID", i => (i.BillingPeriodStart, i.BillingPeriodEnd) = ("2026-02-01", "2026-01-01") },
        { "UNKNOWN_CURRENCY_CODE", i => i.CurrencyCode = "EURO" },
        { "TAX_MISMATCH", i => i.TaxSummaries![0].TaxAmount += 1 },
        { "TAX_AMOUNT_MISMATCH", i => i.TaxSummaries![0].Rate = 7 },
        { "TAXABLE_AMOUNT_MISMATCH", i => i.LineItems![1].Tax!.Rate = 19 },
        { "MISSING_PRECEDING_INVOICE", i => i.InvoiceType = DocumentTypeCodes.CreditNote },
        { "NEGATIVE_TAX_RATE", i => i.TaxSummaries![0].Rate = -19 },
        { "NET_TOTAL_MISMATCH", i => i.Totals!.ChargeTotal = 50 },
        { "GROSS_TOTAL_MISMATCH", i => (i.Totals!.TaxInclusiveAmount, i.Totals.PayableAmount) = (110, 110) },
        { "PAYABLE_AMOUNT_MISMATCH", i => i.Totals!.PayableAmount = 1 },
        { "NO_LINE_ITEMS", i => i.LineItems!.Clear() },
        { "LINE_ITEM_AMOUNT_MISMATCH", i => i.LineItems![0].AllowancesAndCharges!.Clear() },
        { "LINE_SUM_MISMATCH", i => i.Totals!.LineNetTotal = null == i.Totals.LineNetTotal ? 0 : 80 },
        { "INVALID_VAT_ID_FORMAT", i => i.Seller!.SetTaxId(TaxRegistration.Vat, "1") },
        { "INVALID_IBAN", i => i.Payment!.BankAccount!.Iban = "DE89370400440532013001" },
    };

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void Finds(string code, Action<Invoice> mistake) => Assert.Contains(code, Codes(mistake));

    [Fact]
    public void Rounding_differences_are_accepted() => Assert.Empty(Codes(i => i.Totals!.TaxTotal += 0.05m));

    /// <summary>The official rules accept differences below 1.00 in the VAT breakdown.</summary>
    [Theory]
    [InlineData(0.05, null)]
    [InlineData(0.06, IssueSeverity.Warning)]
    [InlineData(0.99, IssueSeverity.Warning)]
    [InlineData(1.00, IssueSeverity.Error)]
    [InlineData(-1.00, IssueSeverity.Error)]
    public void Wrong_vat_is_found(double difference, IssueSeverity? severity)
    {
        // All totals fit the wrong VAT, so that only the calculation itself gives it away.
        var invoice = Samples.Invoice();
        var d = (decimal)difference;
        invoice.TaxSummaries![0].TaxAmount += d;
        invoice.Totals!.TaxTotal += d;
        invoice.Totals.TaxInclusiveAmount += d;
        invoice.Totals.PayableAmount += d;

        var issues = InvoiceValidator.Validate(invoice);
        if (severity is null) Assert.Empty(issues);
        else Assert.Equal(("TAX_AMOUNT_MISMATCH", severity, "TaxSummaries[0].TaxAmount"), Assert.Single(issues) is var i ? (i.Code, i.Severity, i.Field) : default);
    }

    [Fact]
    public void A_rate_without_a_group_in_the_breakdown_is_found()
    {
        var invoice = Samples.Invoice();
        invoice.TaxSummaries!.RemoveAt(1);
        Assert.Contains(InvoiceValidator.Validate(invoice), i => i is { Code: "TAXABLE_AMOUNT_MISMATCH", Field: "TaxSummaries", Severity: IssueSeverity.Error });
    }

    [Fact]
    public void Reduced_category_of_edifact_matches_standard() => Assert.Empty(Codes(i => i.LineItems![1].Tax!.Category = TaxCategories.Reduced));

    [Fact]
    public void Negative_amounts_are_compared_with_their_sign() => Assert.DoesNotContain("TAX_AMOUNT_MISMATCH",
        Codes(i => (i.TaxSummaries![0].TaxableAmount, i.TaxSummaries![0].TaxAmount) = (-32.78m, -6.23m)));

    [Theory]
    [InlineData("381")]
    [InlineData("384")]
    public void Corrections_should_name_the_invoice(string type)
    {
        Assert.Contains("MISSING_PRECEDING_INVOICE", Codes(i => i.InvoiceType = type));
        Assert.Empty(Codes(i =>
        {
            i.InvoiceType = type;
            i.References = [new InvoiceReference { DocumentType = InvoiceReference.Invoice, DocumentId = "RE-1" }];
        }));
    }

    /// <summary>A faulty invoice can be converted, but not without a word.</summary>
    [Theory]
    [InlineData(InvoiceFormat.XRechnungUbl)]
    [InlineData(InvoiceFormat.XRechnungCii)]
    [InlineData(InvoiceFormat.Zugferd)]
    [InlineData(InvoiceFormat.ZugferdXml)]
    public void Writing_reports_wrong_amounts(InvoiceFormat format)
    {
        Assert.Empty(InvoiceConverter.Write(Samples.Invoice(), format).Warnings);

        var invoice = Samples.Invoice();
        invoice.TaxSummaries![0].TaxAmount += 2;
        invoice.Totals!.TaxInclusiveAmount += 0.01m; // the official rules want totals to match to the cent
        invoice.Payment!.BankAccount!.Iban = "DE89370400440532013001";
        var warnings = InvoiceConverter.Write(invoice, format).Warnings;
        Assert.All(warnings, w => Assert.Equal(IssueSeverity.Warning, w.Severity));
        Assert.Equal(["GROSS_TOTAL_MISMATCH", "INVALID_IBAN", "PAYABLE_AMOUNT_MISMATCH", "TAX_AMOUNT_MISMATCH", "TAX_MISMATCH"],
            warnings.Select(w => w.Code).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Price_per_hundred_is_understood() => Assert.Empty(Codes(i => (i.LineItems![1].UnitPrice, i.LineItems![1].PriceBaseQuantity) = (2000, 100)));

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
        { "MISSING_BUYER_REFERENCE", i => i.RoutingId = null },
        { "MISSING_SELLER_CONTACT", i => i.Seller!.ContactName = null },
        { "MISSING_SELLER_PHONE", i => i.Seller!.ContactPhone = null },
        { "MISSING_SELLER_EMAIL", i => i.Seller!.ContactEmail = null },
        { "MISSING_BUYER_CITY", i => i.Buyer!.Address!.City = null },
        { "MISSING_PAYMENT_MEANS", i => (i.Payment!.BankAccount, i.Payment.MeansCode) = (null, null) },
        { "MISSING_IBAN", i => i.Payment!.BankAccount!.Iban = null },
        { "MISSING_MANDATE", i => i.Payment!.MeansCode = "59" },
        { "MISSING_CREDITOR_ID", i => i.Payment!.MeansCode = "59" },
        { "MISSING_DEBITED_IBAN", i => i.Payment!.MeansCode = "59" },
        { "MISSING_CARD_NUMBER", i => i.Payment!.MeansCode = "48" },
        { "MISSING_PAYMENT_TERMS", i => i.Payment!.Terms = null },
        { "MISSING_BUYER_ELECTRONIC_ADDRESS", i => (i.Buyer!.ElectronicAddress, i.Buyer.TaxRegistrations) = (null, null) },
        { "MISSING_TAX_CATEGORY", i => i.LineItems![0].Tax = null },
        { "MISSING_TAX_RATE", i => i.LineItems![0].Tax!.Rate = 0 },
        { "MISSING_TAX_CATEGORY", i => i.TaxSummaries![0].Category = "" },
        { "MISSING_TAX_RATE", i => i.TaxSummaries![0].Rate = 0 },
        { "MISSING_TAXABLE_AMOUNT", i => i.TaxSummaries![0].TaxableAmount = 0 },
        { "MISSING_TAX_AMOUNT", i => i.TaxSummaries![0].TaxAmount = 0 },
        { "INVALID_DATE", i => i.DeliveryDate = "gestern" },
        { "MISSING_EXEMPTION_REASON", i => (i.TaxSummaries![0].Category, i.TaxSummaries![0].Rate) = ("AE", 0) },
        { "MISSING_ALLOWANCE_REASON", i => (i.AllowancesAndCharges![0].Reason, i.AllowancesAndCharges![0].Qualifier) = (null, null) },
        { "UNKNOWN_UNIT", i => i.LineItems![0].Unit = "Karton" },
        { "NEGATIVE_LINE_PRICE", i => i.LineItems![0].UnitPrice = -1 },
        { "MISSING_INVOICE_TYPE", i => i.InvoiceType = null },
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
        invoice.InvoiceType = DocumentTypeCodes.DebitNote;
        Assert.Equal("TYPE_NOT_RECOMMENDED", Assert.Single(InvoiceConverter.Write(invoice, InvoiceFormat.XRechnungUbl).Warnings).Code);
        Assert.Empty(InvoiceConverter.Write(invoice, InvoiceFormat.ZugferdXml).Warnings);
    }

    [Theory]
    [InlineData(InvoiceFormat.DsfinvK)]
    [InlineData(InvoiceFormat.Pdf)]
    [InlineData(InvoiceFormat.Image)]
    public void Some_formats_can_only_be_read(InvoiceFormat format) => Assert.Throws<NotSupportedException>(() => InvoiceConverter.Write(Samples.Invoice(), format));
}
