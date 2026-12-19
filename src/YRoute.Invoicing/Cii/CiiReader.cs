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
            InvoiceNumber = document.Val("ID"),
            InvoiceType = document.Val("TypeCode"),
            IssueDate = document.El("IssueDateTime").DateVal(),
            SpecificationId = context.El("GuidelineSpecifiedDocumentContextParameter").Val("ID"),
            BusinessProcessId = context.El("BusinessProcessSpecifiedDocumentContextParameter").Val("ID"),
            RoutingId = agreement.Val("BuyerReference"),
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
            CurrencyCode = settlement.Val("InvoiceCurrencyCode"),
            Invoicee = ReadParty(settlement.El("InvoiceeTradeParty")),
            BillingPeriodStart = period.El("StartDateTime").DateVal(),
            BillingPeriodEnd = period.El("EndDateTime").DateVal(),
            PaymentReference = settlement.Val("PaymentReference"),
            AllowancesAndCharges = settlement.Els("SpecifiedTradeAllowanceCharge").Select(ReadAllowance).OrNull(),
            LineItems = transaction.Els("IncludedSupplyChainTradeLineItem").Select((l, i) => ReadLine(l, i + 1)).ToList(),
            TaxSummaries = settlement.Els("ApplicableTradeTax").Select(t => new TaxSummary
            {
                Category = t.Val("CategoryCode") ?? "",
                Rate = t.Num("RateApplicablePercent") ?? 0,
                TaxableAmount = t.Num("BasisAmount") ?? 0,
                TaxAmount = t.Num("CalculatedAmount") ?? 0,
                ExemptionReason = t.Val("ExemptionReason"),
                ExemptionReasonCode = t.Val("ExemptionReasonCode"),
            }).ToList(),
        };

        foreach (var note in document.Els("IncludedNote")) invoice.AddNote(note.Val("Content"), note.Val("SubjectCode"));
        AddReference(invoice, delivery.El("DespatchAdviceReferencedDocument"), InvoiceReference.DeliveryNote);
        AddReference(invoice, delivery.El("DeliveryNoteReferencedDocument"), InvoiceReference.DeliveryNote);
        foreach (var e in settlement.Els("InvoiceReferencedDocument")) AddReference(invoice, e, InvoiceReference.Invoice);

        if (settlement.El("SpecifiedTradeSettlementHeaderMonetarySummation") is { } sum)
        {
            // TaxTotalAmount may appear a second time in the accounting currency of the seller.
            var tax = sum.Els("TaxTotalAmount").ToList();
            invoice.Totals = new InvoiceTotals
            {
                LineNetTotal = sum.Num("LineTotalAmount"),
                ChargeTotal = sum.Num("ChargeTotalAmount"),
                AllowanceTotal = sum.Num("AllowanceTotalAmount"),
                TaxExclusiveAmount = sum.Num("TaxBasisTotalAmount"),
                TaxTotal = Text.Decimal((tax.FirstOrDefault(t => (string?)t.Attribute("currencyID") == invoice.CurrencyCode)
                                         ?? tax.FirstOrDefault())?.Value),
                RoundingAmount = sum.Num("RoundingAmount"),
                TaxInclusiveAmount = sum.Num("GrandTotalAmount"),
                PrepaidAmount = sum.Num("TotalPrepaidAmount"),
                PayableAmount = sum.Num("DuePayableAmount"),
            };
        }

        invoice.Payment = ReadPayment(settlement);
        return invoice;
    }

    private static PaymentInformation? ReadPayment(XElement? settlement)
    {
        var means = settlement.El("SpecifiedTradeSettlementPaymentMeans");
        var account = means.El("PayeePartyCreditorFinancialAccount");
        var bank = means.El("PayeeSpecifiedCreditorFinancialInstitution");
        var terms = settlement.Els("SpecifiedTradePaymentTerms").ToList();
        if (means is null && terms.Count == 0) return null;

        var payment = new PaymentInformation
        {
            MeansCode = means.Val("TypeCode"),
            MeansText = means.Val("Information"),
            BankAccount = account is null && bank is null ? null : new BankAccount
            {
                Iban = account.Val("IBANID") ?? account.Val("ProprietaryID"),
                AccountName = account.Val("AccountName"),
                Bic = bank.Val("BICID"),
                BankName = bank.Val("Name"),
            },
            MandateReference = terms.Select(t => t.Val("DirectDebitMandateID")).FirstOrDefault(id => id is not null),
            CreditorId = settlement.Val("CreditorReferenceID"),
            DebitedIban = means.El("PayerPartyDebtorFinancialAccount").Val("IBANID"),
            CardNumber = means.El("ApplicableTradeSettlementFinancialCard").Val("ID"),
            CardHolder = means.El("ApplicableTradeSettlementFinancialCard").Val("CardholderName"),
            Terms = terms.Count == 0 ? null : new PaymentTerms
            {
                Description = Text.Clean(string.Join("\n", terms.Select(t => t.Val("Description")).OfType<string>())),
                DueDate = terms.Select(t => t.El("DueDateDateTime").DateVal()).FirstOrDefault(d => d is not null),
            },
        };
        if (payment.Terms is null) return payment;
        Skonto.ExtractFromTerms(payment.Terms);
        foreach (var discount in terms.Select(t => t.El("ApplicableTradePaymentDiscountTerms")).OfType<XElement>())
        {
            (payment.Terms.CashDiscounts ??= []).Add(new CashDiscount
            {
                Percent = discount.Num("CalculationPercent"),
                BaseAmount = discount.Num("BasisAmount"),
                Days = (int?)discount.Num("BasisPeriodMeasure"),
            });
        }
        return payment;
    }

    private static void AddReference(Invoice invoice, XElement? e, string type)
    {
        if (e.Val("IssuerAssignedID") is { } id)
            (invoice.References ??= []).Add(new InvoiceReference { DocumentType = type, DocumentId = id, IssueDate = e.El("FormattedIssueDateTime").DateVal() });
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
            PartyId = e.Val("ID") ?? Text.Clean(other?.Value),
            PartyIdScheme = e.Val("ID") is null ? (string?)other?.Attribute("schemeID") : null,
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
                State = address.Val("CountrySubDivisionName"),
                CountryCode = address.Val("CountryID"),
            },
        };
        foreach (var id in e.Els("SpecifiedTaxRegistration").Select(t => t.El("ID")).OfType<XElement>())
        {
            // "VA" is correct; "VAT" is a common mistake.
            if ((string?)id.Attribute("schemeID") is "VA" or "VAT") party.AddTaxId(TaxRegistration.Vat, id.Value.Replace(" ", ""));
            else party.AddTaxId(TaxRegistration.TaxNumber, id.Value);
        }
        return party;
    }

    private static AllowanceOrCharge ReadAllowance(XElement e) => new()
    {
        Type = e.El("ChargeIndicator")?.Value.Trim() is "true" or "1" ? AllowanceOrCharge.Charge : AllowanceOrCharge.Allowance,
        Amount = e.Num("ActualAmount"),
        Percent = e.Num("CalculationPercent"),
        BaseAmount = e.Num("BasisAmount"),
        Reason = e.Val("Reason"),
        Qualifier = e.Val("ReasonCode"),
        TaxCategory = e.El("CategoryTradeTax").Val("CategoryCode"),
        TaxRate = e.El("CategoryTradeTax").Num("RateApplicablePercent"),
    };

    private static LineItem ReadLine(XElement e, int number)
    {
        var document = e.El("AssociatedDocumentLineDocument");
        var product = e.El("SpecifiedTradeProduct");
        var agreement = e.El("SpecifiedLineTradeAgreement");
        var price = agreement.El("NetPriceProductTradePrice");
        var quantity = e.El("SpecifiedLineTradeDelivery").El("BilledQuantity");
        var settlement = e.El("SpecifiedLineTradeSettlement");
        var tax = settlement.El("ApplicableTradeTax");
        var period = settlement.El("BillingSpecifiedPeriod");
        var item = settlement.Els("AdditionalReferencedDocument").FirstOrDefault(d => d.Val("TypeCode") is "130" or null);
        return new LineItem
        {
            Id = document.Val("LineID") ?? number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Note = document.El("IncludedNote").Val("Content"),
            Name = product.Val("Name"),
            Description = product.Val("Description"),
            Gtin = Text.Clean(product.Els("GlobalID").FirstOrDefault(g => (string?)g.Attribute("schemeID") == "0160")?.Value),
            ArticleNumber = product.Val("SellerAssignedID"),
            BuyerReference = product.Val("BuyerAssignedID"),
            OrderLineReference = agreement.El("BuyerOrderReferencedDocument").Val("LineID"),
            Quantity = Text.Decimal(quantity?.Value),
            Unit = (string?)quantity?.Attribute("unitCode"),
            UnitPrice = price.Num("ChargeAmount"),
            PriceBaseQuantity = price.Num("BasisQuantity"),
            NetAmount = settlement.El("SpecifiedTradeSettlementLineMonetarySummation").Num("LineTotalAmount"),
            Tax = ModelAccess.LineTax(tax.Val("CategoryCode"), tax.Num("RateApplicablePercent")),
            AllowancesAndCharges = settlement.Els("SpecifiedTradeAllowanceCharge").Select(ReadAllowance).OrNull(),
            ObjectId = item.Val("IssuerAssignedID"),
            ObjectType = item.Val("TypeCode"),
            AccountCode = settlement.El("ReceivableSpecifiedTradeAccountingAccount").Val("ID"),
            BillingPeriodStart = period.El("StartDateTime").DateVal(),
            BillingPeriodEnd = period.El("EndDateTime").DateVal(),
        };
    }

    private static XElement? El(this XElement? e, string name) => e?.Element(Ns.Ram + name);
    private static IEnumerable<XElement> Els(this XElement? e, string name) => e?.Elements(Ns.Ram + name) ?? [];
    private static string? Val(this XElement? e, string name) => Text.Clean(e.El(name)?.Value);
    private static decimal? Num(this XElement? e, string name) => Text.Decimal(e.El(name)?.Value);
    private static string? DateVal(this XElement? e) => Text.Iso(e?.Value);
}
