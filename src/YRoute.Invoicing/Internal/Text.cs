using System.Globalization;

namespace YRoute.Invoicing.Internal;

/// <summary>Parsing and formatting shared by all formats. Always culture-invariant.</summary>
internal static class Text
{
    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>A machine-written number; both "." and "," are decimal separators, there are no thousands separators.</summary>
    public static decimal? Decimal(string? value) =>
        decimal.TryParse(value?.Trim().Replace(',', '.'),
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out var d) ? d : null;

    public static DateOnly? Date(string? value)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        // Cuts a time or a time zone, e.g. 2026-01-31T10:00:00 or 2026-01-31+01:00.
        if (value.Length > 10 && (value[4] == '-' || value[2] == '.')) value = value[..10];
        string[] formats = ["yyyy-MM-dd", "yyyyMMdd", "yyMMdd", "dd.MM.yyyy", "yyyyMMddHHmm", "yyyyMMddHHmmss"];
        return DateTime.TryParseExact(value, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? DateOnly.FromDateTime(d) : null;
    }

    /// <summary>An amount with exactly two decimals.</summary>
    public static string Amount(decimal value) =>
        Math.Round(value, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>A number without trailing zeros; prices and quantities keep all their decimals.</summary>
    public static string Number(decimal value) => value.ToString("0.############", CultureInfo.InvariantCulture);

    public static string? Amount(decimal? value) => value is { } v ? Amount(v) : null;

    public static string? Number(decimal? value) => value is { } v ? Number(v) : null;

    public static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>A date from any source as yyyy-MM-dd, null if it is none.</summary>
    public static string? Iso(string? date) => Date(date) is { } d ? Iso(d) : null;

    /// <summary>A date of the model as yyyyMMdd, null if it is none.</summary>
    public static string? Compact(string? date) => Date(date)?.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
}

/// <summary>Units: UN/ECE recommendation 20 for EN 16931, plus the names people use.</summary>
internal static class Units
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PCE"] = "H87", ["PC"] = "H87", ["PCS"] = "H87", ["ST"] = "H87", ["Stk"] = "H87", ["Stk."] = "H87", ["Stck"] = "H87",
        ["Stück"] = "H87", ["h"] = "HUR", ["Std"] = "HUR", ["Std."] = "HUR", ["Stunde"] = "HUR", ["Stunden"] = "HUR",
        ["Tag"] = "DAY", ["Tage"] = "DAY", ["Monat"] = "MON", ["Monate"] = "MON", ["kg"] = "KGM", ["g"] = "GRM",
        ["t"] = "TNE", ["to"] = "TNE", ["m"] = "MTR", ["lfm"] = "MTR", ["cm"] = "CMT", ["mm"] = "MMT", ["km"] = "KMT",
        ["m2"] = "MTK", ["m²"] = "MTK", ["qm"] = "MTK", ["m3"] = "MTQ", ["m³"] = "MTQ", ["cbm"] = "MTQ", ["l"] = "LTR",
        ["Liter"] = "LTR", ["kWh"] = "KWH", ["pauschal"] = "LS", ["psch"] = "LS", ["Psch."] = "LS", ["%"] = "P1",
    };

    /// <summary>The code for a unit; "C62" (one) if there is none.</summary>
    public static string ToCode(string? unit) =>
        string.IsNullOrWhiteSpace(unit) ? "C62" : Names.GetValueOrDefault(unit.Trim(), unit.Trim());

    /// <summary>EDIFACT partners expect PCE for pieces.</summary>
    public static string ToEdifact(string? unit) => ToCode(unit) is "H87" or "C62" ? "PCE" : ToCode(unit);

    public static bool LooksValid(string? unit) =>
        ToCode(unit) is { Length: 2 or 3 } code && code.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c));
}
