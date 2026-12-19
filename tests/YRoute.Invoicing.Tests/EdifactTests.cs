using System.Text;

namespace YRoute.Invoicing.Tests;

public class EdifactTests
{
    private const string Message = """
        UNB+UNOC:3+4000001000005:14+4000002000004:14+260131:1030+77++APP'
        UNH+5+INVOIC:D:96A:UN:EAN008'
        BGM+381+G-7+9'
        DTM+137:20260131:102'
        DTM+35:20260128:102'
        FTX+AAI+1++Erste Zeile:zweite Zeile+DE'
        RFF+ON:B-1'
        DTM+171:20260105:102'
        RFF+DQ:L-1'
        NAD+BY+12345::92++K?+S Handel?: Nord+Am Markt 5+Hamburg++20095+DE'
        RFF+API:999'
        RFF+IT:100'
        NAD+SU+4000001000005::9++Muster GmbH+Hauptstr. 1+M?'Stadt++80331+DE'
        FII+BK+DE89370400440532013000:Muster+COBADEFFXXX::::::Musterbank'
        RFF+VA:DE123456789'
        CTA++:Vertrieb'
        COM+089 1:TE'
        COM+v@muster.example:EM'
        TAX+7+VAT+++:::19'
        CUX+2:EUR:4'
        PAT+3'
        DTM+209:20260201:102'
        PAT+3'
        DTM+13:20260302:102'
        PAT+22+6+5::D:14'
        DTM+12:20260214:102'
        PCD+7:3:13'
        TOD+++CIP'
        ALC+A+++1+DI'
        PCD+3:10'
        MOA+8:10'
        LIN+1++4000001000012:EN'
        PIA+1+S-8:SA'
        IMD+A++:::Stuhl '
        QTY+47:2.5:PCE'
        QTY+46:3:PCE'
        MOA+203:100'
        PRI+AAA:40:::1:PCE'
        RFF+VN:A-9'
        DTM+171:20260104:102'
        TAX+7+VAT+++:::19+S'
        MOA+124:17.1'
        UNS+S'
        MOA+124:17.1'
        MOA+86:107.1'
        MOA+79:100'
        MOA+131:-10'
        MOA+125:90'
        TAX+7+VAT+++:::19'
        MOA+124:17.1'
        MOA+125:90'
        UNT+48+5'
        """;

