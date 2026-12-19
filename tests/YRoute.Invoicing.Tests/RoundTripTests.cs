using System.Text;

namespace YRoute.Invoicing.Tests;

public class RoundTripTests
{
    [Theory]
    [InlineData(InvoiceFormat.Zugferd)]
    [InlineData(InvoiceFormat.ZugferdXml)]
    [InlineData(InvoiceFormat.XRechnungUbl)]
    [InlineData(InvoiceFormat.XRechnungCii)]
    public async Task En16931_formats_keep_everything(InvoiceFormat format)
    {
        var bytes = Samples.Write(format);
        var read = await Samples.Read(bytes);

        Assert.Equal(format, InvoiceConverter.DetectFormat(bytes));
        var expected = Samples.Invoice();
        // Not part of EN 16931, or only there after reading.
        expected.Language = null;
        (expected.SpecificationId, expected.BusinessProcessId) = (read.SpecificationId, read.BusinessProcessId);
        // UBL allows the buyer one identifier only.
        if (format == InvoiceFormat.XRechnungUbl) expected.Buyer!.PartyId = null;
        Assert.Equal(Samples.Json(expected), Samples.Json(read));
    }

    [Theory]
    [InlineData(InvoiceFormat.Edifact)]
    [InlineData(InvoiceFormat.EdifactXml)]
    public async Task Edifact_keeps_everything_it_has_a_place_for(InvoiceFormat format)
    {
        var bytes = Samples.Write(format);
        var read = await Samples.Read(bytes);

        Assert.Equal(format, InvoiceConverter.DetectFormat(bytes));
        var expected = Samples.Invoice();
        expected.Edifact = new EdifactEnvelope
        {
            Sender = "4000001000005", SenderQualifier = "14", Recipient = "4000002000004", RecipientQualifier = "14",
            PreparedAt = new DateTime(2026, 1, 31, 10, 30, 0), ControlReference = "RE-2026-0042", MessageReference = "1",
        };
        expected.References = [new InvoiceReference { DocumentType = InvoiceReference.Order, DocumentId = "B-4711", RffQualifier = "ON" }];
        expected.LineItems![1].Unit = "PCE";
        (expected.AllowancesAndCharges![0].TaxCategory, expected.AllowancesAndCharges![0].TaxRate) = (null, null);
        expected.Totals!.AllowanceTotal = 0;
        (expected.Payment!.MeansCode, expected.PaymentReference, expected.Payment.Terms!.Description) = (null, null, null);
        (expected.Seller!.NadIdQualifier, expected.Buyer!.NadIdQualifier) = ("9", "9");
        Assert.Equal(Samples.Json(expected), Samples.Json(read));
    }

    [Theory]
    [InlineData(InvoiceFormat.Zugferd)]
    [InlineData(InvoiceFormat.XRechnungUbl)]
    [InlineData(InvoiceFormat.XRechnungCii)]
    public async Task Direct_debits_and_card_payments_survive(InvoiceFormat format)
    {
        var debit = Samples.Invoice();
        debit.Payment = new PaymentInformation { MeansCode = "59", MandateReference = "M-1", CreditorId = "DE98ZZZ09999999999", DebitedIban = "DE89370400440532013000", Terms = new PaymentTerms { DueDate = "2026-03-02" } };
        var read = (await Samples.Read(Samples.Write(format, debit))).Payment!;
        Assert.Equal(("59", "M-1", "DE98ZZZ09999999999", "DE89370400440532013000", null), (read.MeansCode, read.MandateReference, read.CreditorId, read.DebitedIban, read.BankAccount?.Iban));

        var card = Samples.Invoice();
        card.Payment = new PaymentInformation { MeansCode = "48", CardNumber = "1234", CardHolder = "Kim Beispiel", Terms = new PaymentTerms { Description = "Bezahlt." } };
        read = (await Samples.Read(Samples.Write(format, card))).Payment!;
        Assert.Equal(("48", "1234", "Kim Beispiel"), (read.MeansCode, read.CardNumber, read.CardHolder));
    }

    [Theory]
    [InlineData(InvoiceFormat.XRechnungUbl)]
    [InlineData(InvoiceFormat.XRechnungCii)]
    public async Task Edifact_discounts_become_en16931_allowances(InvoiceFormat format)
    {
        var invoice = Samples.Invoice();
        // 10 % of 87.78, then 3 % of the rest; the last percentage fits nothing.
        invoice.AllowancesAndCharges =
        [
            new AllowanceOrCharge { Amount = 8.78m, Percent = 10, Qualifier = "DI", TaxCategory = "S", TaxRate = 19 },
            new AllowanceOrCharge { Amount = 2.37m, Percent = 3, Qualifier = "XYZ", TaxCategory = "S", TaxRate = 19 },
            new AllowanceOrCharge { Amount = 1, Percent = 50, Reason = "Treue", TaxCategory = "S", TaxRate = 19 },
        ];
        (invoice.TaxSummaries![0].TaxableAmount, invoice.TaxSummaries![0].TaxAmount) = (15.63m, 2.97m);
        invoice.Totals = new InvoiceTotals { LineNetTotal = 87.78m, AllowanceTotal = 12.15m, TaxExclusiveAmount = 75.63m, TaxTotal = 7.17m, TaxInclusiveAmount = 82.80m, PayableAmount = 82.80m };
        var document = InvoiceConverter.Write(invoice, format);

        Assert.Equal("ALLOWANCE_PERCENT_NOT_WRITTEN", Assert.Single(document.Warnings).Code);
        Assert.Equal([("95", null, 87.78m, 10m), (null, "XYZ", 79m, 3m), (null, "Treue", null, null)],
            (await Samples.Read(document.Content)).AllowancesAndCharges!.Select(a => (a.Qualifier, a.Reason, a.BaseAmount, a.Percent)));
    }

