using System.Globalization;
using System.Xml.Linq;
using YRoute.Invoicing.Cii;
using YRoute.Invoicing.Internal;

namespace YRoute.Invoicing.Ubl;

/// <summary>Writes XRechnung in UBL syntax, in the element order of the schema. Mandatory data has been checked before.</summary>
internal static class UblWriter
{
    private static readonly XNamespace Cac = Ns.Cac;
    private static readonly XNamespace Cbc = Ns.Cbc;

    public static byte[] Write(Invoice invoice)
    {
        // UBL has two document types. The schematron refuses credit note codes in an Invoice and the other way round.
        var isCreditNote = DocumentTypeCodes.IsCreditNote(invoice.InvoiceType);
        var root = new XElement((isCreditNote ? Ns.CreditNote : Ns.Invoice) + (isCreditNote ? "CreditNote" : "Invoice"),
            new XAttribute(XNamespace.Xmlns + "cac", Cac),
            new XAttribute(XNamespace.Xmlns + "cbc", Cbc));
        var currency = invoice.CurrencyCode!;
        var payment = invoice.Payment;

        root.Put(Cbc + "CustomizationID", CiiWriter.XRechnung);
        root.Put(Cbc + "ProfileID", invoice.BusinessProcessId ?? CiiWriter.PeppolBilling);
        root.Put(Cbc + "ID", invoice.InvoiceNumber);
        root.Put(Cbc + "IssueDate", Text.Iso(invoice.IssueDate));
        if (!isCreditNote) root.Put(Cbc + "DueDate", Text.Iso(payment?.Terms?.DueDate));
        root.Put(Cbc + (isCreditNote ? "CreditNoteTypeCode" : "InvoiceTypeCode"), invoice.InvoiceType);
        foreach (var note in invoice.AllNotes())
            root.Put(Cbc + "Note", note.SubjectCode is null ? note.Text : $"#{note.SubjectCode}#{note.Text}");
        root.Put(Cbc + "DocumentCurrencyCode", currency);
        root.Put(Cbc + "BuyerReference", invoice.RoutingId);
        Period(root, invoice.BillingPeriodStart, invoice.BillingPeriodEnd);
        root.Group(Cac + "OrderReference", o =>
        {
            // ID is mandatory in the schema; "NA" is what the Peppol rules prescribe if only the seller's number is known.
            o.Put(Cbc + "ID", invoice.PurchaseOrderReference ?? (invoice.SalesOrderReference is null ? null : "NA"));
            o.Put(Cbc + "SalesOrderID", invoice.SalesOrderReference);
        });
        foreach (var r in invoice.Documents().Where(r => r.IsInvoice && r.DocumentId is not null))
        {
            root.Group(Cac + "BillingReference", b => b.Group(Cac + "InvoiceDocumentReference", d =>
            {
                d.Put(Cbc + "ID", r.DocumentId);
                d.Put(Cbc + "IssueDate", Text.Iso(r.IssueDate));
            }));
        }
        Reference(root, "DespatchDocumentReference", invoice.Documents().FirstOrDefault(r => r.DocumentType == InvoiceReference.DeliveryNote)?.DocumentId);
        // The two schemas order the next elements differently.
        if (!isCreditNote) Reference(root, "OriginatorDocumentReference", invoice.TenderReference);
        Reference(root, "ContractDocumentReference", invoice.ContractReference);
        if (isCreditNote)
        {
            if (invoice.ProjectReference is not null)
            {
                root.Group(Cac + "AdditionalDocumentReference", d =>
                {
                    d.Put(Cbc + "ID", invoice.ProjectReference);
                    d.Put(Cbc + "DocumentTypeCode", "50");
                });
            }
            Reference(root, "OriginatorDocumentReference", invoice.TenderReference);
        }
        else
        {
            Reference(root, "ProjectReference", invoice.ProjectReference);
        }

        WriteParty(root, "AccountingSupplierParty", invoice.Seller, isSeller: true,
            PaymentMeans.IsDirectDebit(invoice.Payment?.MeansCode) ? invoice.Payment!.CreditorId : null);
        WriteParty(root, "AccountingCustomerParty", invoice.Buyer, isSeller: false);
        WriteDelivery(root, invoice);
        WritePayment(root, invoice, isCreditNote);
        foreach (var ac in Allowances.ForEn16931(invoice.Allowances(), invoice.Totals?.LineNetTotal)) Allowance(root, ac, currency, withTax: true);

        root.Group(Cac + "TaxTotal", t =>
        {
            Amount(t, "TaxAmount", invoice.Totals?.TaxTotal, currency);
            foreach (var tax in invoice.Taxes())
            {
                t.Group(Cac + "TaxSubtotal", s =>
                {
                    Amount(s, "TaxableAmount", tax.TaxableAmount, currency);
                    Amount(s, "TaxAmount", tax.TaxAmount, currency);
                    s.Group(Cac + "TaxCategory", c => Tax(c, tax.Category, tax.KnownRate(), tax.ExemptionReasonCode, tax.ExemptionReason, isBreakdown: true));
                });
            }
        });

        if (invoice.Totals is { } totals)
        {
            root.Group(Cac + "LegalMonetaryTotal", m =>
            {
                Amount(m, "LineExtensionAmount", totals.LineNetTotal, currency);
                Amount(m, "TaxExclusiveAmount", totals.TaxExclusiveAmount, currency);
                Amount(m, "TaxInclusiveAmount", totals.TaxInclusiveAmount, currency);
                Amount(m, "AllowanceTotalAmount", totals.AllowanceTotal, currency);
                Amount(m, "ChargeTotalAmount", totals.ChargeTotal, currency);
                Amount(m, "PrepaidAmount", totals.PrepaidAmount, currency);
                Amount(m, "PayableRoundingAmount", totals.RoundingAmount, currency);
                Amount(m, "PayableAmount", totals.PayableAmount, currency);
            });
        }

        for (var i = 0; i < invoice.Lines().Count; i++) WriteLine(root, invoice.Lines()[i], i + 1, currency, isCreditNote);
        return XmlText.Write(root);
    }

