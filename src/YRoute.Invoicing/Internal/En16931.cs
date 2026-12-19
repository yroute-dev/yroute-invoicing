using System.Globalization;
using System.Text.RegularExpressions;

namespace YRoute.Invoicing.Internal;

/// <summary>
/// XRechnung carries cash discounts as a fixed line in the payment terms (BR-DE-18):
/// <c>#SKONTO#TAGE=14#PROZENT=2.00#BASISBETRAG=100.00#</c>.
/// </summary>
internal static partial class Skonto
{
    [GeneratedRegex(@"^[ \t]*#SKONTO#TAGE=(\d{1,4})#PROZENT=(\d+(?:\.\d+)?)(?:#BASISBETRAG=(-?\d+(?:\.\d+)?))?#[ \t]*\r?$", RegexOptions.Multiline)]
    private static partial Regex Line();

    public static void ExtractFromTerms(PaymentTerms terms)
    {
        if (terms.Description is null) return;
        foreach (Match m in Line().Matches(terms.Description))
        {
            (terms.CashDiscounts ??= []).Add(new CashDiscount
            {
                Days = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
                Percent = Text.Decimal(m.Groups[2].Value),
                BaseAmount = m.Groups[3].Success ? Text.Decimal(m.Groups[3].Value) : null,
            });
        }
        terms.Description = Text.Clean(Line().Replace(terms.Description, ""));
    }

    public static string? TermsText(Invoice invoice)
    {
        var terms = Text.Clean(invoice.Payment?.Terms?.Description);
        var discounts = invoice.Payment.Discounts().Where(d => d.Percent > 0 && DaysOf(d, invoice) is not null).ToList();
        if (discounts.Count == 0) return terms;
        // The rule wants a line break after every #SKONTO# line.
        return (terms is null ? "" : terms + "\n") + string.Concat(discounts.Select(d =>
            $"#SKONTO#TAGE={DaysOf(d, invoice)}#PROZENT={Text.Amount(d.Percent!.Value)}" +
            (d.BaseAmount is { } b ? $"#BASISBETRAG={Text.Amount(b)}" : "") + "#\n"));
    }

    /// <summary>The days; counted from the issue date if only the last day is known.</summary>
    public static int? DaysOf(CashDiscount d, Invoice invoice) =>
        d.Days ?? (Text.Date(d.DiscountDate) is { } until && Text.Date(invoice.IssueDate) is { } issued && until >= issued ? until.DayNumber - issued.DayNumber : null);
}

internal static class Endpoint
{
    /// <summary>The electronic address, or one that follows from the data: the German VAT id or the e-mail address.</summary>
    public static (string? Address, string? Scheme) For(Party party)
    {
        if (party.ElectronicAddress is { } address)
            return (address, party.ElectronicAddressScheme ?? (address.Contains('@') ? "EM" : null));
        if (party.VatId is { } vat && vat.StartsWith("DE", StringComparison.OrdinalIgnoreCase)) return (vat, "9930");
        return party.ContactEmail is { } mail ? (mail, "EM") : (null, null);
    }
}

internal static class PaymentMeans
{
    private static readonly HashSet<string> Sepa =
    [
        "AT", "BE", "BG", "CH", "CY", "CZ", "DE", "DK", "EE", "ES", "FI", "FR", "GB", "GR", "HR", "HU", "IE", "IS", "IT", "LI",
        "LT", "LU", "LV", "MC", "MT", "NL", "NO", "PL", "PT", "RO", "SE", "SI", "SK", "SM",
    ];

    // An invoice states one way to pay: a transfer, a card or a direct debit (BR-DE-23 to BR-DE-25).
    public static bool IsTransfer(string? code) => code is "30" or "58";
    public static bool IsCard(string? code) => code is "48" or "54" or "55";
    public static bool IsDirectDebit(string? code) => code is "49" or "59";

    /// <summary>The given code; with an IBAN but no code it is a credit transfer.</summary>
    public static string? CodeFor(PaymentInformation? payment) =>
        Text.Clean(payment?.MeansCode) ?? (payment?.BankAccount?.Iban is { Length: > 2 } iban ? Sepa.Contains(iban[..2].ToUpperInvariant()) ? "58" : "30" : null);
}

