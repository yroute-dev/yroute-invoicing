namespace YRoute.Invoicing;

/// <summary>Document type codes (UNTDID 1001, BT-3).</summary>
public static class DocumentTypeCodes
{
    /// <summary>Partial invoice.</summary>
    public const string Partial = "326";
    /// <summary>Commercial invoice.</summary>
    public const string Invoice = "380";
    /// <summary>Credit note.</summary>
    public const string CreditNote = "381";
    /// <summary>Debit note.</summary>
    public const string DebitNote = "383";
    /// <summary>Corrected invoice.</summary>
    public const string Corrected = "384";
    /// <summary>Prepayment invoice.</summary>
    public const string Prepayment = "386";
    /// <summary>Self-billed invoice (Gutschriftverfahren).</summary>
    public const string SelfBilled = "389";

    // EN 16931, BR-CL-01: the UBL schematron splits the list into invoices and credit notes.
    private static readonly HashSet<string> Invoices =
    [
        "71", "80", "82", "84", "102", "130", "202", "203", "204", "211", "218", "219", "295", "325", "326", "331",
        "380", "382", "383", "384", "385", "386", "387", "388", "389", "390", "393", "394", "395", "456", "457", "527",
        "553", "575", "623", "633", "751", "780", "817", "870", "875", "876", "877", "935",
    ];
    private static readonly HashSet<string> CreditNotes =
        ["81", "83", "261", "262", "296", "308", "381", "396", "420", "458", "502", "503", "532"];
    private static readonly HashSet<string> XRechnung = ["326", "380", "381", "384", "389", "875", "876", "877"];

    /// <summary>True if EN 16931 allows the code (BR-CL-01).</summary>
    public static bool IsValid(string? code) => code is not null && (Invoices.Contains(code) || CreditNotes.Contains(code));

    /// <summary>True if the code stands for a credit note, which UBL writes as its own document type.</summary>
    public static bool IsCreditNote(string? code) => code is not null && CreditNotes.Contains(code);

    /// <summary>True if XRechnung recommends the code (BR-DE-17). Others are accepted with a warning.</summary>
    public static bool IsRecommendedForXRechnung(string? code) => code is not null && XRechnung.Contains(code);
}

/// <summary>VAT category codes (UNTDID 5305).</summary>
public static class TaxCategories
{
    /// <summary>Standard rate. In EN 16931 also used for reduced rates; the percentage makes the difference.</summary>
    public const string Standard = "S";
    /// <summary>Lower rate. Exists in EDIFACT only.</summary>
    public const string Reduced = "AA";
    /// <summary>Zero rated.</summary>
    public const string Zero = "Z";
    /// <summary>Exempt.</summary>
    public const string Exempt = "E";
    /// <summary>Intra-community supply.</summary>
    public const string IntraCommunity = "K";
    /// <summary>Reverse charge.</summary>
    public const string ReverseCharge = "AE";
    /// <summary>Export outside the EU.</summary>
    public const string Export = "G";
    /// <summary>Not subject to VAT.</summary>
    public const string NotSubject = "O";

    private static readonly HashSet<string> En16931 = ["AE", "L", "M", "E", "S", "Z", "G", "O", "K", "B"];

    /// <summary>The EN 16931 code for a category, or null if there is none. "AA" becomes "S".</summary>
    public static string? ToEn16931(string? category) =>
        category == Reduced ? Standard : category is not null && En16931.Contains(category) ? category : null;
}