    private static void WriteDelivery(XElement root, Invoice invoice) =>
        root.Group(Cac + "Delivery", d =>
        {
            d.Put(Cbc + "ActualDeliveryDate", Text.Iso(invoice.DeliveryDate));
            if (invoice.DeliveryParty is not { } party) return;
            d.Group(Cac + "DeliveryLocation", l =>
            {
                if (party.Gln is not null) l.Put(Cbc + "ID", party.Gln, "schemeID", "0088");
                else l.Put(Cbc + "ID", party.PartyId, "schemeID", party.PartyIdScheme is { Length: 4 } ? party.PartyIdScheme : null);
                WriteAddress(l, "Address", party.Address);
            });
            d.Group(Cac + "DeliveryParty", p => p.Group(Cac + "PartyName", n => n.Put(Cbc + "Name", party.Name)));
        });

    private static void WritePayment(XElement root, Invoice invoice, bool isCreditNote)
    {
        if (invoice.Payment is not { } payment) return;
        root.Group(Cac + "PaymentMeans", m =>
        {
            if (PaymentMeans.CodeFor(payment) is not { } code) return;
            m.Put(Cbc + "PaymentMeansCode", code, "name", payment.MeansText);
            // A credit note has no DueDate of its own.
            if (isCreditNote) m.Put(Cbc + "PaymentDueDate", Text.Iso(payment.Terms?.DueDate));
            m.Put(Cbc + "PaymentID", invoice.Remittance());
            if (PaymentMeans.IsCard(code))
            {
                if (payment.CardNumber is null) return;
                m.Group(Cac + "CardAccount", c =>
                {
                    c.Put(Cbc + "PrimaryAccountNumberID", payment.CardNumber);
                    // Mandatory in UBL, but unknown in EN 16931; the official CII to UBL mapping has the same gap.
                    c.Put(Cbc + "NetworkID", "NA");
                    c.Put(Cbc + "HolderName", payment.CardHolder);
                });
                return;
            }
            if (PaymentMeans.IsDirectDebit(code))
            {
                m.Group(Cac + "PaymentMandate", d =>
                {
                    d.Put(Cbc + "ID", payment.MandateReference);
                    d.Group(Cac + "PayerFinancialAccount", a => a.Put(Cbc + "ID", payment.DebitedIban?.Replace(" ", "")));
                });
                return;
            }
            if (payment.BankAccount is not { Iban: { } iban } account) return;
            m.Group(Cac + "PayeeFinancialAccount", a =>
            {
                a.Put(Cbc + "ID", iban.Replace(" ", ""));
                a.Put(Cbc + "Name", account.AccountName);
                a.Group(Cac + "FinancialInstitutionBranch", b => b.Put(Cbc + "ID", account.Bic));
            });
        });
        root.Group(Cac + "PaymentTerms", t => t.Put(Cbc + "Note", Skonto.TermsText(invoice)));
    }

