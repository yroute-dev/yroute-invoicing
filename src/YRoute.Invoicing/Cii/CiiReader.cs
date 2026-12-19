using System.Xml.Linq;
using YRoute.Invoicing.Internal;

namespace YRoute.Invoicing.Cii;

/// <summary>Namespaces of the UN/CEFACT Cross Industry Invoice.</summary>
internal static class Ns
{
    public static readonly XNamespace Rsm = "urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100";
    public static readonly XNamespace Ram = "urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100";
    public static readonly XNamespace Udt = "urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100";
    public static readonly XNamespace Qdt = "urn:un:unece:uncefact:data:standard:QualifiedDataType:100";
}

/// <summary>Reads CII: ZUGFeRD 2.x, Factur-X and XRechnung CII.</summary>
internal static class CiiReader
{
    public static Invoice Read(byte[] xml)
    {
        var root = XmlText.Parse(xml);
        if (root.Name != Ns.Rsm + "CrossIndustryInvoice")
            throw new InvoiceFormatException(root.Name.LocalName == "CrossIndustryDocument"
                ? "ZUGFeRD 1.0 is not supported; the file needs at least ZUGFeRD 2.0."
                : $"Expected CrossIndustryInvoice, found {root.Name.LocalName}.");

        var context = root.Element(Ns.Rsm + "ExchangedDocumentContext");
        var document = root.Element(Ns.Rsm + "ExchangedDocument");
        var transaction = root.Element(Ns.Rsm + "SupplyChainTradeTransaction");
        var agreement = transaction.El("ApplicableHeaderTradeAgreement");
        var delivery = transaction.El("ApplicableHeaderTradeDelivery");
        var settlement = transaction.El("ApplicableHeaderTradeSettlement");
        var period = settlement.El("BillingSpecifiedPeriod");

        var invoice = new Invoice
        {
            Number = document.Val("ID"),
            TypeCode = document.Val("TypeCode"),
            IssueDate = document.El("IssueDateTime").DateVal(),
            Notes = document.Els("IncludedNote").Where(n => n.Val("Content") is not null)
                .Select(n => new InvoiceNote(n.Val("Content")!, n.Val("SubjectCode"))).ToList(),
            SpecificationId = context.El("GuidelineSpecifiedDocumentContextParameter").Val("ID"),
            BusinessProcessId = context.El("BusinessProcessSpecifiedDocumentContextParameter").Val("ID"),
            BuyerReference = agreement.Val("BuyerReference"),
            SalesOrderReference = agreement.El("SellerOrderReferencedDocument").Val("IssuerAssignedID"),
            PurchaseOrderReference = agreement.El("BuyerOrderReferencedDocument").Val("IssuerAssignedID"),
            ContractReference = agreement.El("ContractReferencedDocument").Val("IssuerAssignedID"),
            ProjectReference = agreement.El("SpecifiedProcuringProject").Val("ID"),
            TenderReference = agreement.Els("AdditionalReferencedDocument")
                .FirstOrDefault(d => d.Val("TypeCode") == "50").Val("IssuerAssignedID"),
            DeliveryTerms = agreement.El("ApplicableTradeDeliveryTerms").Val("DeliveryTypeCode"),
            Seller = ReadParty(agreement.El("SellerTradeParty")),
            Buyer = ReadParty(agreement.El("BuyerTradeParty")),
            DeliveryParty = ReadParty(delivery.El("ShipToTradeParty")),
            DeliveryDate = delivery.El("ActualDeliverySupplyChainEvent").El("OccurrenceDateTime").DateVal(),
            Currency = settlement.Val("InvoiceCurrencyCode"),
            Invoicee = ReadParty(settlement.El("InvoiceeTradeParty")),
            PeriodStart = period.El("StartDateTime").DateVal(),
            PeriodEnd = period.El("EndDateTime").DateVal(),
            AllowancesCharges = settlement.Els("SpecifiedTradeAllowanceCharge").Select(ReadAllowance).ToList(),
            Lines = transaction.Els("IncludedSupplyChainTradeLineItem").Select(ReadLine).ToList(),
            Taxes = settlement.Els("ApplicableTradeTax").Select(t => new TaxSubtotal
            {
                Category = t.Val("CategoryCode"),
                Rate = t.Num("RateApplicablePercent"),
                TaxableAmount = t.Num("BasisAmount"),
                TaxAmount = t.Num("CalculatedAmount"),
                ExemptionReason = t.Val("ExemptionReason"),
                ExemptionReasonCode = t.Val("ExemptionReasonCode"),
            }).ToList(),
        };

        AddReference(invoice, delivery.El("DespatchAdviceReferencedDocument"), ReferenceKind.DeliveryNote);
        AddReference(invoice, delivery.El("DeliveryNoteReferencedDocument"), ReferenceKind.DeliveryNote);
        foreach (var e in settlement.Els("InvoiceReferencedDocument")) AddReference(invoice, e, ReferenceKind.Invoice);

        if (settlement.El("SpecifiedTradeSettlementHeaderMonetarySummation") is { } sum)
        {
            // TaxTotalAmount may appear a second time in the accounting currency of the seller.
            var tax = sum.Els("TaxTotalAmount").ToList();
            invoice.Totals = new InvoiceTotals
            {
                LineTotal = sum.Num("LineTotalAmount"),
                ChargeTotal = sum.Num("ChargeTotalAmount"),
                AllowanceTotal = sum.Num("AllowanceTotalAmount"),
                NetTotal = sum.Num("TaxBasisTotalAmount"),
                TaxTotal = Text.Decimal((tax.FirstOrDefault(t => (string?)t.Attribute("currencyID") == invoice.Currency)
                                         ?? tax.FirstOrDefault())?.Value),
                Rounding = sum.Num("RoundingAmount"),
                GrossTotal = sum.Num("GrandTotalAmount"),
                Prepaid = sum.Num("TotalPrepaidAmount"),
                Payable = sum.Num("DuePayableAmount"),
            };
        }

        invoice.Payment = ReadPayment(settlement);
        return invoice;
    }

