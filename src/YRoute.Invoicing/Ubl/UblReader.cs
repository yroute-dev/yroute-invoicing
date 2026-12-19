using System.Xml.Linq;
using YRoute.Invoicing.Internal;

namespace YRoute.Invoicing.Ubl;

/// <summary>Namespaces of UBL 2.1.</summary>
internal static class Ns
{
    public static readonly XNamespace Invoice = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
    public static readonly XNamespace CreditNote = "urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2";
    public static readonly XNamespace Cac = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
    public static readonly XNamespace Cbc = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";
}

/// <summary>Reads UBL 2.1 invoices and credit notes: XRechnung and Peppol BIS Billing.</summary>
internal static class UblReader
{
    public static Invoice Read(byte[] xml)
    {
        var root = XmlText.Parse(xml);
        var isCreditNote = root.Name == Ns.CreditNote + "CreditNote";
        if (!isCreditNote && root.Name != Ns.Invoice + "Invoice")
            throw new InvoiceFormatException($"Expected a UBL Invoice or CreditNote, found {root.Name.LocalName}.");

        var delivery = root.A("Delivery");
        var location = delivery.A("DeliveryLocation");
        var period = root.A("InvoicePeriod");
        var lineQuantity = isCreditNote ? "CreditedQuantity" : "InvoicedQuantity";

        var invoice = new Invoice
        {
            SpecificationId = root.B("CustomizationID"),
            BusinessProcessId = root.B("ProfileID"),
            InvoiceNumber = root.B("ID"),
            IssueDate = root.D("IssueDate"),
            InvoiceType = root.B(isCreditNote ? "CreditNoteTypeCode" : "InvoiceTypeCode"),
            CurrencyCode = root.B("DocumentCurrencyCode"),
            RoutingId = root.B("BuyerReference"),
            PurchaseOrderReference = root.A("OrderReference").B("ID"),
            SalesOrderReference = root.A("OrderReference").B("SalesOrderID"),
            ContractReference = root.A("ContractDocumentReference").B("ID"),
            // A UBL credit note has no ProjectReference; the binding uses a document reference with type 50.
            ProjectReference = root.A("ProjectReference").B("ID")
                ?? (isCreditNote ? root.As("AdditionalDocumentReference").FirstOrDefault(d => d.B("DocumentTypeCode") == "50").B("ID") : null),
            TenderReference = root.A("OriginatorDocumentReference").B("ID"),
            BillingPeriodStart = period.D("StartDate"),
            BillingPeriodEnd = period.D("EndDate"),
            Seller = ReadParty(root.A("AccountingSupplierParty").A("Party"), isSeller: true),
            Buyer = ReadParty(root.A("AccountingCustomerParty").A("Party"), isSeller: false),
            DeliveryDate = delivery.D("ActualDeliveryDate"),
            DeliveryTerms = root.A("DeliveryTerms").B("ID"),
            PaymentReference = root.A("PaymentMeans").B("PaymentID"),
            AllowancesAndCharges = root.As("AllowanceCharge").Select(ReadAllowance).OrNull(),
            LineItems = root.As(isCreditNote ? "CreditNoteLine" : "InvoiceLine").Select((l, i) => ReadLine(l, lineQuantity, i + 1)).ToList(),
        };

        foreach (var note in root.Elements(Ns.Cbc + "Note")) ReadNote(invoice, note.Value.Trim());

        if (location is not null || delivery.A("DeliveryParty") is not null)
        {
            var id = location?.Element(Ns.Cbc + "ID");
            var isGln = (string?)id?.Attribute("schemeID") == "0088";
            invoice.DeliveryParty = new Party
            {
                Name = delivery.A("DeliveryParty").A("PartyName").B("Name"),
                Gln = isGln ? Text.Clean(id?.Value) : null,
                PartyId = isGln ? null : Text.Clean(id?.Value),
                PartyIdScheme = isGln ? null : (string?)id?.Attribute("schemeID"),
                Address = ReadAddress(location.A("Address")),
            };
        }

        if (root.A("DespatchDocumentReference").B("ID") is { } despatch)
            (invoice.References ??= []).Add(new InvoiceReference { DocumentType = InvoiceReference.DeliveryNote, DocumentId = despatch });
        foreach (var r in root.As("BillingReference").Select(b => b.A("InvoiceDocumentReference")).OfType<XElement>())
            (invoice.References ??= []).Add(new InvoiceReference { DocumentType = InvoiceReference.Invoice, DocumentId = r.B("ID"), IssueDate = r.D("IssueDate") });

        // A second TaxTotal without subtotals holds the VAT in the accounting currency of the seller.
        var taxTotals = root.As("TaxTotal").ToList();
        var taxTotal = taxTotals.FirstOrDefault(t => t.As("TaxSubtotal").Any())
            ?? taxTotals.FirstOrDefault(t => (string?)t.Element(Ns.Cbc + "TaxAmount")?.Attribute("currencyID") == invoice.CurrencyCode)
            ?? taxTotals.FirstOrDefault();
        invoice.TaxSummaries = taxTotal.As("TaxSubtotal").Select(t =>
        {
            var category = t.A("TaxCategory");
            return new TaxSummary
            {
                TaxableAmount = t.N("TaxableAmount") ?? 0,
                TaxAmount = t.N("TaxAmount") ?? 0,
                Category = category.B("ID") ?? "",
                Rate = category.N("Percent") ?? 0,
                ExemptionReason = category.B("TaxExemptionReason"),
                ExemptionReasonCode = category.B("TaxExemptionReasonCode"),
            };
        }).ToList();

        if (root.A("LegalMonetaryTotal") is { } total)
        {
            invoice.Totals = new InvoiceTotals
            {
                LineNetTotal = total.N("LineExtensionAmount"),
                TaxExclusiveAmount = total.N("TaxExclusiveAmount"),
                TaxInclusiveAmount = total.N("TaxInclusiveAmount"),
                AllowanceTotal = total.N("AllowanceTotalAmount"),
                ChargeTotal = total.N("ChargeTotalAmount"),
                PrepaidAmount = total.N("PrepaidAmount"),
                RoundingAmount = total.N("PayableRoundingAmount"),
                PayableAmount = total.N("PayableAmount"),
                TaxTotal = taxTotal.N("TaxAmount"),
            };
        }

        var means = root.A("PaymentMeans");
        var account = means.A("PayeeFinancialAccount");
        var terms = root.As("PaymentTerms").Select(t => t.B("Note")).OfType<string>().ToList();
        var due = root.D("DueDate") ?? means.D("PaymentDueDate");
        if (means is not null || terms.Count > 0 || due is not null)
        {
            invoice.Payment = new PaymentInformation
            {
                MeansCode = means.B("PaymentMeansCode"),
                MeansText = Text.Clean((string?)means?.Element(Ns.Cbc + "PaymentMeansCode")?.Attribute("name")),
                BankAccount = account is null ? null : new BankAccount
                {
                    Iban = account.B("ID"),
                    AccountName = account.B("Name"),
                    Bic = account.A("FinancialInstitutionBranch").B("ID"),
                },
                MandateReference = means.A("PaymentMandate").B("ID"),
                DebitedIban = means.A("PaymentMandate").A("PayerFinancialAccount").B("ID"),
                CreditorId = Text.Clean(new[] { root.A("AccountingSupplierParty").A("Party"), root.A("PayeeParty") }
                    .SelectMany(p => p.As("PartyIdentification")).Select(i => i.Element(Ns.Cbc + "ID"))
                    .FirstOrDefault(id => (string?)id?.Attribute("schemeID") == "SEPA")?.Value),
                CardNumber = means.A("CardAccount").B("PrimaryAccountNumberID"),
                CardHolder = means.A("CardAccount").B("HolderName"),
                Terms = terms.Count == 0 && due is null ? null : new PaymentTerms { Description = Text.Clean(string.Join("\n", terms)), DueDate = due },
            };
            if (invoice.Payment.Terms is { } found) Skonto.ExtractFromTerms(found);
        }
        return invoice;
    }