    private static void WriteParty(XElement root, string name, Party? party, bool isSeller, string? creditorId = null)
    {
        if (party is null) return;
        root.Group(Cac + name, outer => outer.Group(Cac + "Party", p =>
        {
            var (address, scheme) = Endpoint.For(party);
            p.Put(Cbc + "EndpointID", address, "schemeID", scheme);
            p.Group(Cac + "PartyIdentification", i => i.Put(Cbc + "ID", party.Gln, "schemeID", "0088"));
            // The buyer may only have one identifier (UBL-SR-16).
            if (party.Gln is null || isSeller)
            {
                p.Group(Cac + "PartyIdentification",
                    i => i.Put(Cbc + "ID", party.PartyId, "schemeID", party.PartyIdScheme is { Length: 4 } ? party.PartyIdScheme : null));
            }
            p.Group(Cac + "PartyIdentification", i => i.Put(Cbc + "ID", creditorId, "schemeID", "SEPA"));
            p.Group(Cac + "PartyName", n => n.Put(Cbc + "Name", party.TradingName));
            WriteAddress(p, "PostalAddress", party.Address);
            TaxScheme(p, party.VatId?.Replace(" ", ""), "VAT");
            if (isSeller) TaxScheme(p, party.TaxNumber, "FC");
            p.Group(Cac + "PartyLegalEntity", l =>
            {
                l.Put(Cbc + "RegistrationName", party.Name);
                l.Put(Cbc + "CompanyID", party.RegistrationId, "schemeID", party.RegistrationIdScheme);
                if (isSeller) l.Put(Cbc + "CompanyLegalForm", party.Description);
            });
            p.Group(Cac + "Contact", c =>
            {
                c.Put(Cbc + "Name", party.ContactName);
                c.Put(Cbc + "Telephone", party.ContactPhone);
                c.Put(Cbc + "ElectronicMail", party.ContactEmail);
            });
        }));
    }

    private static void TaxScheme(XElement party, string? id, string scheme)
    {
        if (id is null) return;
        party.Group(Cac + "PartyTaxScheme", t =>
        {
            t.Put(Cbc + "CompanyID", id);
            t.Group(Cac + "TaxScheme", s => s.Put(Cbc + "ID", scheme));
        });
    }

    private static void WriteAddress(XElement parent, string name, Address? address)
    {
        if (address is null) return;
        parent.Group(Cac + name, a =>
        {
            a.Put(Cbc + "StreetName", address.Street);
            a.Put(Cbc + "AdditionalStreetName", address.Additional);
            a.Put(Cbc + "CityName", address.City);
            a.Put(Cbc + "PostalZone", address.PostalCode);
            a.Put(Cbc + "CountrySubentity", address.State);
            a.Group(Cac + "Country", c => c.Put(Cbc + "IdentificationCode", address.CountryCode));
        });
    }