    [Fact]
    public async Task Reads_a_complete_message()
    {
        var i = await Samples.Read(Message);

        Assert.Equal(("381", "G-7", "EUR", "DE"), (i.InvoiceType, i.InvoiceNumber, i.CurrencyCode, i.Language));
        Assert.Equal(("2026-01-31", "2026-01-28"), (i.IssueDate, i.DeliveryDate));
        Assert.Equal("Erste Zeile zweite Zeile", i.Note);
        Assert.Equal("B-1", i.PurchaseOrderReference);
        Assert.Equal([InvoiceReference.Order, InvoiceReference.DeliveryNote], i.References!.Select(r => r.DocumentType));
        Assert.Equal("2026-01-05", i.References![0].IssueDate);
        Assert.Equal(("77", "APP", "5"), (i.Edifact!.ControlReference, i.Edifact.ApplicationReference, i.Edifact.MessageReference));

        // Released separators belong to the text.
        Assert.Equal("K+S Handel: Nord", i.Buyer!.Name);
        Assert.Equal("M'Stadt", i.Seller!.Address!.City);
        // Agency 92 is a number of the partners, not a GLN.
        Assert.Equal((null, "100"), (i.Buyer.Gln, i.Buyer.PartyId));
        Assert.Equal(("4000001000005", "DE123456789"), (i.Seller.Gln, i.Seller.VatId));
        Assert.Equal(("Vertrieb", "089 1", "v@muster.example", null), (i.Seller.ContactName, i.Seller.ContactPhone, i.Seller.ContactEmail, i.Seller.ElectronicAddress));

        Assert.Equal(("DE89370400440532013000", "COBADEFFXXX", "Musterbank"), (i.Payment!.BankAccount!.Iban, i.Payment.BankAccount.Bic, i.Payment.BankAccount.BankName));
        Assert.Equal(("2026-03-02", "2026-02-01"), (i.Payment.Terms!.DueDate, i.Payment.Terms.MaturityDate));
        var discount = Assert.Single(i.Payment.Terms.CashDiscounts!);
        Assert.Equal((3m, 14, "2026-02-14"), (discount.Percent, discount.Days, discount.DiscountDate));
        Assert.Equal("CIP", i.DeliveryTerms);

        var line = Assert.Single(i.LineItems!);
        Assert.Equal(("4000001000012", "S-8", "Stuhl"), (line.Gtin, line.ArticleNumber, line.Name));
        Assert.Equal((2.5m, 3m, 40m, 1m, 100m, 17.1m), (line.Quantity, line.DeliveredQuantity, line.UnitPrice, line.PriceBaseQuantity, line.NetAmount, line.Tax!.Amount));
        var order = Assert.Single(line.References!);
        Assert.Equal(("VN", InvoiceReference.Other, "2026-01-04"), (order.RffQualifier, order.DocumentType, order.IssueDate));

        // The balance of allowances is negative in the file, the allowance itself is positive.
        Assert.Equal((100m, 10m, null, 90m, 17.1m, 107.1m, 107.1m),
            (i.Totals!.LineNetTotal, i.Totals.AllowanceTotal, i.Totals.ChargeTotal, i.Totals.TaxExclusiveAmount, i.Totals.TaxTotal, i.Totals.TaxInclusiveAmount, i.Totals.PayableAmount));
        var tax = Assert.Single(i.TaxSummaries!);
        Assert.Equal(("S", 19m, 90m, 17.1m), (tax.Category, tax.Rate, tax.TaxableAmount, tax.TaxAmount));
        Assert.Equal(("S", 19m, 10m), (i.AllowancesAndCharges!.Single().TaxCategory, i.AllowancesAndCharges!.Single().TaxRate, i.AllowancesAndCharges!.Single().Percent));
        Assert.DoesNotContain(InvoiceValidator.Validate(i), x => x.Severity == IssueSeverity.Error);
    }

    [Fact]
    public async Task Positive_allowance_balance_is_understood()
    {
        var i = await Samples.Read(Message.Replace("MOA+131:-10'", "MOA+131:10'"));
        Assert.Equal((10m, null), (i.Totals!.AllowanceTotal, i.Totals.ChargeTotal));
    }

    [Fact]
    public async Task A_zero_rate_without_category_is_not_guessed()
    {
        var i = await Samples.Read(Message.Replace("TAX+7+VAT+++:::19'", "TAX+7+VAT+++:::0'"));
        Assert.Equal("", i.TaxSummaries!.Single().Category);
        Assert.Contains(InvoiceValidator.CheckTarget(i, InvoiceFormat.ZugferdXml), x => x.Code == "MISSING_TAX_CATEGORY");
    }

    [Fact]
    public async Task Own_separators_and_latin1_are_read()
    {
        var text = "UNA|*,! ~UNB*UNOC|3*1|14*2|14*260131|1030*1~UNH*1*INVOIC|D|96A|UN~BGM*380*Ä!*1~UNT*3*1~UNZ*1*1~";
        var i = await Samples.Read(Encoding.Latin1.GetBytes(text));
        Assert.Equal("Ä*1", i.InvoiceNumber);
    }

    [Fact]
    public async Task Time_without_leading_zeros_is_read()
    {
        var i = await Samples.Read(Message.Replace("260131:1030", "260131:148"));
        Assert.Equal(new DateTime(2026, 1, 31, 1, 48, 0), i.Edifact!.PreparedAt);
    }