    /// <summary>UBL has no element for the subject code; the binding prefixes the text with "#AAI#".</summary>
    private static void ReadNote(Invoice invoice, string text)
    {
        if (text.Length > 5 && text[0] == '#' && text[4] == '#' && text[1..4].All(char.IsAsciiLetterUpper))
            invoice.AddNote(text[5..], text[1..4]);
        else invoice.AddNote(text);
    }

    private static Party? ReadParty(XElement? e, bool isSeller)
    {
        if (e is null) return null;
        var endpoint = e.Element(Ns.Cbc + "EndpointID");
        var legal = e.A("PartyLegalEntity");
        var company = legal?.Element(Ns.Cbc + "CompanyID");
        var contact = e.A("Contact");
        var tradingName = e.A("PartyName").B("Name");
        var party = new Party
        {
            Name = legal.B("RegistrationName") ?? tradingName,
            TradingName = legal.B("RegistrationName") is null || legal.B("RegistrationName") == tradingName ? null : tradingName,
            Description = legal.B("CompanyLegalForm"),
            RegistrationId = Text.Clean(company?.Value),
            RegistrationIdScheme = (string?)company?.Attribute("schemeID"),
            ElectronicAddress = Text.Clean(endpoint?.Value),
            ElectronicAddressScheme = (string?)endpoint?.Attribute("schemeID"),
            ContactName = contact.B("Name"),
            ContactPhone = contact.B("Telephone"),
            ContactEmail = contact.B("ElectronicMail"),
            Address = ReadAddress(e.A("PostalAddress")),
        };
        foreach (var id in e.As("PartyIdentification").Select(i => i.Element(Ns.Cbc + "ID")).OfType<XElement>())
        {
            var scheme = (string?)id.Attribute("schemeID");
            if (scheme == "0088") party.Gln ??= Text.Clean(id.Value);
            else if (scheme == "SEPA") { /* creditor identifier for direct debits, not a party id */ }
            else if (party.PartyId is null) (party.PartyId, party.PartyIdScheme) = (Text.Clean(id.Value), scheme);
        }
        foreach (var tax in e.As("PartyTaxScheme"))
        {
            var id = tax.B("CompanyID");
            if (tax.A("TaxScheme").B("ID") == "VAT" || !isSeller) party.AddTaxId(TaxRegistration.Vat, id?.Replace(" ", ""));
            else party.AddTaxId(TaxRegistration.TaxNumber, id);
        }
        return party;
    }

