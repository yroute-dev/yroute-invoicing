namespace YRoute.Invoicing.Internal;

/// <summary>
/// The model as the formats need it. It allows missing lists and empty texts, because it is also a storage format; here they
/// become empty lists and null.
/// </summary>
internal static class ModelAccess
{
    public static IReadOnlyList<LineItem> Lines(this Invoice i) => i.LineItems ?? [];
    public static IReadOnlyList<TaxSummary> Taxes(this Invoice i) => i.TaxSummaries ?? [];
    public static IReadOnlyList<AllowanceOrCharge> Allowances(this Invoice i) => i.AllowancesAndCharges ?? [];
    public static IReadOnlyList<AllowanceOrCharge> Allowances(this LineItem l) => l.AllowancesAndCharges ?? [];
    public static IReadOnlyList<InvoiceReference> Documents(this Invoice i) => i.References ?? [];
    public static IReadOnlyList<InvoiceReference> Documents(this LineItem l) => l.References ?? [];
    public static IReadOnlyList<CashDiscount> Discounts(this PaymentInformation? p) => p?.Terms?.CashDiscounts ?? [];

    /// <summary>All free texts, the one without a subject code first.</summary>
    public static IEnumerable<InvoiceNote> AllNotes(this Invoice i) =>
        (i.Notes ?? []).Prepend(new InvoiceNote { Text = i.Note }).Where(n => !string.IsNullOrWhiteSpace(n.Text));

    /// <summary>The first text without a subject code goes to <see cref="Invoice.Note"/>, the others to <see cref="Invoice.Notes"/>.</summary>
    public static void AddNote(this Invoice i, string? text, string? subjectCode = null)
    {
        if (Text.Clean(text) is not { } clean) return;
        if (subjectCode is null && i.Note is null) i.Note = clean;
        else (i.Notes ??= []).Add(new InvoiceNote { Text = clean, SubjectCode = subjectCode });
    }

    /// <summary>Adds a number; the first one of each scheme counts.</summary>
    public static void AddTaxId(this Party party, string schemeId, string? value)
    {
        if (Text.Clean(value) is { } id && party.TaxRegistrations?.Any(t => t.SchemeId == schemeId) != true) party.SetTaxId(schemeId, id);
    }

    public static string? Remittance(this Invoice i) => Text.Clean(i.Payment?.PaymentReference) ?? Text.Clean(i.PaymentReference);

    public static string? TaxCategory(this LineItem l) => Text.Clean(l.Tax?.Category);
    public static decimal? TaxRate(this LineItem l) => l.Tax is { } t ? KnownRate(t.Category, t.Rate) : null;
    public static decimal? KnownRate(this TaxSummary t) => KnownRate(t.Category, t.Rate);

    /// <summary>The rate is no nullable number in the model. "S" with 0 % does not exist, so it can only mean "missing".</summary>
    private static decimal? KnownRate(string? category, decimal rate) =>
        rate == 0 && category is TaxCategories.Standard or TaxCategories.Reduced ? null : rate;

    public static LineItemTax? LineTax(string? category, decimal? rate, decimal? amount = null) =>
        category is null && rate is null && amount is null ? null
            : new LineItemTax { Category = category ?? "", CategoryExplicit = category is not null, Rate = rate ?? 0, Amount = amount };

    /// <summary>Optional lists are null when there is nothing in them, so that they do not show up in the JSON.</summary>
    public static List<T>? OrNull<T>(this IEnumerable<T> items) => items.ToList() is { Count: > 0 } list ? list : null;
}
