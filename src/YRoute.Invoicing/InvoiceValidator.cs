using System.Globalization;
using YRoute.Invoicing.Edifact;
using YRoute.Invoicing.Internal;

namespace YRoute.Invoicing;

/// <summary>How serious an issue is.</summary>
public enum IssueSeverity
{
    /// <summary>Worth a look.</summary>
    Warning,
    /// <summary>Has to be fixed.</summary>
    Error,
}

/// <summary>Something wrong with an invoice.</summary>
/// <param name="Severity">How serious it is.</param>
/// <param name="Code">Stable code, e.g. to translate the message.</param>
/// <param name="Message">Explanation in English.</param>
/// <param name="Field">Path in <see cref="Invoice"/>, e.g. "Lines[2].NetAmount".</param>
public sealed record InvoiceIssue(IssueSeverity Severity, string Code, string Message, string Field);

/// <summary>Checks invoices.</summary>
public static class InvoiceValidator
{
    private const decimal Tolerance = 0.05m;

    // The official rules want totals to match to the cent (BR-CO-10 to BR-CO-16). Half a cent, because amounts are written with two decimals.
    private const decimal Exact = 0.005m;

    // From here on the official rules refuse the VAT breakdown (BR-CO-17, BR-S-08, BR-S-09).
    private const decimal TaxLimit = 1m;

    private static readonly HashSet<string> Currencies =
    [
        .. ("AED AFN ALL AMD ANG AOA ARS AUD AWG AZN BAM BBD BDT BGN BHD BIF BMD BND BOB BRL BSD BTN BWP BYN BZD CAD CDF CHF CLP CNY COP " +
            "CRC CUP CVE CZK DJF DKK DOP DZD EGP ERN ETB EUR FJD FKP GBP GEL GHS GIP GMD GNF GTQ GYD HKD HNL HTG HUF IDR ILS INR IQD IRR " +
            "ISK JMD JOD JPY KES KGS KHR KMF KPW KRW KWD KYD KZT LAK LBP LKR LRD LSL LYD MAD MDL MGA MKD MMK MNT MOP MRU MUR MVR MWK MXN " +
            "MYR MZN NAD NGN NIO NOK NPR NZD OMR PAB PEN PGK PHP PKR PLN PYG QAR RON RSD RUB RWF SAR SBD SCR SDG SEK SGD SHP SLE SOS SRD " +
            "SSP STN SVC SYP SZL THB TJS TMT TND TOP TRY TTD TWD TZS UAH UGX USD UYU UZS VES VND VUV WST XAF XCD XOF XPF YER ZAR ZMW").Split(' '),
    ];

    /// <summary>
    /// Checks whether the invoice is complete and adds up, independent of any format. Use it after reading, above all
    /// after reading scans. Differences of up to 0.05 count as rounding. In the VAT breakdown, differences below 1.00 are
    /// a warning, as the official rules accept them.
    /// </summary>
    public static IReadOnlyList<InvoiceIssue> Validate(Invoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var issues = new Issues();
        CheckHeader(invoice, issues);
        issues.Require(invoice.Totals?.Payable, "MISSING_PAYABLE_AMOUNT", "The amount due is missing.", "Totals.Payable");

        if (invoice.IssueDate > DateOnly.FromDateTime(DateTime.Today))
            issues.Warn("FUTURE_ISSUE_DATE", "The issue date is in the future.", "IssueDate");
        if (invoice.Payment?.DueDate < invoice.IssueDate)
            issues.Error("DUE_DATE_BEFORE_ISSUE_DATE", "The due date is before the issue date.", "Payment.DueDate");
        if (invoice.PeriodEnd < invoice.PeriodStart)
            issues.Error("PERIOD_INVALID", "The invoicing period ends before it starts.", "PeriodEnd");
        if (invoice.Currency is { } currency && !Currencies.Contains(currency))
            issues.Warn("UNKNOWN_CURRENCY_CODE", $"\"{currency}\" is no ISO 4217 currency code.", "Currency");
        if (invoice.Seller?.VatId is { } vat && (vat.Replace(" ", "").Length < 8 || !vat.Trim()[..2].All(char.IsAsciiLetter)))
            issues.Warn("INVALID_VAT_ID_FORMAT", $"The VAT id \"{vat}\" has an unexpected format.", "Seller.VatId");

        CheckIbans(invoice, issues);
        CheckLines(invoice, issues, Tolerance);
        CheckTaxes(invoice, issues);
        CheckTotals(invoice, issues, Tolerance);
        return issues.List;
    }