    private static Address? ReadAddress(XElement? e) => e is null ? null : new Address
    {
        Street = e.B("StreetName"),
        Additional = e.B("AdditionalStreetName"),
        City = e.B("CityName"),
        PostalCode = e.B("PostalZone"),
        State = e.B("CountrySubentity"),
        CountryCode = e.A("Country").B("IdentificationCode"),
    };

    private static AllowanceOrCharge ReadAllowance(XElement e) => new()
    {
        Type = e.B("ChargeIndicator") is "true" or "1" ? AllowanceOrCharge.Charge : AllowanceOrCharge.Allowance,
        Amount = e.N("Amount"),
        Percent = e.N("MultiplierFactorNumeric"),
        BaseAmount = e.N("BaseAmount"),
        Reason = e.B("AllowanceChargeReason"),
        Qualifier = e.B("AllowanceChargeReasonCode"),
        TaxCategory = e.A("TaxCategory").B("ID"),
        TaxRate = e.A("TaxCategory").N("Percent"),
    };

    private static LineItem ReadLine(XElement e, string quantityName, int number)
    {
        var item = e.A("Item");
        var price = e.A("Price");
        var quantity = e.Element(Ns.Cbc + quantityName);
        var period = e.A("InvoicePeriod");
        var category = item.A("ClassifiedTaxCategory");
        return new LineItem
        {
            Id = e.B("ID") ?? number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Note = e.B("Note"),
            Quantity = Text.Decimal(quantity?.Value),
            Unit = (string?)quantity?.Attribute("unitCode"),
            NetAmount = e.N("LineExtensionAmount"),
            AccountCode = e.B("AccountingCost"),
            BillingPeriodStart = period.D("StartDate"),
            BillingPeriodEnd = period.D("EndDate"),
            OrderLineReference = e.A("OrderLineReference").B("LineID"),
            ObjectId = e.A("DocumentReference").B("ID"),
            ObjectType = e.A("DocumentReference").B("DocumentTypeCode"),
            AllowancesAndCharges = e.As("AllowanceCharge").Select(ReadAllowance).OrNull(),
            Name = item.B("Name"),
            Description = item.B("Description"),
            BuyerReference = item.A("BuyersItemIdentification").B("ID"),
            ArticleNumber = item.A("SellersItemIdentification").B("ID"),
            Gtin = item.A("StandardItemIdentification")?.Element(Ns.Cbc + "ID") is { } gtin
                && (string?)gtin.Attribute("schemeID") is "0160" or null ? item.A("StandardItemIdentification").B("ID") : null,
            Tax = ModelAccess.LineTax(category.B("ID"), category.N("Percent")),
            UnitPrice = price.N("PriceAmount"),
            PriceBaseQuantity = price.N("BaseQuantity"),
        };
    }

    private static XElement? A(this XElement? e, string name) => e?.Element(Ns.Cac + name);
    private static IEnumerable<XElement> As(this XElement? e, string name) => e?.Elements(Ns.Cac + name) ?? [];
    private static string? B(this XElement? e, string name) => Text.Clean(e?.Element(Ns.Cbc + name)?.Value);
    private static decimal? N(this XElement? e, string name) => Text.Decimal(e?.Element(Ns.Cbc + name)?.Value);
    private static string? D(this XElement? e, string name) => Text.Iso(e?.Element(Ns.Cbc + name)?.Value);
}