    [Fact]
    public async Task Not_taxable_invoices_state_rate_zero_in_the_breakdown()
    {
        var invoice = Samples.Invoice();
        foreach (var line in invoice.LineItems!) line.Tax = new LineItemTax { Category = "O" };
        (invoice.AllowancesAndCharges![0].TaxCategory, invoice.AllowancesAndCharges![0].TaxRate) = ("O", null);
        invoice.TaxSummaries = [new TaxSummary { Category = "O", Rate = 0, TaxableAmount = 92.78m, TaxAmount = 0, ExemptionReason = "Nicht steuerbar" }];
        foreach (var format in new[] { InvoiceFormat.XRechnungUbl, InvoiceFormat.XRechnungCii })
        {
            var read = await Samples.Read(Samples.Write(format, invoice));
            Assert.Equal((0m, "O", 0m), (read.TaxSummaries!.Single().Rate, read.LineItems![0].Tax!.Category, read.LineItems![0].Tax!.Rate));
        }
    }

    [Fact]
    public async Task Json_is_lossless()
    {
        var read = await Samples.Read(Samples.Write(InvoiceFormat.Json));
        Assert.Equal(Samples.Json(Samples.Invoice()), Samples.Json(read));
    }

    [Fact]
    public async Task Converting_from_edifact_to_xrechnung_works_in_one_call()
    {
        var edifact = Samples.Invoice();
        edifact.Payment!.Terms!.CashDiscounts = [new CashDiscount { Percent = 3, DiscountDate = "2026-02-10" }];
        edifact.AllowancesAndCharges!.Clear();
        edifact.LineItems!.RemoveAt(1);
        edifact.TaxSummaries!.RemoveAt(1);

        var result = await new InvoiceConverter().ConvertAsync(Samples.Write(InvoiceFormat.Edifact, edifact), InvoiceFormat.XRechnungUbl);

        Assert.Equal(".xml", result.FileExtension);
        // XRechnung wants days; the date from EDIFACT is counted from the issue date.
        Assert.Contains("#SKONTO#TAGE=10#PROZENT=3.00#", Encoding.UTF8.GetString(result.Content));
    }

    [Theory]
    [InlineData("381", "CreditNote")]
    [InlineData("380", "Invoice")]
    [InlineData("384", "Invoice")]
    public async Task Credit_notes_are_their_own_document_in_ubl(string code, string root)
    {
        var invoice = Samples.Invoice();
        invoice.InvoiceType = code;
        invoice.ProjectReference = "P-1";
        invoice.References = [new InvoiceReference { DocumentType = InvoiceReference.Invoice, DocumentId = "RE-1", IssueDate = "2026-01-02" }];
        var bytes = Samples.Write(InvoiceFormat.XRechnungUbl, invoice);

        Assert.Equal(root, System.Xml.Linq.XDocument.Parse(Encoding.UTF8.GetString(bytes)).Root!.Name.LocalName);
        var read = await Samples.Read(bytes);
        Assert.Equal(code, read.InvoiceType);
        Assert.Equal("P-1", read.ProjectReference);
        Assert.Equal("2026-03-02", read.Payment!.Terms!.DueDate);
        Assert.Equal(2.5m, read.LineItems![0].Quantity);
        Assert.Equal("RE-1", Assert.Single(read.References!).DocumentId);
    }

    [Fact]
    public async Task Text_outside_latin1_survives_in_edifact()
    {
        var invoice = Samples.Invoice();
        invoice.Buyer!.Name = "Łódź Handel – 3 €";
        var read = await Samples.Read(Samples.Write(InvoiceFormat.Edifact, invoice));
        Assert.Equal("Łódź Handel – 3 €", read.Buyer!.Name);
    }

    [Fact]
    public async Task Long_names_survive_in_edifact()
    {
        var invoice = Samples.Invoice();
        invoice.LineItems![0].Name = "Ein sehr langer Artikelname, der in EDIFACT auf mehrere Stücke von je 35 Zeichen verteilt werden muss, weil er sonst fehlt";
        foreach (var format in new[] { InvoiceFormat.Edifact, InvoiceFormat.EdifactXml })
            Assert.Equal(invoice.LineItems![0].Name, (await Samples.Read(Samples.Write(format, invoice))).LineItems![0].Name);
    }
}