    /// <summary>
    /// Checks what a format needs: for ZUGFeRD and XRechnung the mandatory data of EN 16931 and of the German rules.
    /// <see cref="InvoiceConverter.Write"/> refuses to write if there is an error. Wrong amounts and IBANs are warnings
    /// here, so that a faulty invoice can still be converted. It is not a replacement for the official validator.
    /// </summary>
    public static IReadOnlyList<InvoiceIssue> CheckTarget(Invoice invoice, InvoiceFormat format)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var issues = new Issues();
        switch (format)
        {
            case InvoiceFormat.Zugferd or InvoiceFormat.ZugferdXml:
                CheckHeader(invoice, issues);
                CheckEn16931(invoice, issues);
                CheckAmounts(invoice, issues);
                break;
            case InvoiceFormat.XRechnungUbl or InvoiceFormat.XRechnungCii:
                CheckHeader(invoice, issues);
                CheckEn16931(invoice, issues);
                CheckXRechnung(invoice, issues);
                CheckAmounts(invoice, issues);
                break;
            case InvoiceFormat.Edifact or InvoiceFormat.EdifactXml:
                CheckHeader(invoice, issues);
                CheckEdifact(invoice, issues);
                break;
        }
        return issues.List;
    }

    private static void CheckHeader(Invoice invoice, Issues issues)
    {
        issues.Require(invoice.Number, "MISSING_INVOICE_NUMBER", "The invoice number is missing.", "Number");
        issues.Require(invoice.IssueDate, "MISSING_ISSUE_DATE", "The issue date is missing.", "IssueDate");
        issues.Require(invoice.Currency, "MISSING_CURRENCY", "The currency is missing.", "Currency");
        if (invoice.TypeCode is null)
            issues.Error("MISSING_INVOICE_TYPE", "The document type is missing. It has no default, because \"380\" would turn every credit note into an invoice.", "TypeCode");
        else if (!InvoiceTypeCodes.IsValid(invoice.TypeCode))
            issues.Error("UNKNOWN_INVOICE_TYPE", $"The document type \"{invoice.TypeCode}\" is not allowed by EN 16931 (BR-CL-01).", "TypeCode");
        if (invoice.Seller is null) issues.Error("MISSING_SELLER", "The seller is missing.", "Seller");
        else issues.Require(invoice.Seller.Name, "MISSING_SELLER_NAME", "The name of the seller is missing.", "Seller.Name");
        if (invoice.Buyer is null) issues.Error("MISSING_BUYER", "The buyer is missing.", "Buyer");
        else issues.Require(invoice.Buyer.Name, "MISSING_BUYER_NAME", "The name of the buyer is missing.", "Buyer.Name");

        // Only a warning: a bonus, for example, is credited without a single invoice behind it.
        if ((invoice.TypeCode == InvoiceTypeCodes.Corrected || InvoiceTypeCodes.IsCreditNote(invoice.TypeCode)) &&
            !invoice.References.Any(r => r.Kind == ReferenceKind.Invoice && !string.IsNullOrWhiteSpace(r.Id)))
            issues.Warn("MISSING_PRECEDING_INVOICE", "A credit note or corrected invoice should name the invoice it refers to (BG-3, BR-DE-26).", "References");
    }

    /// <summary>What <see cref="Validate"/> finds in the amounts, as warnings and as strict as the official rules.</summary>
    private static void CheckAmounts(Invoice invoice, Issues issues)
    {
        var found = new Issues();
        CheckIbans(invoice, found);
        if (invoice.Lines.Count > 0) CheckLines(invoice, found, Exact);
        CheckTaxes(invoice, found);
        CheckTotals(invoice, found, Exact);
        issues.List.AddRange(found.List.Select(i => i with { Severity = IssueSeverity.Warning }));
    }

    private static void CheckIbans(Invoice invoice, Issues issues)
    {
        if (Iban.Problem(invoice.Payment?.Iban) is { } problem) issues.Error("INVALID_IBAN", problem, "Payment.Iban");
        if (Iban.Problem(invoice.Payment?.DebitedIban) is { } debited) issues.Error("INVALID_IBAN", debited, "Payment.DebitedIban");
    }

    private static void CheckEn16931(Invoice invoice, Issues issues)
    {
        issues.Require(invoice.Seller?.Address?.CountryCode, "MISSING_SELLER_COUNTRY", "The country of the seller is missing (BR-9).", "Seller.Address.CountryCode");
        issues.Require(invoice.Buyer?.Address?.CountryCode, "MISSING_BUYER_COUNTRY", "The country of the buyer is missing (BR-11).", "Buyer.Address.CountryCode");
        if (invoice.Seller is { VatId: null, TaxNumber: null } && invoice.Taxes.Any(t => t.Category != TaxCategories.NotSubject))
            issues.Error("MISSING_SELLER_TAX_ID", "The seller needs a VAT id or a tax number (BR-S-02).", "Seller.VatId");
        if (invoice.Seller is { VatId: null, RegistrationId: null, Id: null, Gln: null })
            issues.Error("MISSING_SELLER_ID", "The seller needs a VAT id, a register number or another identifier (BR-CO-26).", "Seller.VatId");

        var totals = invoice.Totals;
        issues.Require(totals?.LineTotal, "MISSING_LINE_TOTAL", "The sum of the lines is missing (BR-12).", "Totals.LineTotal");
        issues.Require(totals?.NetTotal, "MISSING_NET_TOTAL", "The total without VAT is missing (BR-13).", "Totals.NetTotal");
        issues.Require(totals?.TaxTotal, "MISSING_TAX_TOTAL", "The total VAT is missing (BR-CO-14).", "Totals.TaxTotal");
        issues.Require(totals?.GrossTotal, "MISSING_GROSS_TOTAL", "The total with VAT is missing (BR-14).", "Totals.GrossTotal");
        issues.Require(totals?.Payable, "MISSING_PAYABLE_AMOUNT", "The amount due is missing (BR-15).", "Totals.Payable");
        if (totals?.Payable > 0 && invoice.Payment is null or { DueDate: null, Terms: null })
            issues.Error("MISSING_PAYMENT_TERMS", "A due date or payment terms are needed if there is an amount due (BR-CO-25).", "Payment.DueDate");

        if (PaymentMeans.IsTransfer(invoice.Payment?.MeansCode))
            issues.Require(invoice.Payment!.Iban, "MISSING_IBAN", "A credit transfer needs the account to pay to (BR-61).", "Payment.Iban");

        if (invoice.Taxes.Count == 0) issues.Error("MISSING_TAXES", "The VAT breakdown is missing (BR-CO-18).", "Taxes");
        for (var i = 0; i < invoice.Taxes.Count; i++)
        {
            var (tax, field) = (invoice.Taxes[i], $"Taxes[{i}]");
            CheckTax(tax.Category, tax.Rate, field, issues);
            issues.Require(tax.TaxableAmount, "MISSING_TAXABLE_AMOUNT", "The taxable amount is missing (BR-45).", field + ".TaxableAmount");
            issues.Require(tax.TaxAmount, "MISSING_TAX_AMOUNT", "The VAT amount is missing (BR-46).", field + ".TaxAmount");
            if (tax is { Category: "E" or "AE" or "K" or "G" or "O", ExemptionReason: null, ExemptionReasonCode: null })
                issues.Error("MISSING_EXEMPTION_REASON", $"VAT category {tax.Category} needs a reason why no VAT is charged (BR-{tax.Category switch { "K" => "IC", "AE" => "AE", var c => c }}-10).", field + ".ExemptionReason");
        }

        for (var i = 0; i < invoice.AllowancesCharges.Count; i++)
        {
            var (ac, field) = (invoice.AllowancesCharges[i], $"AllowancesCharges[{i}]");
            CheckAllowance(ac, field, issues);
            CheckTax(ac.TaxCategory, ac.TaxRate, field, issues);
        }

        if (invoice.Lines.Count == 0) issues.Error("NO_LINE_ITEMS", "The invoice needs at least one line (BR-16).", "Lines");
        for (var i = 0; i < invoice.Lines.Count; i++)
        {
            var (line, field) = (invoice.Lines[i], $"Lines[{i}]");
            issues.Require(line.Name ?? line.Description, "MISSING_LINE_NAME", $"Line {line.Id ?? (i + 1).ToString(CultureInfo.InvariantCulture)} has no name (BR-25).", field + ".Name");
            issues.Require(line.Quantity, "MISSING_LINE_QUANTITY", $"Line {line.Id} has no quantity (BR-22).", field + ".Quantity");
            issues.Require(line.UnitPrice, "MISSING_LINE_PRICE", $"Line {line.Id} has no net price (BR-26).", field + ".UnitPrice");
            issues.Require(line.NetAmount, "MISSING_LINE_AMOUNT", $"Line {line.Id} has no net amount (BR-24).", field + ".NetAmount");
            if (line.UnitPrice < 0) issues.Error("NEGATIVE_LINE_PRICE", $"Line {line.Id} has a negative price; use a negative quantity instead (BR-27).", field + ".UnitPrice");
            if (!Units.LooksValid(line.Unit)) issues.Error("UNKNOWN_UNIT", $"\"{line.Unit}\" is no unit code of UN/ECE recommendation 20 (BR-CL-23).", field + ".Unit");
            CheckTax(line.TaxCategory, line.TaxRate, field, issues);
            for (var j = 0; j < line.AllowancesCharges.Count; j++) CheckAllowance(line.AllowancesCharges[j], $"{field}.AllowancesCharges[{j}]", issues);
        }
        if (Allowances.ForEn16931(invoice.AllowancesCharges, invoice.Totals?.LineTotal).Zip(invoice.AllowancesCharges)
            .Concat(invoice.Lines.SelectMany(l => Allowances.ForEn16931(l.AllowancesCharges, Allowances.StartOf(l)).Zip(l.AllowancesCharges)))
            .Any(x => x.First.Percent != x.Second.Percent))
            issues.Warn("ALLOWANCE_PERCENT_NOT_WRITTEN", "The percentage of an allowance or charge is not written, because the amount it applies to is unknown.", "AllowancesCharges");
        if (invoice.Invoicee is not null)
            issues.Warn("INVOICEE_NOT_WRITTEN", "EN 16931 has no separate invoice recipient; it is not written.", "Invoicee");
    }

    private static void CheckTax(string? category, decimal? rate, string field, Issues issues)
    {
        var name = field.StartsWith("Taxes", StringComparison.Ordinal) ? "" : "Tax";
        if (category is null)
            issues.Error("MISSING_TAX_CATEGORY", "The VAT category is missing.", $"{field}.{name}Category");
        else if (TaxCategories.ToEn16931(category) is null)
            issues.Error("UNKNOWN_TAX_CATEGORY", $"\"{category}\" is no VAT category of EN 16931 (BR-CL-17).", $"{field}.{name}Category");
        if (category != TaxCategories.NotSubject) issues.Require(rate, "MISSING_TAX_RATE", "The VAT rate is missing (BR-48).", $"{field}.{name}Rate");
    }

    private static void CheckAllowance(AllowanceCharge ac, string field, Issues issues)
    {
        issues.Require(ac.Amount, "MISSING_ALLOWANCE_AMOUNT", "The amount of an allowance or charge is missing (BR-31, BR-36).", field + ".Amount");
        issues.Require(ac.Reason ?? ac.ReasonCode, "MISSING_ALLOWANCE_REASON", "An allowance or charge needs a reason (BR-33, BR-38).", field + ".Reason");
    }

    private static void CheckXRechnung(Invoice invoice, Issues issues)
    {
        issues.Require(invoice.BuyerReference, "MISSING_BUYER_REFERENCE", "XRechnung needs a buyer reference, for public authorities the Leitweg-ID (BR-DE-15).", "BuyerReference");
        issues.Require(PaymentMeans.CodeFor(invoice.Payment), "MISSING_PAYMENT_MEANS", "XRechnung needs payment instructions, e.g. an IBAN (BR-DE-1).", "Payment.Iban");
        if (invoice.Payment is { } payment && PaymentMeans.IsDirectDebit(payment.MeansCode))
        {
            issues.Require(payment.MandateReference, "MISSING_MANDATE", "A direct debit needs the mandate reference (PEPPOL-EN16931-R061).", "Payment.MandateReference");
            issues.Require(payment.CreditorId, "MISSING_CREDITOR_ID", "A direct debit needs the creditor identifier of the seller (BR-DE-30).", "Payment.CreditorId");
            issues.Require(payment.DebitedIban, "MISSING_DEBITED_IBAN", "A direct debit needs the account it is taken from (BR-DE-31).", "Payment.DebitedIban");
        }
        if (PaymentMeans.IsCard(invoice.Payment?.MeansCode))
            issues.Require(invoice.Payment!.CardNumber, "MISSING_CARD_NUMBER", "A card payment needs the last digits of the card (BR-DE-24-a).", "Payment.CardNumber");
        issues.Require(invoice.Seller?.ContactName, "MISSING_SELLER_CONTACT", "XRechnung needs a contact of the seller (BR-DE-5).", "Seller.ContactName");
        issues.Require(invoice.Seller?.ContactPhone, "MISSING_SELLER_PHONE", "XRechnung needs the phone number of the seller (BR-DE-6).", "Seller.ContactPhone");
        issues.Require(invoice.Seller?.ContactEmail, "MISSING_SELLER_EMAIL", "XRechnung needs the e-mail address of the seller (BR-DE-7).", "Seller.ContactEmail");
        foreach (var (party, name) in new[] { (invoice.Seller, "Seller"), (invoice.Buyer, "Buyer") })
        {
            if (party is null) continue;
            var code = name.ToUpperInvariant();
            issues.Require(party.Address?.City, $"MISSING_{code}_CITY", $"The city of the {name.ToLowerInvariant()} is missing (BR-DE-3, BR-DE-8).", name + ".Address.City");
            issues.Require(party.Address?.PostalCode, $"MISSING_{code}_POSTAL_CODE", $"The postal code of the {name.ToLowerInvariant()} is missing (BR-DE-4, BR-DE-9).", name + ".Address.PostalCode");
            var (address, scheme) = Endpoint.For(party);
            if (address is null || scheme is null)
                issues.Error($"MISSING_{code}_ELECTRONIC_ADDRESS", $"XRechnung needs an electronic address with scheme for the {name.ToLowerInvariant()}, e.g. an e-mail address.", name + ".ElectronicAddress");
        }
        if (InvoiceTypeCodes.IsValid(invoice.TypeCode) && !InvoiceTypeCodes.IsRecommendedForXRechnung(invoice.TypeCode))
            issues.Warn("TYPE_NOT_RECOMMENDED", $"XRechnung does not recommend the document type \"{invoice.TypeCode}\" (BR-DE-17).", "TypeCode");
    }

    private static void CheckEdifact(Invoice invoice, Issues issues)
    {
        issues.Require(EdifactWriter.Sender(invoice).Id, "MISSING_EDIFACT_SENDER", "EDIFACT needs a sender: set Seller.Gln or Edifact.Sender.", "Edifact.Sender");
        issues.Require(EdifactWriter.Recipient(invoice).Id, "MISSING_EDIFACT_RECIPIENT", "EDIFACT needs a recipient: set Buyer.Gln or Edifact.Recipient.", "Edifact.Recipient");
        for (var i = 0; i < invoice.Lines.Count; i++)
            issues.Require(invoice.Lines[i].TaxRate, "MISSING_TAX_RATE", "The VAT rate is missing.", $"Lines[{i}].TaxRate");
        if (invoice.Taxes.Any(t => t.ExemptionReason is not null))
            issues.Warn("EXEMPTION_NOT_WRITTEN", "EDIFACT INVOIC has no place for the VAT exemption reason; add it to the notes.", "Taxes");
        if (invoice.Payment?.Terms is not null)
            issues.Warn("PAYMENT_TERMS_NOT_WRITTEN", "The payment terms as text are not written; dates and cash discounts are.", "Payment.Terms");
    }

    private static void CheckLines(Invoice invoice, Issues issues, decimal tolerance)
    {
        if (invoice.Lines.Count == 0)
        {
            issues.Warn("NO_LINE_ITEMS", "The invoice has no lines.", "Lines");
            return;
        }
        for (var i = 0; i < invoice.Lines.Count; i++)
        {
            var line = invoice.Lines[i];
            if (line is not { Quantity: { } quantity, UnitPrice: { } price, NetAmount: { } net }) continue;
            var basis = line.PriceBaseQuantity is null or 0 ? 1 : line.PriceBaseQuantity.Value;
            var expected = quantity * price / basis + Balance(line.AllowancesCharges);
            if (Math.Abs(expected - net) > Tolerance)
                issues.Error("LINE_ITEM_AMOUNT_MISMATCH", Format($"Line {line.Id}: the net amount is {net:0.00}, but quantity and price give {expected:0.00}."), $"Lines[{i}].NetAmount");
        }
        var sum = invoice.Lines.Sum(l => l.NetAmount ?? 0);
        if (invoice.Totals?.LineTotal is { } total && Math.Abs(sum - total) > tolerance)
            issues.Error("LINE_SUM_MISMATCH", Format($"The lines add up to {sum:0.00}, but the sum of the lines is given as {total:0.00}."), "Totals.LineTotal");
    }

    private static void CheckTaxes(Invoice invoice, Issues issues)
    {
        for (var i = 0; i < invoice.Taxes.Count; i++)
        {
            if (invoice.Taxes[i] is not { Rate: { } rate and >= 0, TaxableAmount: { } taxable, TaxAmount: { } amount }) continue;
            var expected = Math.Round(taxable * rate / 100, 2, MidpointRounding.AwayFromZero);
            Compare(expected, amount, "TAX_AMOUNT_MISMATCH",
                Format($"{rate:0.##} % VAT on {taxable:0.00} is {expected:0.00}, but the VAT amount is {amount:0.00}."), $"Taxes[{i}].TaxAmount");
        }

        // What the lines, allowances and charges say about each rate. Without their categories there is nothing to compare.
        if (invoice.Taxes.Count == 0 || invoice.Lines.Count == 0 ||
            invoice.Taxes.Any(t => t.Category is null || t.TaxableAmount is null) ||
            invoice.Lines.Any(l => l.TaxCategory is null || l.NetAmount is null) ||
            invoice.AllowancesCharges.Any(a => a.TaxCategory is null || a.Amount is null)) return;
        var expectedByRate = invoice.Lines.Select(l => (Key: KeyOf(l.TaxCategory, l.TaxRate), Amount: l.NetAmount!.Value))
            .Concat(invoice.AllowancesCharges.Select(a => (Key: KeyOf(a.TaxCategory, a.TaxRate), Amount: a.IsCharge ? a.Amount!.Value : -a.Amount!.Value)))
            .ToLookup(x => x.Key, x => x.Amount);
        var statedByRate = invoice.Taxes.ToLookup(t => KeyOf(t.Category, t.Rate), t => t.TaxableAmount!.Value);
        foreach (var key in statedByRate.Select(g => g.Key).Union(expectedByRate.Select(g => g.Key)))
        {
            var (expected, stated) = (expectedByRate[key].Sum(), statedByRate[key].Sum());
            var index = invoice.Taxes.FindIndex(t => KeyOf(t.Category, t.Rate) == key);
            Compare(expected, stated, "TAXABLE_AMOUNT_MISMATCH",
                Format($"The lines, allowances and charges with VAT category {key.Category} and {key.Rate:0.##} % add up to {expected:0.00}, but the VAT breakdown states {stated:0.00}."),
                index < 0 ? "Taxes" : $"Taxes[{index}].TaxableAmount");
        }

        void Compare(decimal expected, decimal stated, string code, string message, string field)
        {
            var difference = Math.Abs(expected - stated);
            if (difference >= TaxLimit) issues.Error(code, message, field);
            else if (difference > Tolerance) issues.Warn(code, message, field);
        }

        static (string Category, decimal Rate) KeyOf(string? category, decimal? rate) => (TaxCategories.ToEn16931(category) ?? category!, rate ?? 0);
    }

    private static void CheckTotals(Invoice invoice, Issues issues, decimal tolerance)
    {
        foreach (var (tax, i) in invoice.Taxes.Select((t, i) => (t, i)))
        {
            if (tax.Rate < 0) issues.Error("NEGATIVE_TAX_RATE", "The VAT rate is negative.", $"Taxes[{i}].Rate");
        }
        if (invoice.Totals is not { } t) return;

        var taxes = invoice.Taxes.Sum(x => x.TaxAmount ?? 0);
        if (invoice.Taxes.Count > 0 && t.TaxTotal is { } taxTotal && Math.Abs(taxes - taxTotal) > tolerance)
            issues.Error("TAX_MISMATCH", Format($"The VAT breakdown adds up to {taxes:0.00}, but the total VAT is {taxTotal:0.00}."), "Totals.TaxTotal");
        if (t is { LineTotal: { } lines, NetTotal: { } net } && Math.Abs(lines - (t.AllowanceTotal ?? 0) + (t.ChargeTotal ?? 0) - net) > tolerance)
            issues.Error("NET_TOTAL_MISMATCH", Format($"Lines, allowances and charges give {lines - (t.AllowanceTotal ?? 0) + (t.ChargeTotal ?? 0):0.00}, but the total without VAT is {net:0.00}."), "Totals.NetTotal");
        if (t is { NetTotal: { } n, TaxTotal: { } x, GrossTotal: { } gross } && Math.Abs(n + x - gross) > tolerance)
            issues.Error("GROSS_TOTAL_MISMATCH", Format($"Net and VAT give {n + x:0.00}, but the total with VAT is {gross:0.00}."), "Totals.GrossTotal");
        if (t is { GrossTotal: { } g, Payable: { } payable } && Math.Abs(g - (t.Prepaid ?? 0) + (t.Rounding ?? 0) - payable) > tolerance)
            issues.Warn("PAYABLE_AMOUNT_MISMATCH", Format($"The amount due should be {g - (t.Prepaid ?? 0) + (t.Rounding ?? 0):0.00}, but is {payable:0.00}."), "Totals.Payable");
    }

    private static decimal Balance(IEnumerable<AllowanceCharge> items) => items.Sum(a => a.IsCharge ? a.Amount ?? 0 : -(a.Amount ?? 0));

    private static string Format(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private sealed class Issues
    {
        public List<InvoiceIssue> List { get; } = [];
        public void Error(string code, string message, string field) => List.Add(new InvoiceIssue(IssueSeverity.Error, code, message, field));
        public void Warn(string code, string message, string field) => List.Add(new InvoiceIssue(IssueSeverity.Warning, code, message, field));
        public void Require(object? value, string code, string message, string field)
        {
            if (value is null || value is string text && string.IsNullOrWhiteSpace(text)) Error(code, message, field);
        }
    }
}

/// <summary>IBAN check according to ISO 13616.</summary>
public static class Iban
{
    /// <summary>
    /// Why the IBAN is wrong, or null if it is right or empty. Deliberately without a table of lengths per country:
    /// one wrong entry would refuse a valid IBAN, and the check digits cover the whole number anyway.
    /// </summary>
    public static string? Problem(string? iban)
    {
        iban = string.Concat((iban ?? "").Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
        if (iban.Length == 0) return null;
        if (iban.Length is < 15 or > 34) return $"An IBAN has 15 to 34 characters, this one has {iban.Length}.";
        if (!iban.All(char.IsAsciiLetterOrDigit)) return "An IBAN consists of letters and digits only.";
        if (!iban[..2].All(char.IsAsciiLetter) || !iban[2..4].All(char.IsAsciiDigit)) return "An IBAN starts with the country code and two check digits, e.g. DE89.";
        var remainder = 0;
        foreach (var c in iban[4..] + iban[..4])
            remainder = char.IsAsciiDigit(c) ? (remainder * 10 + c - '0') % 97 : (remainder * 100 + c - 'A' + 10) % 97;
        return remainder == 1 ? null : "The check digits of the IBAN are wrong, probably a typing or reading error.";
    }
}
