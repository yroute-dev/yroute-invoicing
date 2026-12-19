namespace YRoute.Invoicing;

/// <summary>
/// The invoice every format is read into and written from. Formats are never converted directly into each other.
/// Business term numbers (BT-n) refer to EN 16931.
/// </summary>
public sealed class Invoice
{
    /// <summary>Invoice number (BT-1).</summary>
    public string? Number { get; set; }
    /// <summary>
    /// Document type code from UNTDID 1001 (BT-3), see <see cref="InvoiceTypeCodes"/>. Deliberately without a default:
    /// a silent "380" would turn every credit note into an invoice. An unknown code from a source is kept as it is.
    /// </summary>
    public string? TypeCode { get; set; }
    /// <summary>Issue date (BT-2).</summary>
    public DateOnly? IssueDate { get; set; }
    /// <summary>Delivery date (BT-72).</summary>
    public DateOnly? DeliveryDate { get; set; }
    /// <summary>Start of the invoicing period (BT-73).</summary>
    public DateOnly? PeriodStart { get; set; }
    /// <summary>End of the invoicing period (BT-74).</summary>
    public DateOnly? PeriodEnd { get; set; }
    /// <summary>Currency, ISO 4217 (BT-5).</summary>
    public string? Currency { get; set; }
    /// <summary>Language of the free texts, ISO 639-1.</summary>
    public string? Language { get; set; }
    /// <summary>Free texts (BT-22) with their optional subject code (BT-21).</summary>
    public List<InvoiceNote> Notes { get; set; } = [];
    /// <summary>Buyer reference (BT-10); in Germany the Leitweg-ID of public authorities.</summary>
    public string? BuyerReference { get; set; }
    /// <summary>Purchase order number of the buyer (BT-13).</summary>
    public string? PurchaseOrderReference { get; set; }
    /// <summary>Order number of the seller (BT-14).</summary>
    public string? SalesOrderReference { get; set; }
    /// <summary>Contract number (BT-12).</summary>
    public string? ContractReference { get; set; }
    /// <summary>Project number (BT-11).</summary>
    public string? ProjectReference { get; set; }
    /// <summary>Tender or lot (BT-17).</summary>
    public string? TenderReference { get; set; }
    /// <summary>Seller (BG-4).</summary>
    public Party? Seller { get; set; }
    /// <summary>Buyer (BG-7).</summary>
    public Party? Buyer { get; set; }
    /// <summary>Recipient of the invoice when it differs from the buyer. Not part of EN 16931.</summary>
    public Party? Invoicee { get; set; }
    /// <summary>Party the goods are delivered to (BG-13).</summary>
    public Party? DeliveryParty { get; set; }
    /// <summary>Invoice lines (BG-25).</summary>
    public List<InvoiceLine> Lines { get; set; } = [];
    /// <summary>VAT breakdown (BG-23).</summary>
    public List<TaxSubtotal> Taxes { get; set; } = [];
    /// <summary>Allowances and charges on document level (BG-20, BG-21).</summary>
    public List<AllowanceCharge> AllowancesCharges { get; set; } = [];
    /// <summary>Document totals (BG-22).</summary>
    public InvoiceTotals? Totals { get; set; }
    /// <summary>Payment instructions and terms.</summary>
    public Payment? Payment { get; set; }
    /// <summary>Delivery terms, usually an Incoterms code such as "CIP".</summary>
    public string? DeliveryTerms { get; set; }
    /// <summary>Other documents this invoice refers to.</summary>
    public List<DocumentReference> References { get; set; } = [];
    /// <summary>Specification identifier (BT-24) of the source document.</summary>
    public string? SpecificationId { get; set; }
    /// <summary>Business process (BT-23) of the source document.</summary>
    public string? BusinessProcessId { get; set; }
    /// <summary>EDIFACT interchange data, if the invoice came from or goes to EDIFACT.</summary>
    public EdifactEnvelope? Edifact { get; set; }
    /// <summary>Cash register data, if the invoice came from DSFinV-K.</summary>
    public CashRegisterData? CashRegister { get; set; }
}

/// <summary>A free text of the invoice.</summary>
/// <param name="Text">The text (BT-22).</param>
/// <param name="SubjectCode">What the text is about, UNTDID 4451 (BT-21).</param>
public sealed record InvoiceNote(string Text, string? SubjectCode = null);