    [Fact]
    public async Task Line_break_after_a_released_apostrophe_is_no_text()
    {
        // Some systems break the line after every apostrophe, even inside a text.
        var i = await Samples.Read(Message.Replace(":::Stuhl '", ":::Press ?'\nn Go'"));
        Assert.Equal("Press 'n Go", i.LineItems![0].Name);
    }

    [Fact]
    public async Task Several_messages_give_several_invoices()
    {
        var two = Encoding.UTF8.GetBytes(Message + "UNH+6+INVOIC:D:96A:UN'BGM+380+R-8+9'UNT+3+6'UNZ+2+77'");
        Assert.Equal(["G-7", "R-8"], (await new InvoiceConverter().ReadAllAsync(two)).Select(i => i.InvoiceNumber));
        await Assert.ThrowsAsync<InvoiceFormatException>(() => Samples.Read(two));
    }

    [Fact]
    public async Task Other_messages_are_refused() =>
        await Assert.ThrowsAsync<InvoiceFormatException>(() => Samples.Read("UNB+UNOC:3+1+2+260131:1030+1'UNH+1+ORDERS:D:96A:UN'BGM+220+1'UNT+3+1'"));

    [Fact]
    public void Written_message_has_the_right_shape()
    {
        var segments = Encoding.Latin1.GetString(Samples.Write(InvoiceFormat.Edifact)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("UNA:+.? '", segments[0]);
        Assert.Equal("UNB+UNOC:3+4000001000005:14+4000002000004:14+260131:1030+RE-2026-0042'", segments[1]);
        Assert.Contains("LIN+1++4000001000012:EN'", segments);
        Assert.Contains("IMD+A++:::Schraube M8?: verzinkt ?+ gehärtet'", segments);
        Assert.Contains("QTY+47:2.5:KGM'", segments);
        // UNT counts the segments from UNH to UNT.
        Assert.Equal($"UNT+{segments.Length - 3}+1'", segments[^2]);
        Assert.Equal("UNZ+1+RE-2026-0042'", segments[^1]);
    }

    [Fact]
    public void Nothing_is_invented_for_missing_partners()
    {
        var invoice = Samples.Invoice();
        (invoice.Seller!.Gln, invoice.Buyer!.Gln) = (null, null);
        var e = Assert.Throws<InvoiceIncompleteException>(() => Samples.Write(InvoiceFormat.Edifact, invoice));
        Assert.Equal(["MISSING_EDIFACT_SENDER", "MISSING_EDIFACT_RECIPIENT"], e.Issues.Select(i => i.Code));
    }

    [Fact]
    public void Xml_uses_the_segment_groups_of_the_message()
    {
        var root = System.Xml.Linq.XElement.Parse(Encoding.UTF8.GetString(Samples.Write(InvoiceFormat.EdifactXml)));
        var message = root.Element("Message")!;

        Assert.Equal("S_UNB Message S_UNZ", string.Join(' ', root.Elements().Select(e => e.Name.LocalName)));
        Assert.Equal("96A", (string?)message.Attribute("release"));
        Assert.Equal(2, message.Elements("G_Group_2").Count());
        Assert.Equal("DE123456789", message.Elements("G_Group_2").Last().Elements("G_Group_3").First().Element("S_RFF")!.Element("C_C506")!.Element("D_1154")!.Value);
        var line = message.Elements("G_Group_25").First();
        Assert.Equal("2.5", line.Element("S_QTY")!.Element("C_C186")!.Element("D_6060")!.Value);
        Assert.Equal("27.78", line.Element("G_Group_26")!.Element("S_MOA")!.Element("C_C516")!.Element("D_5004")!.Value);
        Assert.NotNull(line.Element("G_Group_28")!.Element("S_PRI"));
        Assert.NotNull(line.Element("G_Group_33")!.Element("S_TAX"));
        Assert.Equal("3.08", line.Element("G_Group_38")!.Elements("G_Group_41").First().Element("S_MOA")!.Element("C_C516")!.Element("D_5004")!.Value);
        Assert.Equal(2, message.Elements("G_Group_50").Count());
    }
}
