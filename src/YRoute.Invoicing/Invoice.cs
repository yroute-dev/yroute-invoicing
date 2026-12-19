using System.Text.Json.Serialization;

namespace YRoute.Invoicing;

/// <summary>
/// The invoice every format is read into and written from. Formats are never converted directly into each other.
/// Business term numbers (BT-n) refer to EN 16931.
/// </summary>
/// <remarks>
/// Derive from it to add data of your own application; readers and writers only know the fields below.
/// Made to be stored as JSON. The names are stable: fields are added, never renamed or removed. Dates are texts in the form
/// yyyy-MM-dd. Fields that not every invoice has are left out of the JSON while they are empty.
/// </remarks>
public class Invoice
{
    /// <summary>Invoice number (BT-1).</summary>
    [JsonPropertyName("invoice_number")]
    public string? InvoiceNumber { get; set; }
    /// <summary>
    /// Document type code from UNTDID 1001 (BT-3), see <see cref="DocumentTypeCodes"/>. It has to be set, because a silent
    /// "380" would turn every credit note into an invoice. Null only if a source does not say what it is.
    /// </summary>
    [JsonPropertyName("invoice_type"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public required string? InvoiceType { get; set; }
    /// <summary>Issue date (BT-2), yyyy-MM-dd.</summary>
    [JsonPropertyName("issue_date")]
    public string? IssueDate { get; set; }
    /// <summary>Delivery date (BT-72), or the first day if the delivery took several, yyyy-MM-dd.</summary>
    [JsonPropertyName("delivery_date")]
    public string? DeliveryDate { get; set; }
    /// <summary>Last day of the delivery, if it took several, yyyy-MM-dd.</summary>
    [JsonPropertyName("delivery_date_end")]
    public string? DeliveryDateEnd { get; set; }
    /// <summary>Currency, ISO 4217 (BT-5).</summary>
    [JsonPropertyName("currency_code")]
    public string? CurrencyCode { get; set; }
    /// <summary>Language of the document, ISO 639-1.</summary>
    [JsonPropertyName("language")]
    public string? Language { get; set; }
    /// <summary>Free text (BT-22). Further texts, and those with a subject code, are in <see cref="Notes"/>.</summary>
    [JsonPropertyName("note")]
    public string? Note { get; set; }
    /// <summary>Further free texts with their optional subject code.</summary>
    [JsonPropertyName("notes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<InvoiceNote>? Notes { get; set; }
    /// <summary>Purchase order number of the buyer (BT-13).</summary>
    [JsonPropertyName("purchase_order_reference")]
    public string? PurchaseOrderReference { get; set; }
    /// <summary>Order number of the seller (BT-14).</summary>
    [JsonPropertyName("sales_order_reference"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SalesOrderReference { get; set; }
    /// <summary>Contract number (BT-12).</summary>
    [JsonPropertyName("contract_reference")]
    public string? ContractReference { get; set; }
    /// <summary>Project number (BT-11).</summary>
    [JsonPropertyName("project_reference"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProjectReference { get; set; }
    /// <summary>Tender or lot (BT-17).</summary>
    [JsonPropertyName("tender_reference"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TenderReference { get; set; }
    /// <summary>Buyer reference (BT-10); in Germany the Leitweg-ID of public authorities.</summary>
    [JsonPropertyName("routing_id")]
    public string? RoutingId { get; set; }
    /// <summary>Remittance information (BT-83), used if <see cref="PaymentInformation.PaymentReference"/> is empty.</summary>
    [JsonPropertyName("payment_reference")]
    public string? PaymentReference { get; set; }
    /// <summary>Start of the invoicing period (BT-73), yyyy-MM-dd.</summary>
    [JsonPropertyName("billing_period_start")]
    public string? BillingPeriodStart { get; set; }
    /// <summary>End of the invoicing period (BT-74), yyyy-MM-dd.</summary>
    [JsonPropertyName("billing_period_end")]
    public string? BillingPeriodEnd { get; set; }
    /// <summary>Seller (BG-4).</summary>
    [JsonPropertyName("seller")]
    public Party? Seller { get; set; }
    /// <summary>Buyer (BG-7).</summary>
    [JsonPropertyName("buyer")]
    public Party? Buyer { get; set; }
    /// <summary>Recipient of the invoice when it differs from the buyer. Not part of EN 16931.</summary>
    [JsonPropertyName("invoicee")]
    public Party? Invoicee { get; set; }
    /// <summary>Party the goods are delivered to (BG-13).</summary>
    [JsonPropertyName("delivery_party")]
    public Party? DeliveryParty { get; set; }
    /// <summary>Invoice lines (BG-25).</summary>
    [JsonPropertyName("line_items")]
    public List<LineItem>? LineItems { get; set; }
    /// <summary>VAT breakdown (BG-23).</summary>
    [JsonPropertyName("tax_summaries")]
    public List<TaxSummary>? TaxSummaries { get; set; }
    /// <summary>Document totals (BG-22).</summary>
    [JsonPropertyName("totals")]
    public InvoiceTotals? Totals { get; set; }
    /// <summary>Payment instructions and terms.</summary>
    [JsonPropertyName("payment")]
    public PaymentInformation? Payment { get; set; }
    /// <summary>Delivery terms, usually an Incoterms code such as "CIP".</summary>
    [JsonPropertyName("delivery_terms")]
    public string? DeliveryTerms { get; set; }
    /// <summary>Allowances and charges on document level (BG-20, BG-21).</summary>
    [JsonPropertyName("allowances")]
    public List<AllowanceOrCharge>? AllowancesAndCharges { get; set; }
    /// <summary>Other documents this invoice refers to.</summary>
    [JsonPropertyName("references")]
    public List<InvoiceReference>? References { get; set; }
    /// <summary>Specification identifier (BT-24) of the source document.</summary>
    [JsonPropertyName("specification_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SpecificationId { get; set; }
    /// <summary>Business process (BT-23) of the source document.</summary>
    [JsonPropertyName("business_process_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BusinessProcessId { get; set; }
    /// <summary>EDIFACT interchange data, if the invoice came from or goes to EDIFACT.</summary>
    [JsonPropertyName("edifact"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EdifactEnvelope? Edifact { get; set; }
    /// <summary>Cash register data, if the invoice came from DSFinV-K.</summary>
    [JsonPropertyName("cash_register"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CashRegisterData? CashRegister { get; set; }
}

/// <summary>A free text of the invoice.</summary>
public class InvoiceNote
{
    /// <summary>The text (BT-22).</summary>
    [JsonPropertyName("text")]
    public string? Text { get; set; }
    /// <summary>What the text is about, UNTDID 4451 (BT-21).</summary>
    [JsonPropertyName("subject_code")]
    public string? SubjectCode { get; set; }
}

/// <summary>Postal address.</summary>
public class Address
{
    /// <summary>Street and house number.</summary>
    [JsonPropertyName("street")]
    public string? Street { get; set; }
    /// <summary>Second address line.</summary>
    [JsonPropertyName("additional")]
    public string? Additional { get; set; }
    /// <summary>City.</summary>
    [JsonPropertyName("city")]
    public string? City { get; set; }
    /// <summary>Postal code.</summary>
    [JsonPropertyName("postal_code")]
    public string? PostalCode { get; set; }
    /// <summary>Country, ISO 3166-1 alpha-2.</summary>
    [JsonPropertyName("country_code")]
    public string? CountryCode { get; set; }
    /// <summary>State or region.</summary>
    [JsonPropertyName("state")]
    public string? State { get; set; }
}

/// <summary>Seller, buyer or another party.</summary>
public class Party
{
    /// <summary>Legal name (BT-27, BT-44).</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }
    /// <summary>Trading name, if different (BT-28, BT-45).</summary>
    [JsonPropertyName("trading_name")]
    public string? TradingName { get; set; }
    /// <summary>Further legal information, e.g. the managing directors (BT-33).</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }
    /// <summary>Identifier such as a customer or supplier number (BT-29, BT-46).</summary>
    [JsonPropertyName("party_id")]
    public string? PartyId { get; set; }
    /// <summary>ISO 6523 scheme of <see cref="PartyId"/>, four digits.</summary>
    [JsonPropertyName("party_id_scheme"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PartyIdScheme { get; set; }
    /// <summary>Global location number, 13 digits.</summary>
    [JsonPropertyName("gln")]
    public string? Gln { get; set; }
    /// <summary>Company register number (BT-30, BT-47).</summary>
    [JsonPropertyName("registration_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RegistrationId { get; set; }
    /// <summary>ISO 6523 scheme of <see cref="RegistrationId"/>.</summary>
    [JsonPropertyName("registration_id_scheme"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RegistrationIdScheme { get; set; }
    /// <summary>Postal address.</summary>
    [JsonPropertyName("address")]
    public Address? Address { get; set; }
    /// <summary>VAT identifier and local tax number; see <see cref="VatId"/> and <see cref="TaxNumber"/> for reading.</summary>
    [JsonPropertyName("tax_registrations")]
    public List<TaxRegistration>? TaxRegistrations { get; set; }
    /// <summary>Contact person or department.</summary>
    [JsonPropertyName("contact_name")]
    public string? ContactName { get; set; }
    /// <summary>E-mail address of the contact.</summary>
    [JsonPropertyName("contact_email")]
    public string? ContactEmail { get; set; }
    /// <summary>Phone number of the contact.</summary>
    [JsonPropertyName("contact_phone")]
    public string? ContactPhone { get; set; }
    /// <summary>Electronic address, e.g. a Peppol id or an e-mail address (BT-34, BT-49).</summary>
    [JsonPropertyName("electronic_address")]
    public string? ElectronicAddress { get; set; }
    /// <summary>Scheme of <see cref="ElectronicAddress"/>, e.g. "EM" for e-mail or "9930" for a German VAT id.</summary>
    [JsonPropertyName("electronic_address_scheme")]
    public string? ElectronicAddressScheme { get; set; }
    /// <summary>Who assigned the number in an EDIFACT NAD segment (DE 3055), e.g. "9" for GS1, "92" for the partners.</summary>
    [JsonPropertyName("nad_id_qualifier")]
    public string? NadIdQualifier { get; set; }

    /// <summary>VAT identifier from <see cref="TaxRegistrations"/>, e.g. "DE123456789" (BT-31, BT-48).</summary>
    [JsonIgnore]
    public string? VatId => TaxId(TaxRegistration.Vat);
    /// <summary>Local tax number from <see cref="TaxRegistrations"/> (BT-32).</summary>
    [JsonIgnore]
    public string? TaxNumber => TaxId(TaxRegistration.TaxNumber);

    /// <summary>Sets, replaces or (with null) removes a tax registration.</summary>
    /// <param name="schemeId"><see cref="TaxRegistration.Vat"/> or <see cref="TaxRegistration.TaxNumber"/>.</param>
    /// <param name="value">The number.</param>
    public void SetTaxId(string schemeId, string? value)
    {
        TaxRegistrations?.RemoveAll(t => t.SchemeId == schemeId);
        if (!string.IsNullOrWhiteSpace(value)) (TaxRegistrations ??= []).Add(new TaxRegistration { SchemeId = schemeId, Value = value });
    }

    private string? TaxId(string schemeId) =>
        TaxRegistrations?.FirstOrDefault(t => t.SchemeId == schemeId && !string.IsNullOrWhiteSpace(t.Value))?.Value;
}

/// <summary>A number the tax authorities know a party by.</summary>
public class TaxRegistration
{
    /// <summary>Scheme of a VAT identifier.</summary>
    public const string Vat = "VA";
    /// <summary>Scheme of a local tax number.</summary>
    public const string TaxNumber = "FC";

    /// <summary><see cref="Vat"/> or <see cref="TaxNumber"/>.</summary>
    [JsonPropertyName("scheme_id")]
    public required string SchemeId { get; set; }
    /// <summary>The number.</summary>
    [JsonPropertyName("value")]
    public required string Value { get; set; }
}

/// <summary>One invoice line.</summary>
public class LineItem
{
    /// <summary>Line number (BT-126).</summary>
    [JsonPropertyName("id")]
    public required string Id { get; set; }
    /// <summary>Item name (BT-153).</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }
    /// <summary>Item description (BT-154).</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }
    /// <summary>Note on the line (BT-127).</summary>
    [JsonPropertyName("note"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; set; }
    /// <summary>Invoiced quantity (BT-129).</summary>
    [JsonPropertyName("quantity")]
    public decimal? Quantity { get; set; }
    /// <summary>Unit, UN/ECE recommendation 20 (BT-130). Common names such as "Stk" are translated when writing.</summary>
    [JsonPropertyName("unit")]
    public string? Unit { get; set; }
    /// <summary>Net price per <see cref="PriceBaseQuantity"/> (BT-146).</summary>
    [JsonPropertyName("unit_price")]
    public decimal? UnitPrice { get; set; }
    /// <summary>Quantity the price is for, 1 if empty (BT-149).</summary>
    [JsonPropertyName("price_base_quantity"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? PriceBaseQuantity { get; set; }
    /// <summary>Net amount of the line (BT-131).</summary>
    [JsonPropertyName("net_amount")]
    public decimal? NetAmount { get; set; }
    /// <summary>Amount of the line with VAT. Not part of EN 16931.</summary>
    [JsonPropertyName("gross_amount")]
    public decimal? GrossAmount { get; set; }
    /// <summary>Discount in percent, for display only. What is calculated with is in <see cref="AllowancesAndCharges"/>.</summary>
    [JsonPropertyName("discount_percent")]
    public decimal? DiscountPercent { get; set; }
    /// <summary>Discount as amount, for display only. What is calculated with is in <see cref="AllowancesAndCharges"/>.</summary>
    [JsonPropertyName("discount_amount")]
    public decimal? DiscountAmount { get; set; }
    /// <summary>Allowances and charges between price and net amount (BG-27, BG-28).</summary>
    [JsonPropertyName("allowances"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AllowanceOrCharge>? AllowancesAndCharges { get; set; }
    /// <summary>VAT of the line. Null if the source says nothing about it.</summary>
    [JsonPropertyName("tax")]
    public LineItemTax? Tax { get; set; }
    /// <summary>GTIN / EAN of the item (BT-157).</summary>
    [JsonPropertyName("gtin")]
    public string? Gtin { get; set; }
    /// <summary>Article number of the seller (BT-155).</summary>
    [JsonPropertyName("article_number")]
    public string? ArticleNumber { get; set; }
    /// <summary>Article number of the buyer (BT-156).</summary>
    [JsonPropertyName("buyer_reference")]
    public string? BuyerReference { get; set; }
    /// <summary>Line of the purchase order (BT-132).</summary>
    [JsonPropertyName("order_line_reference")]
    public string? OrderLineReference { get; set; }
    /// <summary>Orders and delivery notes of the line (EDIFACT).</summary>
    [JsonPropertyName("references")]
    public List<InvoiceReference>? References { get; set; }
    /// <summary>Start of the line period (BT-134), yyyy-MM-dd.</summary>
    [JsonPropertyName("billing_period_start")]
    public string? BillingPeriodStart { get; set; }
    /// <summary>End of the line period (BT-135), yyyy-MM-dd.</summary>
    [JsonPropertyName("billing_period_end")]
    public string? BillingPeriodEnd { get; set; }
    /// <summary>Identifier of the invoiced object, e.g. a meter (BT-128).</summary>
    [JsonPropertyName("object_id")]
    public string? ObjectId { get; set; }
    /// <summary>Kind of <see cref="ObjectId"/>, "130" for an invoiced object.</summary>
    [JsonPropertyName("object_type")]
    public string? ObjectType { get; set; }
    /// <summary>Account or cost centre of the buyer (BT-133).</summary>
    [JsonPropertyName("account_code")]
    public string? AccountCode { get; set; }
    /// <summary>Delivered quantity, where it differs (EDIFACT QTY+46).</summary>
    [JsonPropertyName("delivered_quantity")]
    public decimal? DeliveredQuantity { get; set; }
}

/// <summary>VAT of an invoice line.</summary>
public class LineItemTax
{
    /// <summary>VAT category, UNTDID 5305 (BT-151), see <see cref="TaxCategories"/>. Empty if the source does not say it.</summary>
    [JsonPropertyName("category")]
    public string Category { get; set; } = TaxCategories.Standard;
    /// <summary>VAT rate in percent (BT-152). A standard rate of 0 means that the rate is missing.</summary>
    [JsonPropertyName("rate")]
    public decimal Rate { get; set; }
    /// <summary>VAT amount of the line. Not part of EN 16931, used by EDIFACT.</summary>
    [JsonPropertyName("amount")]
    public decimal? Amount { get; set; }
    /// <summary>False if the category was not in the source.</summary>
    [JsonPropertyName("category_explicit")]
    public bool CategoryExplicit { get; set; } = true;
    /// <summary>VAT key of DSFinV-K (1 to 7), if known.</summary>
    [JsonPropertyName("tax_code")]
    public int? TaxCode { get; set; }
}

/// <summary>An allowance or a charge on document or line level.</summary>
public class AllowanceOrCharge
{
    /// <summary><see cref="Type"/> of an allowance.</summary>
    public const string Allowance = "A";
    /// <summary><see cref="Type"/> of a charge.</summary>
    public const string Charge = "C";

    /// <summary>"A" for an allowance, "C" for a charge. Freight is a charge, not a discount.</summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = Allowance;
    /// <summary>Order in which they are calculated.</summary>
    [JsonPropertyName("sequence")]
    public int? Sequence { get; set; }
    /// <summary>Reason as code (UNTDID 5189 for allowances, 7161 for charges), e.g. "95" or in EDIFACT "DI" for a discount.</summary>
    [JsonPropertyName("qualifier")]
    public string? Qualifier { get; set; }
    /// <summary>Reason as text.</summary>
    [JsonPropertyName("reason"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; set; }
    /// <summary>Percentage, if calculated from one.</summary>
    [JsonPropertyName("percent")]
    public decimal? Percent { get; set; }
    /// <summary>Amount the percentage applies to.</summary>
    [JsonPropertyName("base_amount"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? BaseAmount { get; set; }
    /// <summary>Amount without VAT, always positive.</summary>
    [JsonPropertyName("amount")]
    public decimal? Amount { get; set; }
    /// <summary>VAT category (document level only).</summary>
    [JsonPropertyName("tax_category"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TaxCategory { get; set; }
    /// <summary>VAT rate in percent (document level only).</summary>
    [JsonPropertyName("tax_rate"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? TaxRate { get; set; }

    /// <summary>True for a charge, false for an allowance.</summary>
    [JsonIgnore]
    public bool IsCharge => Type == Charge;
}

/// <summary>One group of the VAT breakdown.</summary>
public class TaxSummary
{
    /// <summary>
    /// VAT category, UNTDID 5305 (BT-118), see <see cref="TaxCategories"/>. It does not follow from the rate: 0 % can be
    /// zero rated, exempt, reverse charge and more. Empty if a source does not say it.
    /// </summary>
    [JsonPropertyName("category")]
    public required string Category { get; set; }
    /// <summary>VAT rate in percent (BT-119). A standard rate of 0 means that the rate is missing.</summary>
    [JsonPropertyName("rate")]
    public required decimal Rate { get; set; }
    /// <summary>Net amount the rate applies to (BT-116).</summary>
    [JsonPropertyName("taxable_amount")]
    public required decimal TaxableAmount { get; set; }
    /// <summary>VAT amount (BT-117).</summary>
    [JsonPropertyName("tax_amount")]
    public required decimal TaxAmount { get; set; }
    /// <summary>Why no VAT is charged, as text (BT-120).</summary>
    [JsonPropertyName("exemption_reason")]
    public string? ExemptionReason { get; set; }
    /// <summary>Why no VAT is charged, as VATEX code (BT-121).</summary>
    [JsonPropertyName("exemption_reason_code"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExemptionReasonCode { get; set; }
}

/// <summary>Document totals.</summary>
public class InvoiceTotals
{
    /// <summary>Sum of the line net amounts (BT-106).</summary>
    [JsonPropertyName("line_net_total")]
    public decimal? LineNetTotal { get; set; }
    /// <summary>Sum of the document allowances (BT-107).</summary>
    [JsonPropertyName("allowance_total")]
    public decimal? AllowanceTotal { get; set; }
    /// <summary>Sum of the document charges (BT-108).</summary>
    [JsonPropertyName("charge_total")]
    public decimal? ChargeTotal { get; set; }
    /// <summary>Total without VAT (BT-109).</summary>
    [JsonPropertyName("tax_exclusive_amount")]
    public decimal? TaxExclusiveAmount { get; set; }
    /// <summary>Total with VAT (BT-112).</summary>
    [JsonPropertyName("tax_inclusive_amount")]
    public decimal? TaxInclusiveAmount { get; set; }
    /// <summary>Total VAT (BT-110).</summary>
    [JsonPropertyName("tax_total")]
    public decimal? TaxTotal { get; set; }
    /// <summary>Amount already paid (BT-113).</summary>
    [JsonPropertyName("prepaid_amount")]
    public decimal? PrepaidAmount { get; set; }
    /// <summary>Amount due (BT-115).</summary>
    [JsonPropertyName("payable_amount")]
    public decimal? PayableAmount { get; set; }
    /// <summary>Rounding (BT-114).</summary>
    [JsonPropertyName("rounding_amount")]
    public decimal? RoundingAmount { get; set; }
}

/// <summary>Payment instructions and terms.</summary>
public class PaymentInformation
{
    /// <summary>Payment means, UNTDID 4461 (BT-81), e.g. "58" for a SEPA credit transfer.</summary>
    [JsonPropertyName("means_code")]
    public string? MeansCode { get; set; }
    /// <summary>Payment means as text (BT-82).</summary>
    [JsonPropertyName("means_text")]
    public string? MeansText { get; set; }
    /// <summary>Remittance information (BT-83).</summary>
    [JsonPropertyName("payment_reference")]
    public string? PaymentReference { get; set; }
    /// <summary>Account to pay to (BG-17).</summary>
    [JsonPropertyName("bank_account")]
    public BankAccount? BankAccount { get; set; }
    /// <summary>When to pay.</summary>
    [JsonPropertyName("terms")]
    public PaymentTerms? Terms { get; set; }
    /// <summary>Mandate reference of a direct debit (BT-89).</summary>
    [JsonPropertyName("mandate_reference"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MandateReference { get; set; }
    /// <summary>Creditor identifier of the seller for direct debits (BT-90).</summary>
    [JsonPropertyName("creditor_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CreditorId { get; set; }
    /// <summary>IBAN of the buyer that a direct debit is taken from (BT-91).</summary>
    [JsonPropertyName("debited_iban"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DebitedIban { get; set; }
    /// <summary>The last digits of the payment card (BT-87). Never the full number.</summary>
    [JsonPropertyName("card_number"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CardNumber { get; set; }
    /// <summary>Holder of the payment card (BT-88).</summary>
    [JsonPropertyName("card_holder"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CardHolder { get; set; }
}

/// <summary>Bank account.</summary>
public class BankAccount
{
    /// <summary>IBAN (BT-84).</summary>
    [JsonPropertyName("iban")]
    public string? Iban { get; set; }
    /// <summary>BIC (BT-86).</summary>
    [JsonPropertyName("bic")]
    public string? Bic { get; set; }
    /// <summary>Account holder (BT-85).</summary>
    [JsonPropertyName("account_name")]
    public string? AccountName { get; set; }
    /// <summary>Name of the bank. Not part of EN 16931.</summary>
    [JsonPropertyName("bank_name")]
    public string? BankName { get; set; }
}

/// <summary>When an invoice has to be paid.</summary>
public class PaymentTerms
{
    /// <summary>Payment terms as text (BT-20).</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }
    /// <summary>Due date (BT-9), yyyy-MM-dd.</summary>
    [JsonPropertyName("due_date")]
    public string? DueDate { get; set; }
    /// <summary>Value date (Valuta) from which the terms count, yyyy-MM-dd. EDIFACT only.</summary>
    [JsonPropertyName("maturity_date")]
    public string? MaturityDate { get; set; }
    /// <summary>Cash discounts (Skonto).</summary>
    [JsonPropertyName("cash_discounts")]
    public List<CashDiscount>? CashDiscounts { get; set; }
}

/// <summary>A cash discount (Skonto).</summary>
public class CashDiscount
{
    /// <summary>Days after the invoice date.</summary>
    [JsonPropertyName("days")]
    public int? Days { get; set; }
    /// <summary>Discount in percent.</summary>
    [JsonPropertyName("percent")]
    public decimal? Percent { get; set; }
    /// <summary>Last day of the discount, yyyy-MM-dd.</summary>
    [JsonPropertyName("discount_date")]
    public string? DiscountDate { get; set; }
    /// <summary>Amount the discount applies to, if not the amount due.</summary>
    [JsonPropertyName("base_amount"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? BaseAmount { get; set; }
}

/// <summary>Reference to another document.</summary>
public class InvoiceReference
{
    /// <summary><see cref="DocumentType"/> of a purchase order.</summary>
    public const string Order = "order";
    /// <summary><see cref="DocumentType"/> of a delivery or despatch note.</summary>
    public const string DeliveryNote = "delivery_note";
    /// <summary><see cref="DocumentType"/> of a preceding invoice, e.g. the one a credit note corrects (BG-3).</summary>
    public const string Invoice = "invoice";
    /// <summary><see cref="DocumentType"/> of anything else, see <see cref="RffQualifier"/>.</summary>
    public const string Other = "other";

    /// <summary>Number of the document.</summary>
    [JsonPropertyName("document_id")]
    public string? DocumentId { get; set; }
    /// <summary>
    /// Kind of document: one of the constants of this class. Every other value, for example the type code of an invoice, and
    /// none at all stand for a preceding invoice.
    /// </summary>
    [JsonPropertyName("document_type")]
    public string? DocumentType { get; set; }
    /// <summary>Date of the document, yyyy-MM-dd.</summary>
    [JsonPropertyName("issue_date")]
    public string? IssueDate { get; set; }
    /// <summary>EDIFACT reference qualifier (DE 1153) from the source.</summary>
    [JsonPropertyName("rff_qualifier")]
    public string? RffQualifier { get; set; }

    /// <summary>True for a preceding invoice (BG-3).</summary>
    [JsonIgnore]
    public bool IsInvoice => DocumentType is not (Order or DeliveryNote or Other);
}

/// <summary>Interchange data of an EDIFACT message.</summary>
public class EdifactEnvelope
{
    /// <summary>Sender, usually a GLN (UNB DE 0004).</summary>
    [JsonPropertyName("sender")]
    public string? Sender { get; set; }
    /// <summary>Qualifier of the sender, "14" for GS1.</summary>
    [JsonPropertyName("sender_qualifier")]
    public string? SenderQualifier { get; set; }
    /// <summary>Recipient, usually a GLN (UNB DE 0010).</summary>
    [JsonPropertyName("recipient")]
    public string? Recipient { get; set; }
    /// <summary>Qualifier of the recipient, "14" for GS1.</summary>
    [JsonPropertyName("recipient_qualifier")]
    public string? RecipientQualifier { get; set; }
    /// <summary>Time the interchange was prepared.</summary>
    [JsonPropertyName("prepared_at")]
    public DateTime? PreparedAt { get; set; }
    /// <summary>Interchange reference (UNB DE 0020).</summary>
    [JsonPropertyName("control_reference")]
    public string? ControlReference { get; set; }
    /// <summary>Application reference (UNB DE 0026).</summary>
    [JsonPropertyName("application_reference")]
    public string? ApplicationReference { get; set; }
    /// <summary>Message reference (UNH DE 0062).</summary>
    [JsonPropertyName("message_reference")]
    public string? MessageReference { get; set; }
}

/// <summary>Cash register data from DSFinV-K.</summary>
public class CashRegisterData
{
    /// <summary>Cash register id (Z_KASSE_ID).</summary>
    [JsonPropertyName("register_id")]
    public string? RegisterId { get; set; }
    /// <summary>Number of the closing (Z_NR).</summary>
    [JsonPropertyName("closing_number")]
    public string? ClosingNumber { get; set; }
    /// <summary>Receipt id (BON_ID).</summary>
    [JsonPropertyName("receipt_id")]
    public string? ReceiptId { get; set; }
    /// <summary>Kind of receipt (BON_TYP), "Beleg" for a sale.</summary>
    [JsonPropertyName("receipt_type")]
    public string? ReceiptType { get; set; }
    /// <summary>Transaction number of the security module (TSE_TANR).</summary>
    [JsonPropertyName("tse_transaction_number")]
    public string? TseTransactionNumber { get; set; }
    /// <summary>Start of the transaction (TSE_TA_START), as recorded.</summary>
    [JsonPropertyName("tse_start")]
    public string? TseStart { get; set; }
    /// <summary>End of the transaction (TSE_TA_ENDE), as recorded.</summary>
    [JsonPropertyName("tse_end")]
    public string? TseEnd { get; set; }
    /// <summary>Signature of the security module (TSE_TA_SIG).</summary>
    [JsonPropertyName("tse_signature")]
    public string? TseSignature { get; set; }
}