    private static Payment? ReadPayment(XElement? settlement)
    {
        var means = settlement.El("SpecifiedTradeSettlementPaymentMeans");
        var account = means.El("PayeePartyCreditorFinancialAccount");
        var bank = means.El("PayeeSpecifiedCreditorFinancialInstitution");
        var terms = settlement.Els("SpecifiedTradePaymentTerms").ToList();
        if (means is null && terms.Count == 0 && settlement.Val("PaymentReference") is null) return null;

        var payment = new Payment
        {
            MeansCode = means.Val("TypeCode"),
            MeansText = means.Val("Information"),
            Reference = settlement.Val("PaymentReference"),
            Iban = account.Val("IBANID") ?? account.Val("ProprietaryID"),
            AccountName = account.Val("AccountName"),
            Bic = bank.Val("BICID"),
            BankName = bank.Val("Name"),
            MandateReference = terms.Select(t => t.Val("DirectDebitMandateID")).FirstOrDefault(id => id is not null),
            CreditorId = settlement.Val("CreditorReferenceID"),
            DebitedIban = means.El("PayerPartyDebtorFinancialAccount").Val("IBANID"),
            CardNumber = means.El("ApplicableTradeSettlementFinancialCard").Val("ID"),
            CardHolder = means.El("ApplicableTradeSettlementFinancialCard").Val("CardholderName"),
            Terms = Text.Clean(string.Join("\n", terms.Select(t => t.Val("Description")).OfType<string>())),
            DueDate = terms.Select(t => t.El("DueDateDateTime").DateVal()).FirstOrDefault(d => d is not null),
        };
        Skonto.ExtractFromTerms(payment);
        foreach (var discount in terms.Select(t => t.El("ApplicableTradePaymentDiscountTerms")).OfType<XElement>())
        {
            payment.CashDiscounts.Add(new CashDiscount
            {
                Percent = discount.Num("CalculationPercent"),
                BaseAmount = discount.Num("BasisAmount"),
                Days = (int?)discount.Num("BasisPeriodMeasure"),
            });
        }
        return payment;
    }

    private static void AddReference(Invoice invoice, XElement? e, ReferenceKind kind)
    {
        if (e.Val("IssuerAssignedID") is { } id)
            invoice.References.Add(new DocumentReference { Kind = kind, Id = id, Date = e.El("FormattedIssueDateTime").DateVal() });
    }