    private static void WriteLine(XElement root, LineItem line, int number, string currency, bool isCreditNote) =>
        root.Group(Cac + (isCreditNote ? "CreditNoteLine" : "InvoiceLine"), l =>
        {
            l.Put(Cbc + "ID", line.Id ?? number.ToString(CultureInfo.InvariantCulture));
            l.Put(Cbc + "Note", line.Note);
            l.Put(Cbc + (isCreditNote ? "CreditedQuantity" : "InvoicedQuantity"), Text.Number(line.Quantity), "unitCode", Units.ToCode(line.Unit));
            Amount(l, "LineExtensionAmount", line.NetAmount, currency);
            l.Put(Cbc + "AccountingCost", line.AccountCode);
            Period(l, line.BillingPeriodStart, line.BillingPeriodEnd);
            l.Group(Cac + "OrderLineReference", o => o.Put(Cbc + "LineID", line.OrderLineReference));
            if (line.ObjectId is not null)
            {
                l.Group(Cac + "DocumentReference", d =>
                {
                    d.Put(Cbc + "ID", line.ObjectId);
                    d.Put(Cbc + "DocumentTypeCode", "130");
                });
            }
            foreach (var ac in Allowances.ForEn16931(line.Allowances(), Allowances.StartOf(line))) Allowance(l, ac, currency, withTax: false);
            l.Group(Cac + "Item", i =>
            {
                i.Put(Cbc + "Description", line.Name is null ? null : line.Description);
                i.Put(Cbc + "Name", line.Name ?? line.Description);
                i.Group(Cac + "BuyersItemIdentification", x => x.Put(Cbc + "ID", line.BuyerReference));
                i.Group(Cac + "SellersItemIdentification", x => x.Put(Cbc + "ID", line.ArticleNumber));
                i.Group(Cac + "StandardItemIdentification", x => x.Put(Cbc + "ID", line.Gtin, "schemeID", "0160"));
                i.Group(Cac + "ClassifiedTaxCategory", c => Tax(c, line.TaxCategory(), line.TaxRate()));
            });
            l.Group(Cac + "Price", p =>
            {
                p.Put(Cbc + "PriceAmount", Text.Number(line.UnitPrice), "currencyID", currency);
                p.Put(Cbc + "BaseQuantity", Text.Number(line.PriceBaseQuantity), "unitCode", Units.ToCode(line.Unit));
            });
        });

    private static void Allowance(XElement parent, AllowanceOrCharge ac, string currency, bool withTax) =>
        parent.Group(Cac + "AllowanceCharge", a =>
        {
            a.Put(Cbc + "ChargeIndicator", ac.IsCharge ? "true" : "false");
            a.Put(Cbc + "AllowanceChargeReasonCode", ac.Qualifier);
            a.Put(Cbc + "AllowanceChargeReason", ac.Reason);
            a.Put(Cbc + "MultiplierFactorNumeric", Text.Number(ac.Percent));
            Amount(a, "Amount", ac.Amount, currency);
            Amount(a, "BaseAmount", ac.BaseAmount, currency);
            if (withTax) a.Group(Cac + "TaxCategory", c => Tax(c, ac.TaxCategory, ac.TaxRate));
        });

    private static void Tax(XElement e, string? category, decimal? rate, string? reasonCode = null, string? reason = null, bool isBreakdown = false)
    {
        e.Put(Cbc + "ID", TaxCategories.ToEn16931(category));
        // "Not subject to VAT" has no rate, but XRechnung wants one in the breakdown (BR-DE-14).
        if (category != TaxCategories.NotSubject) e.Put(Cbc + "Percent", Text.Number(rate));
        else if (isBreakdown) e.Put(Cbc + "Percent", "0");
        e.Put(Cbc + "TaxExemptionReasonCode", reasonCode);
        e.Put(Cbc + "TaxExemptionReason", reason);
        e.Group(Cac + "TaxScheme", s => s.Put(Cbc + "ID", "VAT"));
    }

    private static void Period(XElement parent, string? start, string? end) =>
        parent.Group(Cac + "InvoicePeriod", p =>
        {
            p.Put(Cbc + "StartDate", Text.Iso(start));
            p.Put(Cbc + "EndDate", Text.Iso(end));
        });

    private static void Reference(XElement parent, string name, string? id) => parent.Group(Cac + name, r => r.Put(Cbc + "ID", id));

    private static void Amount(XElement parent, string name, decimal? value, string currency) =>
        parent.Put(Cbc + name, Text.Amount(value), "currencyID", currency);
}