/// <summary>Postal address.</summary>
public sealed class Address
{
    /// <summary>Street and house number.</summary>
    public string? Street { get; set; }
    /// <summary>Second address line.</summary>
    public string? Additional { get; set; }
    /// <summary>Postal code.</summary>
    public string? PostalCode { get; set; }
    /// <summary>City.</summary>
    public string? City { get; set; }
    /// <summary>State or region.</summary>
    public string? Region { get; set; }
    /// <summary>Country, ISO 3166-1 alpha-2.</summary>
    public string? CountryCode { get; set; }
}

/// <summary>Seller, buyer or another party.</summary>
public sealed class Party
{
    /// <summary>Legal name (BT-27, BT-44).</summary>
    public string? Name { get; set; }
    /// <summary>Trading name, if different (BT-28, BT-45).</summary>
    public string? TradingName { get; set; }
    /// <summary>Further legal information, e.g. the managing directors (BT-33).</summary>
    public string? Description { get; set; }
    /// <summary>Identifier such as a customer or supplier number (BT-29, BT-46).</summary>
    public string? Id { get; set; }
    /// <summary>Scheme of <see cref="Id"/>; in EDIFACT the code list agency (DE 3055).</summary>
    public string? IdScheme { get; set; }
    /// <summary>Global location number, 13 digits.</summary>
    public string? Gln { get; set; }
    /// <summary>Company register number (BT-30, BT-47).</summary>
    public string? RegistrationId { get; set; }
    /// <summary>ISO 6523 scheme of <see cref="RegistrationId"/>.</summary>
    public string? RegistrationIdScheme { get; set; }
    /// <summary>VAT identifier, e.g. "DE123456789" (BT-31, BT-48).</summary>
    public string? VatId { get; set; }
    /// <summary>Local tax number (BT-32).</summary>
    public string? TaxNumber { get; set; }
    /// <summary>Electronic address, e.g. a Peppol id or an e-mail address (BT-34, BT-49).</summary>
    public string? ElectronicAddress { get; set; }
    /// <summary>Scheme of <see cref="ElectronicAddress"/>, e.g. "EM" for e-mail or "9930" for a German VAT id.</summary>
    public string? ElectronicAddressScheme { get; set; }
    /// <summary>Contact person or department.</summary>
    public string? ContactName { get; set; }
    /// <summary>Phone number of the contact.</summary>
    public string? ContactPhone { get; set; }
    /// <summary>E-mail address of the contact.</summary>
    public string? ContactEmail { get; set; }
    /// <summary>Postal address.</summary>
    public Address? Address { get; set; }
}

/// <summary>One invoice line.</summary>
public sealed class InvoiceLine
{
    /// <summary>Line number (BT-126).</summary>
    public string? Id { get; set; }
    /// <summary>Item name (BT-153).</summary>
    public string? Name { get; set; }
    /// <summary>Item description (BT-154).</summary>
    public string? Description { get; set; }
    /// <summary>Note on the line (BT-127).</summary>
    public string? Note { get; set; }
    /// <summary>Invoiced quantity (BT-129).</summary>
    public decimal? Quantity { get; set; }
    /// <summary>Delivered quantity, where it differs (EDIFACT QTY+46).</summary>
    public decimal? DeliveredQuantity { get; set; }
    /// <summary>Unit, UN/ECE recommendation 20 (BT-130). Common names such as "Stk" are translated when writing.</summary>
    public string? Unit { get; set; }
    /// <summary>Net price per <see cref="PriceBaseQuantity"/> (BT-146).</summary>
    public decimal? UnitPrice { get; set; }
    /// <summary>Quantity the price is for, 1 if empty (BT-149).</summary>
    public decimal? PriceBaseQuantity { get; set; }
    /// <summary>Net amount of the line (BT-131).</summary>
    public decimal? NetAmount { get; set; }
    /// <summary>Allowances and charges on the line (BG-27, BG-28).</summary>
    public List<AllowanceCharge> AllowancesCharges { get; set; } = [];
    /// <summary>VAT category, UNTDID 5305 (BT-151), see <see cref="TaxCategories"/>.</summary>
    public string? TaxCategory { get; set; }
    /// <summary>VAT rate in percent (BT-152).</summary>
    public decimal? TaxRate { get; set; }
    /// <summary>VAT amount of the line. Not part of EN 16931, used by EDIFACT.</summary>
    public decimal? TaxAmount { get; set; }
    /// <summary>GTIN / EAN of the item (BT-157).</summary>
    public string? Gtin { get; set; }
    /// <summary>Article number of the seller (BT-155).</summary>
    public string? SellerItemId { get; set; }
    /// <summary>Article number of the buyer (BT-156).</summary>
    public string? BuyerItemId { get; set; }
    /// <summary>Line of the purchase order (BT-132).</summary>
    public string? OrderLineReference { get; set; }
    /// <summary>Identifier of the invoiced object, e.g. a meter (BT-128).</summary>
    public string? ObjectId { get; set; }
    /// <summary>Cost centre of the buyer (BT-133).</summary>
    public string? AccountingReference { get; set; }
    /// <summary>Start of the line period (BT-134).</summary>
    public DateOnly? PeriodStart { get; set; }
    /// <summary>End of the line period (BT-135).</summary>
    public DateOnly? PeriodEnd { get; set; }
    /// <summary>Orders and delivery notes of the line (EDIFACT).</summary>
    public List<DocumentReference> References { get; set; } = [];
}

