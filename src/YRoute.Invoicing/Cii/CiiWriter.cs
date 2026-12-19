using System.Globalization;
using System.Xml.Linq;
using YRoute.Invoicing.Internal;

namespace YRoute.Invoicing.Cii;

/// <summary>Writes CII in the element order of the schema. Mandatory data has been checked before.</summary>
internal static class CiiWriter
{
    public const string En16931 = "urn:cen.eu:en16931:2017";
    public const string XRechnung = "urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0";
    public const string PeppolBilling = "urn:fdc:peppol.eu:2017:poacc:billing:01:1.0";

    private static readonly XNamespace Ram = Ns.Ram;

    public static byte[] Write(Invoice invoice, bool xrechnung)
    {
        var root = new XElement(Ns.Rsm + "CrossIndustryInvoice",
            new XAttribute(XNamespace.Xmlns + "rsm", Ns.Rsm),
            new XAttribute(XNamespace.Xmlns + "ram", Ram),
            new XAttribute(XNamespace.Xmlns + "udt", Ns.Udt),
            new XAttribute(XNamespace.Xmlns + "qdt", Ns.Qdt));

        root.Group(Ns.Rsm + "ExchangedDocumentContext", c =>
        {
            c.Group(Ram + "BusinessProcessSpecifiedDocumentContextParameter",
                p => p.Put(Ram + "ID", invoice.BusinessProcessId ?? (xrechnung ? PeppolBilling : null)));
            c.Group(Ram + "GuidelineSpecifiedDocumentContextParameter", p => p.Put(Ram + "ID", xrechnung ? XRechnung : En16931));
        });

        root.Group(Ns.Rsm + "ExchangedDocument", d =>
        {
            d.Put(Ram + "ID", invoice.InvoiceNumber);
            d.Put(Ram + "TypeCode", invoice.InvoiceType);
            Date(d, "IssueDateTime", invoice.IssueDate);
            foreach (var note in invoice.AllNotes())
            {
                d.Group(Ram + "IncludedNote", n =>
                {
                    n.Put(Ram + "Content", note.Text);
                    n.Put(Ram + "SubjectCode", note.SubjectCode);
                });
            }
        });

        root.Group(Ns.Rsm + "SupplyChainTradeTransaction", t =>
        {
            for (var i = 0; i < invoice.Lines().Count; i++) WriteLine(t, invoice.Lines()[i], i + 1);
            WriteAgreement(t, invoice);
            WriteDelivery(t, invoice);
            WriteSettlement(t, invoice);
        });
        return XmlText.Write(root);
    }

    private static void WriteLine(XElement transaction, LineItem line, int number) =>
        transaction.Group(Ram + "IncludedSupplyChainTradeLineItem", l =>
        {
            l.Group(Ram + "AssociatedDocumentLineDocument", d =>
            {
                d.Put(Ram + "LineID", line.Id ?? number.ToString(CultureInfo.InvariantCulture));
                d.Group(Ram + "IncludedNote", n => n.Put(Ram + "Content", line.Note));
            });
            l.Group(Ram + "SpecifiedTradeProduct", p =>
            {
                p.Put(Ram + "GlobalID", line.Gtin, "schemeID", "0160");
                p.Put(Ram + "SellerAssignedID", line.ArticleNumber);
                p.Put(Ram + "BuyerAssignedID", line.BuyerReference);
                p.Put(Ram + "Name", line.Name ?? line.Description);
                p.Put(Ram + "Description", line.Name is null ? null : line.Description);
            });
            l.Group(Ram + "SpecifiedLineTradeAgreement", a =>
            {
                a.Group(Ram + "BuyerOrderReferencedDocument", o => o.Put(Ram + "LineID", line.OrderLineReference));
                a.Group(Ram + "NetPriceProductTradePrice", p =>
                {
                    p.Put(Ram + "ChargeAmount", Text.Number(line.UnitPrice));
                    p.Put(Ram + "BasisQuantity", Text.Number(line.PriceBaseQuantity), "unitCode", Units.ToCode(line.Unit));
                });
            });
            l.Group(Ram + "SpecifiedLineTradeDelivery",
                d => d.Put(Ram + "BilledQuantity", Text.Number(line.Quantity), "unitCode", Units.ToCode(line.Unit)));
            l.Group(Ram + "SpecifiedLineTradeSettlement", s =>
            {
                s.Group(Ram + "ApplicableTradeTax", x => Tax(x, line.TaxCategory(), line.TaxRate()));
                Period(s, line.BillingPeriodStart, line.BillingPeriodEnd);
                foreach (var ac in Allowances.ForEn16931(line.Allowances(), Allowances.StartOf(line))) Allowance(s, ac, withTax: false);
                s.Group(Ram + "SpecifiedTradeSettlementLineMonetarySummation",
                    m => m.Put(Ram + "LineTotalAmount", Text.Amount(line.NetAmount)));
                TypedReference(s, line.ObjectId, "130");
                s.Group(Ram + "ReceivableSpecifiedTradeAccountingAccount", r => r.Put(Ram + "ID", line.AccountCode));
            });
        });