    private static Party? ReadParty(XElement? e)
    {
        if (e is null) return null;
        var legal = e.El("SpecifiedLegalOrganization");
        var contact = e.El("DefinedTradeContact");
        var address = e.El("PostalTradeAddress");
        var uri = e.El("URIUniversalCommunication").El("URIID");
        var globals = e.Els("GlobalID").ToList();
        var other = globals.FirstOrDefault(g => (string?)g.Attribute("schemeID") != "0088");
        var party = new Party
        {
            Name = e.Val("Name"),
            TradingName = legal.Val("TradingBusinessName"),
            Description = e.Val("Description"),
            Gln = Text.Clean(globals.FirstOrDefault(g => (string?)g.Attribute("schemeID") == "0088")?.Value),
            Id = e.Val("ID") ?? Text.Clean(other?.Value),
            IdScheme = e.Val("ID") is null ? (string?)other?.Attribute("schemeID") : null,
            RegistrationId = legal.Val("ID"),
            RegistrationIdScheme = (string?)legal.El("ID")?.Attribute("schemeID"),
            ElectronicAddress = Text.Clean(uri?.Value),
            ElectronicAddressScheme = (string?)uri?.Attribute("schemeID"),
            ContactName = contact.Val("PersonName") ?? contact.Val("DepartmentName"),
            ContactPhone = contact.El("TelephoneUniversalCommunication").Val("CompleteNumber"),
            ContactEmail = contact.El("EmailURIUniversalCommunication").Val("URIID"),
            Address = address is null ? null : new Address
            {
                Street = address.Val("LineOne"),
                Additional = address.Val("LineTwo"),
                PostalCode = address.Val("PostcodeCode"),
                City = address.Val("CityName"),
                Region = address.Val("CountrySubDivisionName"),
                CountryCode = address.Val("CountryID"),
            },
        };
        foreach (var id in e.Els("SpecifiedTaxRegistration").Select(t => t.El("ID")).OfType<XElement>())
        {
            // "VA" is correct; "VAT" is a common mistake.
            if ((string?)id.Attribute("schemeID") is "VA" or "VAT") party.VatId ??= Text.Clean(id.Value)?.Replace(" ", "");
            else party.TaxNumber ??= Text.Clean(id.Value);
        }
        return party;
    }

    private static AllowanceCharge ReadAllowance(XElement e) => new()
    {
        IsCharge = e.El("ChargeIndicator")?.Value.Trim() is "true" or "1",
        Amount = e.Num("ActualAmount"),
        Percent = e.Num("CalculationPercent"),
        BaseAmount = e.Num("BasisAmount"),
        Reason = e.Val("Reason"),
        ReasonCode = e.Val("ReasonCode"),
        TaxCategory = e.El("CategoryTradeTax").Val("CategoryCode"),
        TaxRate = e.El("CategoryTradeTax").Num("RateApplicablePercent"),
    };

    private static InvoiceLine ReadLine(XElement e)
    {
        var document = e.El("AssociatedDocumentLineDocument");
        var product = e.El("SpecifiedTradeProduct");
        var agreement = e.El("SpecifiedLineTradeAgreement");
        var price = agreement.El("NetPriceProductTradePrice");
        var quantity = e.El("SpecifiedLineTradeDelivery").El("BilledQuantity");
        var settlement = e.El("SpecifiedLineTradeSettlement");
        var tax = settlement.El("ApplicableTradeTax");
        var period = settlement.El("BillingSpecifiedPeriod");
        return new InvoiceLine
        {
            Id = document.Val("LineID"),
            Note = document.El("IncludedNote").Val("Content"),
            Name = product.Val("Name"),
            Description = product.Val("Description"),
            Gtin = Text.Clean(product.Els("GlobalID").FirstOrDefault(g => (string?)g.Attribute("schemeID") == "0160")?.Value),
            SellerItemId = product.Val("SellerAssignedID"),
            BuyerItemId = product.Val("BuyerAssignedID"),
            OrderLineReference = agreement.El("BuyerOrderReferencedDocument").Val("LineID"),
            Quantity = Text.Decimal(quantity?.Value),
            Unit = (string?)quantity?.Attribute("unitCode"),
            UnitPrice = price.Num("ChargeAmount"),
            PriceBaseQuantity = price.Num("BasisQuantity"),
            NetAmount = settlement.El("SpecifiedTradeSettlementLineMonetarySummation").Num("LineTotalAmount"),
            TaxCategory = tax.Val("CategoryCode"),
            TaxRate = tax.Num("RateApplicablePercent"),
            AllowancesCharges = settlement.Els("SpecifiedTradeAllowanceCharge").Select(ReadAllowance).ToList(),
            ObjectId = settlement.Els("AdditionalReferencedDocument")
                .FirstOrDefault(d => d.Val("TypeCode") is "130" or null).Val("IssuerAssignedID"),
            AccountingReference = settlement.El("ReceivableSpecifiedTradeAccountingAccount").Val("ID"),
            PeriodStart = period.El("StartDateTime").DateVal(),
            PeriodEnd = period.El("EndDateTime").DateVal(),
        };
    }

    private static XElement? El(this XElement? e, string name) => e?.Element(Ns.Ram + name);
    private static IEnumerable<XElement> Els(this XElement? e, string name) => e?.Elements(Ns.Ram + name) ?? [];
    private static string? Val(this XElement? e, string name) => Text.Clean(e.El(name)?.Value);
    private static decimal? Num(this XElement? e, string name) => Text.Decimal(e.El(name)?.Value);
    private static DateOnly? DateVal(this XElement? e) => Text.Date(e?.Value);
}