/// <summary>An allowance or a charge on document or line level.</summary>
public sealed class AllowanceCharge
{
    /// <summary>True for a charge, false for an allowance.</summary>
    public bool IsCharge { get; set; }
    /// <summary>Amount without VAT, always positive.</summary>
    public decimal? Amount { get; set; }
    /// <summary>Percentage, if calculated from one.</summary>
    public decimal? Percent { get; set; }
    /// <summary>Amount the percentage applies to.</summary>
    public decimal? BaseAmount { get; set; }
    /// <summary>Reason as text.</summary>
    public string? Reason { get; set; }
    /// <summary>Reason as code (UNTDID 5189 for allowances, 7161 for charges).</summary>
    public string? ReasonCode { get; set; }
    /// <summary>VAT category (document level only).</summary>
    public string? TaxCategory { get; set; }
    /// <summary>VAT rate in percent (document level only).</summary>
    public decimal? TaxRate { get; set; }
}

/// <summary>One group of the VAT breakdown.</summary>
public sealed class TaxSubtotal
{
    /// <summary>VAT category, UNTDID 5305 (BT-118), see <see cref="TaxCategories"/>.</summary>
    public string? Category { get; set; }
    /// <summary>VAT rate in percent (BT-119).</summary>
    public decimal? Rate { get; set; }
    /// <summary>Net amount the rate applies to (BT-116).</summary>
    public decimal? TaxableAmount { get; set; }
    /// <summary>VAT amount (BT-117).</summary>
    public decimal? TaxAmount { get; set; }
    /// <summary>Why no VAT is charged, as text (BT-120).</summary>
    public string? ExemptionReason { get; set; }
    /// <summary>Why no VAT is charged, as VATEX code (BT-121).</summary>
    public string? ExemptionReasonCode { get; set; }
}

/// <summary>Document totals.</summary>
public sealed class InvoiceTotals
{
    /// <summary>Sum of the line net amounts (BT-106).</summary>
    public decimal? LineTotal { get; set; }
    /// <summary>Sum of the document allowances (BT-107).</summary>
    public decimal? AllowanceTotal { get; set; }
    /// <summary>Sum of the document charges (BT-108).</summary>
    public decimal? ChargeTotal { get; set; }
    /// <summary>Total without VAT (BT-109).</summary>
    public decimal? NetTotal { get; set; }
    /// <summary>Total VAT (BT-110).</summary>
    public decimal? TaxTotal { get; set; }
    /// <summary>Total with VAT (BT-112).</summary>
    public decimal? GrossTotal { get; set; }
    /// <summary>Amount already paid (BT-113).</summary>
    public decimal? Prepaid { get; set; }
    /// <summary>Rounding (BT-114).</summary>
    public decimal? Rounding { get; set; }
    /// <summary>Amount due (BT-115).</summary>
    public decimal? Payable { get; set; }
}