    private static void WriteAgreement(XElement transaction, Invoice invoice) =>
        transaction.Group(Ram + "ApplicableHeaderTradeAgreement", a =>
        {
            a.Put(Ram + "BuyerReference", invoice.RoutingId);
            WriteParty(a, "SellerTradeParty", invoice.Seller, isSeller: true);
            WriteParty(a, "BuyerTradeParty", invoice.Buyer, isSeller: false);
            Reference(a, "SellerOrderReferencedDocument", invoice.SalesOrderReference);
            Reference(a, "BuyerOrderReferencedDocument", invoice.PurchaseOrderReference);
            Reference(a, "ContractReferencedDocument", invoice.ContractReference);
            TypedReference(a, invoice.TenderReference, "50");
            if (invoice.ProjectReference is not null)
            {
                a.Group(Ram + "SpecifiedProcuringProject", p =>
                {
                    p.Put(Ram + "ID", invoice.ProjectReference);
                    p.Put(Ram + "Name", "Project reference"); // fixed text of the CEN binding
                });
            }
        });

    private static void WriteDelivery(XElement transaction, Invoice invoice)
    {
        // Mandatory in the schema even when empty.
        var delivery = new XElement(Ram + "ApplicableHeaderTradeDelivery");
        transaction.Add(delivery);
        if (invoice.DeliveryParty is { } shipTo)
        {
            delivery.Group(Ram + "ShipToTradeParty", p =>
            {
                PartyIds(p, shipTo);
                p.Put(Ram + "Name", shipTo.Name);
                WriteAddress(p, shipTo.Address);
            });
        }
        delivery.Group(Ram + "ActualDeliverySupplyChainEvent", e => Date(e, "OccurrenceDateTime", invoice.DeliveryDate));
        Reference(delivery, "DespatchAdviceReferencedDocument",
            invoice.Documents().FirstOrDefault(r => r.DocumentType == InvoiceReference.DeliveryNote)?.DocumentId);
    }