/// <summary>Allowances and charges the way EN 16931 wants them.</summary>
internal static class Allowances
{
    private static readonly HashSet<string> AllowanceReasons = [.. "41 42 60 62 63 64 65 66 67 68 70 71 88 95 100 102 103 104 105".Split(' ')];

    private static readonly HashSet<string> ChargeReasons =
    [
        .. ("AA AAA AAC AAD AAE AAF AAH AAI AAS AAT AAV AAY AAZ ABA ABB ABC ABD ABF ABK ABL ABN ABR ABS ABT ABU ACF ACG ACH ACI ACJ ACK ACL ACM " +
            "ACS ADC ADE ADJ ADK ADL ADM ADN ADO ADP ADQ ADR ADT ADW ADY ADZ AEA AEB AEC AED AEF AEH AEI AEJ AEK AEL AEM AEN AEO AEP AES AET AEU " +
            "AEV AEW AEX AEY AEZ AJ AU CA CAB CAD CAE CAF CAI CAJ CAK CAL CAM CAN CAO CAP CAQ CAR CAS CAT CAU CAV CAW CAX CAY CAZ CD CG CS CT DAB " +
            "DAD DAC DAF DAG DAH DAI DAJ DAK DAL DAM DAN DAO DAP DAQ DL EG EP ER FAA FAB FAC FC FH FI GAA HAA HD HH IAA IAB ID IF IR IS KO L1 LA " +
            "LAA LAB LF MAE MI ML NAA OA PA PAA PC PL PRV RAB RAC RAD RAF RE RF RH RV SA SAA SAD SAE SAI SG SH SM SU TAB TAC TT TV V1 V2 WH XAA " +
            "YY ZZZ").Split(' '),
    ];

    public static bool IsAllowanceReason(string? code) => code is not null && AllowanceReasons.Contains(code);

    /// <param name="items">All allowances and charges of the invoice or of one line, in order.</param>
    /// <param name="start">The amount they apply to.</param>
    public static IEnumerable<AllowanceOrCharge> ForEn16931(IEnumerable<AllowanceOrCharge> items, decimal? start)
    {
        var rest = start;
        foreach (var item in items)
        {
            var (code, reason) = ReasonOf(item);
            var basis = item.BaseAmount ?? BasisOf(item, rest, start);
            yield return new AllowanceOrCharge
            {
                Type = item.Type, Amount = item.Amount, BaseAmount = basis,
                // A percentage without its base is not allowed (PEPPOL-EN16931-R041).
                Percent = basis is null ? null : item.Percent,
                Reason = reason, Qualifier = code, TaxCategory = item.TaxCategory, TaxRate = item.TaxRate,
            };
            rest += item.IsCharge ? item.Amount : -item.Amount;
        }
    }

    public static decimal? StartOf(LineItem line) =>
        line.Quantity * line.UnitPrice / (line.PriceBaseQuantity is { } b and not 0 ? b : 1);

    /// <summary>EDIFACT uses other codes for discounts. An unknown code becomes the text, so that it is not lost.</summary>
    private static (string? Code, string? Reason) ReasonOf(AllowanceOrCharge item) => item switch
    {
        { Qualifier: null } => (null, item.Reason),
        { IsCharge: true } when ChargeReasons.Contains(item.Qualifier) => (item.Qualifier, item.Reason),
        { IsCharge: false } when AllowanceReasons.Contains(item.Qualifier) => (item.Qualifier, item.Reason),
        { IsCharge: false, Qualifier: "DI" } => ("95", item.Reason), // both mean "discount"
        _ => (null, item.Reason ?? item.Qualifier),
    };

    /// <summary>What the percentage applies to, but only if it gives exactly the stated amount.</summary>
    private static decimal? BasisOf(AllowanceOrCharge item, params decimal?[] candidates)
    {
        if (item.Percent is not { } percent || item.Amount is not { } amount) return null;
        return candidates.FirstOrDefault(c => c is { } basis && Math.Abs(Round(basis) * percent / 100 - amount) <= 0.01m) is { } found ? Round(found) : null;
    }

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