/// <summary>Payment instructions and terms.</summary>
public sealed class Payment
{
    /// <summary>Payment means, UNTDID 4461 (BT-81), e.g. "58" for a SEPA credit transfer.</summary>
    public string? MeansCode { get; set; }
    /// <summary>Payment means as text (BT-82).</summary>
    public string? MeansText { get; set; }
    /// <summary>Remittance information (BT-83).</summary>
    public string? Reference { get; set; }
    /// <summary>IBAN to pay to (BT-84).</summary>
    public string? Iban { get; set; }
    /// <summary>BIC (BT-86).</summary>
    public string? Bic { get; set; }
    /// <summary>Account holder (BT-85).</summary>
    public string? AccountName { get; set; }
    /// <summary>Name of the bank. Not part of EN 16931.</summary>
    public string? BankName { get; set; }
    /// <summary>Mandate reference of a direct debit (BT-89).</summary>
    public string? MandateReference { get; set; }
    /// <summary>Creditor identifier of the seller for direct debits (BT-90).</summary>
    public string? CreditorId { get; set; }
    /// <summary>IBAN of the buyer that a direct debit is taken from (BT-91).</summary>
    public string? DebitedIban { get; set; }
    /// <summary>The last digits of the payment card (BT-87). Never the full number.</summary>
    public string? CardNumber { get; set; }
    /// <summary>Holder of the payment card (BT-88).</summary>
    public string? CardHolder { get; set; }
    /// <summary>Payment terms as text (BT-20).</summary>
    public string? Terms { get; set; }
    /// <summary>Due date (BT-9).</summary>
    public DateOnly? DueDate { get; set; }
    /// <summary>Value date (Valuta) from which the terms count. EDIFACT only.</summary>
    public DateOnly? ValueDate { get; set; }
    /// <summary>Cash discounts (Skonto).</summary>
    public List<CashDiscount> CashDiscounts { get; set; } = [];
}

/// <summary>A cash discount (Skonto).</summary>
public sealed class CashDiscount
{
    /// <summary>Discount in percent.</summary>
    public decimal? Percent { get; set; }
    /// <summary>Days after the invoice date.</summary>
    public int? Days { get; set; }
    /// <summary>Last day of the discount.</summary>
    public DateOnly? Until { get; set; }
    /// <summary>Amount the discount applies to, if not the amount due.</summary>
    public decimal? BaseAmount { get; set; }
}

/// <summary>What a <see cref="DocumentReference"/> points to.</summary>
public enum ReferenceKind
{
    /// <summary>Anything else, see <see cref="DocumentReference.Qualifier"/>.</summary>
    Other,
    /// <summary>Purchase order.</summary>
    Order,
    /// <summary>Delivery or despatch note.</summary>
    DeliveryNote,
    /// <summary>Preceding invoice, e.g. the one a credit note corrects (BG-3).</summary>
    Invoice,
}

/// <summary>Reference to another document.</summary>
public sealed class DocumentReference
{
    /// <summary>Kind of document.</summary>
    public ReferenceKind Kind { get; set; }
    /// <summary>Number of the document.</summary>
    public string? Id { get; set; }
    /// <summary>Date of the document.</summary>
    public DateOnly? Date { get; set; }
    /// <summary>EDIFACT reference qualifier (DE 1153) from the source.</summary>
    public string? Qualifier { get; set; }
}

/// <summary>Interchange data of an EDIFACT message.</summary>
public sealed class EdifactEnvelope
{
    /// <summary>Sender, usually a GLN (UNB DE 0004).</summary>
    public string? Sender { get; set; }
    /// <summary>Qualifier of the sender, "14" for GS1.</summary>
    public string? SenderQualifier { get; set; }
    /// <summary>Recipient, usually a GLN (UNB DE 0010).</summary>
    public string? Recipient { get; set; }
    /// <summary>Qualifier of the recipient, "14" for GS1.</summary>
    public string? RecipientQualifier { get; set; }
    /// <summary>Time the interchange was prepared.</summary>
    public DateTime? PreparedAt { get; set; }
    /// <summary>Interchange reference (UNB DE 0020).</summary>
    public string? ControlReference { get; set; }
    /// <summary>Application reference (UNB DE 0026).</summary>
    public string? ApplicationReference { get; set; }
    /// <summary>Message reference (UNH DE 0062).</summary>
    public string? MessageReference { get; set; }
}

/// <summary>Cash register data from DSFinV-K.</summary>
public sealed class CashRegisterData
{
    /// <summary>Cash register id (Z_KASSE_ID).</summary>
    public string? RegisterId { get; set; }
    /// <summary>Number of the closing (Z_NR).</summary>
    public string? ClosingNumber { get; set; }
    /// <summary>Receipt id (BON_ID).</summary>
    public string? ReceiptId { get; set; }
    /// <summary>Kind of receipt (BON_TYP), "Beleg" for a sale.</summary>
    public string? ReceiptType { get; set; }
    /// <summary>Transaction number of the security module (TSE_TANR).</summary>
    public string? TseTransactionNumber { get; set; }
    /// <summary>Start of the transaction (TSE_TA_START), as recorded.</summary>
    public string? TseStart { get; set; }
    /// <summary>End of the transaction (TSE_TA_ENDE), as recorded.</summary>
    public string? TseEnd { get; set; }
    /// <summary>Signature of the security module (TSE_TA_SIG).</summary>
    public string? TseSignature { get; set; }
}