    private static void WriteSettlement(XElement transaction, Invoice invoice) =>
        transaction.Group(Ram + "ApplicableHeaderTradeSettlement", s =>
        {
            var payment = invoice.Payment;
            var isDebit = PaymentMeans.IsDirectDebit(payment?.MeansCode);
            if (isDebit) s.Put(Ram + "CreditorReferenceID", payment!.CreditorId);
            s.Put(Ram + "PaymentReference", invoice.Remittance());
            s.Put(Ram + "InvoiceCurrencyCode", invoice.CurrencyCode);
            s.Group(Ram + "SpecifiedTradeSettlementPaymentMeans", m =>
            {
                if (PaymentMeans.CodeFor(payment) is not { } code) return;
                m.Put(Ram + "TypeCode", code);
                m.Put(Ram + "Information", payment!.MeansText);
                if (PaymentMeans.IsCard(code))
                {
                    m.Group(Ram + "ApplicableTradeSettlementFinancialCard", c =>
                    {
                        c.Put(Ram + "ID", payment.CardNumber);
                        c.Put(Ram + "CardholderName", payment.CardHolder);
                    });
                    return;
                }
                if (isDebit)
                {
                    m.Group(Ram + "PayerPartyDebtorFinancialAccount", a => a.Put(Ram + "IBANID", payment.DebitedIban?.Replace(" ", "")));
                    return;
                }
                if (payment.BankAccount is not { Iban: { } iban } account) return;
                m.Group(Ram + "PayeePartyCreditorFinancialAccount", a =>
                {
                    a.Put(Ram + "IBANID", iban.Replace(" ", ""));
                    a.Put(Ram + "AccountName", account.AccountName);
                });
                m.Group(Ram + "PayeeSpecifiedCreditorFinancialInstitution", b => b.Put(Ram + "BICID", account.Bic));
            });
            foreach (var tax in invoice.Taxes())
            {
                s.Group(Ram + "ApplicableTradeTax", x =>
                {
                    x.Put(Ram + "CalculatedAmount", Text.Amount(tax.TaxAmount));
                    x.Put(Ram + "TypeCode", "VAT");
                    x.Put(Ram + "ExemptionReason", tax.ExemptionReason);
                    x.Put(Ram + "BasisAmount", Text.Amount(tax.TaxableAmount));
                    x.Put(Ram + "CategoryCode", TaxCategories.ToEn16931(tax.Category));
                    x.Put(Ram + "ExemptionReasonCode", tax.ExemptionReasonCode);
                    // XRechnung wants the rate even where there is none (BR-DE-14).
                    x.Put(Ram + "RateApplicablePercent", Text.Number(tax.KnownRate()));
                });
            }
            Period(s, invoice.BillingPeriodStart, invoice.BillingPeriodEnd);
            foreach (var ac in Allowances.ForEn16931(invoice.Allowances(), invoice.Totals?.LineNetTotal)) Allowance(s, ac, withTax: true);
            s.Group(Ram + "SpecifiedTradePaymentTerms", t =>
            {
                t.Put(Ram + "Description", Skonto.TermsText(invoice));
                Date(t, "DueDateDateTime", payment?.Terms?.DueDate);
                if (isDebit) t.Put(Ram + "DirectDebitMandateID", payment!.MandateReference);
            });
            if (invoice.Totals is { } totals)
            {
                s.Group(Ram + "SpecifiedTradeSettlementHeaderMonetarySummation", m =>
                {
                    m.Put(Ram + "LineTotalAmount", Text.Amount(totals.LineNetTotal));
                    m.Put(Ram + "ChargeTotalAmount", Text.Amount(totals.ChargeTotal));
                    m.Put(Ram + "AllowanceTotalAmount", Text.Amount(totals.AllowanceTotal));
                    m.Put(Ram + "TaxBasisTotalAmount", Text.Amount(totals.TaxExclusiveAmount));
                    m.Put(Ram + "TaxTotalAmount", Text.Amount(totals.TaxTotal), "currencyID", invoice.CurrencyCode);
                    m.Put(Ram + "RoundingAmount", Text.Amount(totals.RoundingAmount));
                    m.Put(Ram + "GrandTotalAmount", Text.Amount(totals.TaxInclusiveAmount));
                    m.Put(Ram + "TotalPrepaidAmount", Text.Amount(totals.PrepaidAmount));
                    m.Put(Ram + "DuePayableAmount", Text.Amount(totals.PayableAmount));
                });
            }
            foreach (var r in invoice.Documents().Where(r => r.IsInvoice && r.DocumentId is not null))
            {
                s.Group(Ram + "InvoiceReferencedDocument", d =>
                {
                    d.Put(Ram + "IssuerAssignedID", r.DocumentId);
                    if (Text.Compact(r.IssueDate) is { } date)
                        d.Add(new XElement(Ram + "FormattedIssueDateTime",
                            new XElement(Ns.Qdt + "DateTimeString", new XAttribute("format", "102"), date)));
                });
            }
        });

