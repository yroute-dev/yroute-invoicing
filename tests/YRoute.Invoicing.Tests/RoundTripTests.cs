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
        if (format == InvoiceFormat.XRechnungUbl) expected.Buyer!.Id = null;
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
        expected.References = [new DocumentReference { Kind = ReferenceKind.Order, Id = "B-4711", Qualifier = "ON" }];
        expected.Lines[1].Unit = "PCE";
        (expected.AllowancesCharges[0].TaxCategory, expected.AllowancesCharges[0].TaxRate) = (null, null);
        expected.Totals!.AllowanceTotal = 0;
        (expected.Payment!.MeansCode, expected.Payment.Reference, expected.Payment.Terms) = (null, null, null);
        Assert.Equal(Samples.Json(expected), Samples.Json(read));
    }

    [Theory]
    [InlineData(InvoiceFormat.Zugferd)]
    [InlineData(InvoiceFormat.XRechnungUbl)]
    [InlineData(InvoiceFormat.XRechnungCii)]
    public async Task Direct_debits_and_card_payments_survive(InvoiceFormat format)
    {
        var debit = Samples.Invoice();
        debit.Payment = new Payment { MeansCode = "59", MandateReference = "M-1", CreditorId = "DE98ZZZ09999999999", DebitedIban = "DE89370400440532013000", DueDate = new DateOnly(2026, 3, 2) };
        var read = (await Samples.Read(Samples.Write(format, debit))).Payment!;
        Assert.Equal(("59", "M-1", "DE98ZZZ09999999999", "DE89370400440532013000", null), (read.MeansCode, read.MandateReference, read.CreditorId, read.DebitedIban, read.Iban));

        var card = Samples.Invoice();
        card.Payment = new Payment { MeansCode = "48", CardNumber = "1234", CardHolder = "Kim Beispiel", Terms = "Bezahlt." };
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
        invoice.AllowancesCharges =
        [
            new AllowanceCharge { Amount = 8.78m, Percent = 10, ReasonCode = "DI", TaxCategory = "S", TaxRate = 19 },
            new AllowanceCharge { Amount = 2.37m, Percent = 3, ReasonCode = "XYZ", TaxCategory = "S", TaxRate = 19 },
            new AllowanceCharge { Amount = 1, Percent = 50, Reason = "Treue", TaxCategory = "S", TaxRate = 19 },
        ];
        (invoice.Taxes[0].TaxableAmount, invoice.Taxes[0].TaxAmount) = (15.63m, 2.97m);
        invoice.Totals = new InvoiceTotals { LineTotal = 87.78m, AllowanceTotal = 12.15m, NetTotal = 75.63m, TaxTotal = 7.17m, GrossTotal = 82.80m, Payable = 82.80m };
        var document = InvoiceConverter.Write(invoice, format);

        Assert.Equal("ALLOWANCE_PERCENT_NOT_WRITTEN", Assert.Single(document.Warnings).Code);
        Assert.Equal([("95", null, 87.78m, 10m), (null, "XYZ", 79m, 3m), (null, "Treue", null, null)],
            (await Samples.Read(document.Content)).AllowancesCharges.Select(a => (a.ReasonCode, a.Reason, a.BaseAmount, a.Percent)));
    }

    [Fact]
    public async Task Not_taxable_invoices_state_rate_zero_in_the_breakdown()
    {
        var invoice = Samples.Invoice();
        foreach (var line in invoice.Lines) (line.TaxCategory, line.TaxRate) = ("O", null);
        (invoice.AllowancesCharges[0].TaxCategory, invoice.AllowancesCharges[0].TaxRate) = ("O", null);
        invoice.Taxes = [new TaxSubtotal { Category = "O", TaxableAmount = 92.78m, TaxAmount = 0, ExemptionReason = "Nicht steuerbar" }];
        foreach (var format in new[] { InvoiceFormat.XRechnungUbl, InvoiceFormat.XRechnungCii })
        {
            var read = await Samples.Read(Samples.Write(format, invoice));
            Assert.Equal((0m, null), (read.Taxes.Single().Rate, read.Lines[0].TaxRate));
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
        edifact.Payment!.CashDiscounts = [new CashDiscount { Percent = 3, Until = new DateOnly(2026, 2, 10) }];
        edifact.AllowancesCharges.Clear();
        edifact.Lines.RemoveAt(1);
        edifact.Taxes.RemoveAt(1);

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
        invoice.TypeCode = code;
        invoice.ProjectReference = "P-1";
        invoice.References.Add(new DocumentReference { Kind = ReferenceKind.Invoice, Id = "RE-1", Date = new DateOnly(2026, 1, 2) });
        var bytes = Samples.Write(InvoiceFormat.XRechnungUbl, invoice);

        Assert.Equal(root, System.Xml.Linq.XDocument.Parse(Encoding.UTF8.GetString(bytes)).Root!.Name.LocalName);
        var read = await Samples.Read(bytes);
        Assert.Equal(code, read.TypeCode);
        Assert.Equal("P-1", read.ProjectReference);
        Assert.Equal(new DateOnly(2026, 3, 2), read.Payment!.DueDate);
        Assert.Equal(2.5m, read.Lines[0].Quantity);
        Assert.Equal("RE-1", Assert.Single(read.References).Id);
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
        invoice.Lines[0].Name = "Ein sehr langer Artikelname, der in EDIFACT auf mehrere Stücke von je 35 Zeichen verteilt werden muss, weil er sonst fehlt";
        foreach (var format in new[] { InvoiceFormat.Edifact, InvoiceFormat.EdifactXml })
            Assert.Equal(invoice.Lines[0].Name, (await Samples.Read(Samples.Write(format, invoice))).Lines[0].Name);
    }
}