    private static void WriteParty(XElement parent, string name, Party? party, bool isSeller)
    {
        if (party is null) return;
        parent.Group(Ram + name, p =>
        {
            PartyIds(p, party);
            p.Put(Ram + "Name", party.Name);
            if (isSeller) p.Put(Ram + "Description", party.Description);
            p.Group(Ram + "SpecifiedLegalOrganization", l =>
            {
                l.Put(Ram + "ID", party.RegistrationId, "schemeID", party.RegistrationIdScheme);
                l.Put(Ram + "TradingBusinessName", party.TradingName);
            });
            p.Group(Ram + "DefinedTradeContact", c =>
            {
                c.Put(Ram + "PersonName", party.ContactName);
                c.Group(Ram + "TelephoneUniversalCommunication", x => x.Put(Ram + "CompleteNumber", party.ContactPhone));
                c.Group(Ram + "EmailURIUniversalCommunication", x => x.Put(Ram + "URIID", party.ContactEmail));
            });
            WriteAddress(p, party.Address);
            var (address, scheme) = Endpoint.For(party);
            p.Group(Ram + "URIUniversalCommunication", u => u.Put(Ram + "URIID", address, "schemeID", scheme));
            p.Group(Ram + "SpecifiedTaxRegistration", t => t.Put(Ram + "ID", party.VatId?.Replace(" ", ""), "schemeID", "VA"));
            if (isSeller) p.Group(Ram + "SpecifiedTaxRegistration", t => t.Put(Ram + "ID", party.TaxNumber, "schemeID", "FC"));
        });
    }

    private static void PartyIds(XElement parent, Party party)
    {
        // Only four digit ISO 6523 schemes are allowed here; EDIFACT agencies such as "92" are not.
        var global = party.PartyIdScheme is { Length: 4 };
        if (!global) parent.Put(Ram + "ID", party.PartyId);
        if (party.Gln is not null) parent.Put(Ram + "GlobalID", party.Gln, "schemeID", "0088");
        else if (global) parent.Put(Ram + "GlobalID", party.PartyId, "schemeID", party.PartyIdScheme);
    }

    private static void WriteAddress(XElement parent, Address? address)
    {
        if (address is null) return;
        parent.Group(Ram + "PostalTradeAddress", a =>
        {
            a.Put(Ram + "PostcodeCode", address.PostalCode);
            a.Put(Ram + "LineOne", address.Street);
            a.Put(Ram + "LineTwo", address.Additional);
            a.Put(Ram + "CityName", address.City);
            a.Put(Ram + "CountryID", address.CountryCode);
            a.Put(Ram + "CountrySubDivisionName", address.State);
        });
    }

    private static void Allowance(XElement parent, AllowanceOrCharge ac, bool withTax) =>
        parent.Group(Ram + "SpecifiedTradeAllowanceCharge", a =>
        {
            a.Add(new XElement(Ram + "ChargeIndicator", new XElement(Ns.Udt + "Indicator", ac.IsCharge ? "true" : "false")));
            a.Put(Ram + "CalculationPercent", Text.Number(ac.Percent));
            a.Put(Ram + "BasisAmount", Text.Amount(ac.BaseAmount));
            a.Put(Ram + "ActualAmount", Text.Amount(ac.Amount));
            a.Put(Ram + "ReasonCode", ac.Qualifier);
            a.Put(Ram + "Reason", ac.Reason);
            if (withTax) a.Group(Ram + "CategoryTradeTax", t => Tax(t, ac.TaxCategory, ac.TaxRate));
        });

    private static void Tax(XElement e, string? category, decimal? rate)
    {
        e.Put(Ram + "TypeCode", "VAT");
        e.Put(Ram + "CategoryCode", TaxCategories.ToEn16931(category));
        if (category != TaxCategories.NotSubject) e.Put(Ram + "RateApplicablePercent", Text.Number(rate));
    }

    private static void Period(XElement parent, string? start, string? end) =>
        parent.Group(Ram + "BillingSpecifiedPeriod", p =>
        {
            Date(p, "StartDateTime", start);
            Date(p, "EndDateTime", end);
        });

    private static void Reference(XElement parent, string name, string? id) =>
        parent.Group(Ram + name, r => r.Put(Ram + "IssuerAssignedID", id));

    private static void TypedReference(XElement parent, string? id, string typeCode)
    {
        if (id is null) return;
        parent.Group(Ram + "AdditionalReferencedDocument", r =>
        {
            r.Put(Ram + "IssuerAssignedID", id);
            r.Put(Ram + "TypeCode", typeCode);
        });
    }

    private static void Date(XElement parent, string name, string? date)
    {
        if (Text.Compact(date) is { } d)
            parent.Add(new XElement(Ram + name, new XElement(Ns.Udt + "DateTimeString", new XAttribute("format", "102"), d)));
    }
}
