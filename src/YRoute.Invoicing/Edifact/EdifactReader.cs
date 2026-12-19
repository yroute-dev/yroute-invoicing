using System.Globalization;
using YRoute.Invoicing.Internal;

namespace YRoute.Invoicing.Edifact;

/// <summary>Reads INVOIC messages (D.96A, also D.01B) from segments, whichever notation they came from.</summary>
internal static class EdifactReader
{
    public static IReadOnlyList<Invoice> Read(IReadOnlyList<Segment> segments)
    {
        var invoices = new List<Invoice>();
        Segment? interchange = null;
        for (var i = 0; i < segments.Count; i++)
        {
            if (segments[i].Tag == "UNB") interchange = segments[i];
            if (segments[i].Tag != "UNH") continue;
            if (segments[i][1, 0] != "INVOIC")
                throw new InvoiceFormatException($"The EDIFACT message is {segments[i][1, 0] ?? "of unknown type"}, not INVOIC.");
            var message = segments.Skip(i).TakeWhile((s, n) => n == 0 || s.Tag is not ("UNH" or "UNT" or "UNZ")).ToList();
            invoices.Add(new MessageReader(interchange, segments[i]).Read(message));
        }
        return invoices.Count > 0 ? invoices : throw new InvoiceFormatException("The EDIFACT file holds no INVOIC message.");
    }

    private sealed class MessageReader
    {
        private readonly Invoice _invoice = new() { InvoiceType = null, LineItems = [], TaxSummaries = [] };
        private readonly InvoiceTotals _totals = new();
        private readonly BankAccount _account = new();
        private readonly PaymentTerms _paymentTerms = new();
        private readonly Dictionary<string, decimal> _summary = [];

        // What the following segments belong to.
        private Party? _party;
        private bool _hasContact;
        private bool _isSeller;
        private InvoiceReference? _reference;
        private string? _terms;
        private CashDiscount? _discount;
        private AllowanceOrCharge? _allowance;
        private LineItem? _line;
        private bool _inLineTax;
        private bool _inSummary;
        private TaxSummary? _tax;

        public MessageReader(Segment? unb, Segment unh) => _invoice.Edifact = new EdifactEnvelope
        {
            Sender = unb?[1, 0],
            SenderQualifier = unb?[1, 1],
            Recipient = unb?[2, 0],
            RecipientQualifier = unb?[2, 1],
            // Gateways write the time as a number, without its leading zeros.
            PreparedAt = DateTime.TryParseExact($"{unb?[3, 0]}{unb?[3, 1]?.PadLeft(4, '0')}", ["yyMMddHHmm", "yyyyMMddHHmm"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null,
            ControlReference = unb?[4],
            ApplicationReference = unb?[6],
            MessageReference = unh[0],
        };

        public Invoice Read(IReadOnlyList<Segment> message)
        {
            foreach (var s in message) ReadSegment(s);
            Finish();
            return _invoice;
        }

        private void ReadSegment(Segment s)
        {
            switch (s.Tag)
            {
                case "BGM":
                    _invoice.InvoiceType = s[0];
                    _invoice.InvoiceNumber = s[1];
                    break;
                case "DTM": ReadDate(s[0, 0], Text.Iso(s[0, 1])); break;
                case "FTX": ReadText(s); break;
                case "RFF": ReadReference(s[0, 0], s[0, 1]); break;
                case "NAD": ReadParty(s); break;
                case "FII" when _isSeller && s[0] is "BK" or "BF" or "BE":
                    (_account.Iban, _account.AccountName) = (s[1, 0], s[1, 1]);
                    (_account.Bic, _account.BankName) = (s[2, 0], s[2, 6]);
                    break;
                case "CTA" when _party is not null:
                    _hasContact = s[1, 1] is not null || s[1, 0] is not null;
                    _party.ContactName ??= s[1, 1] ?? s[1, 0];
                    break;
                case "COM" when _party is not null: ReadCommunication(s[0, 0], s[0, 1]); break;
                case "CUX" when s[0, 0] == "2" || _invoice.CurrencyCode is null: _invoice.CurrencyCode = s[0, 1]; break;
                case "PAT":
                    (_party, _allowance, _reference) = (null, null, null);
                    _terms = s[0];
                    _discount = null;
                    if (_terms != "22") break;
                    _discount = new CashDiscount { Days = s[2, 2] is "D" && int.TryParse(s[2, 3], CultureInfo.InvariantCulture, out var d) ? d : null };
                    (_paymentTerms.CashDiscounts ??= []).Add(_discount);
                    break;
                case "TOD": _invoice.DeliveryTerms = s[2, 0]; break;
                case "ALC":
                    (_discount, _inLineTax) = (null, false);
                    _allowance = new AllowanceOrCharge { Type = s[0] == "C" ? AllowanceOrCharge.Charge : AllowanceOrCharge.Allowance, Qualifier = s[4, 0] ?? s[1, 1], Reason = s[4, 3] };
                    if (_line is not null) (_line.AllowancesAndCharges ??= []).Add(_allowance);
                    else (_invoice.AllowancesAndCharges ??= []).Add(_allowance);
                    break;
                case "PCD":
                    if (_allowance is not null) _allowance.Percent = Text.Decimal(s[0, 1]);
                    else if (_discount is not null) _discount.Percent = Text.Decimal(s[0, 1]);
                    break;
                case "MOA": ReadAmount(s[0, 0], Text.Decimal(s[0, 1])); break;
                case "TAX": ReadTax(s); break;
                case "LIN": ReadLine(s); break;
                case "PIA" when _line is not null:
                    for (var i = 1; i < s.Elements.Count; i++) ReadItemId(s[i, 0], s[i, 1], isMain: false);
                    break;
                case "IMD" when _line is not null:
                    _line.Name += s.Raw(2, 3) + s.Raw(2, 4); // trimmed at the end: the cut may be at a space
                    break;
                case "QTY" when _line is not null:
                    if (s[0, 0] == "46") _line.DeliveredQuantity = Text.Decimal(s[0, 1]);
                    else if (s[0, 0] == "47" || _line.Quantity is null) _line.Quantity = Text.Decimal(s[0, 1]);
                    _line.Unit ??= s[0, 2];
                    break;
                case "PRI" when _line is not null && (s[0, 0] == "AAA" || _line.UnitPrice is null):
                    _line.UnitPrice = Text.Decimal(s[0, 1]);
                    _line.PriceBaseQuantity = Text.Decimal(s[0, 4]);
                    break;
                case "UNS":
                    _inSummary = true;
                    (_line, _allowance, _tax, _inLineTax) = (null, null, null, false);
                    break;
            }
        }

        private void ReadDate(string? qualifier, string? date)
        {
            switch (qualifier)
            {
                case "137": _invoice.IssueDate = date; break;
                case "35" when _line is null: _invoice.DeliveryDate = date; break;
                case "171" when _reference is not null: _reference.IssueDate = date; break;
                case "13" when _terms is not null: _paymentTerms.DueDate = date; break;
                case "209" when _terms is not null: _paymentTerms.MaturityDate = date; break;
                case "12" when _discount is not null: _discount.DiscountDate = date; break;
                case "194" when _line is null: _invoice.BillingPeriodStart = date; break;
                case "206" when _line is null: _invoice.BillingPeriodEnd = date; break;
            }
        }

        private void ReadText(Segment s)
        {
            var text = Text.Clean(string.Join(" ", Enumerable.Range(0, 5).Select(i => s[3, i]).OfType<string>()));
            if (text is null) return;
            if (_line is not null) _line.Note = Text.Clean(_line.Note + " " + text);
            // AAI is "general information", the code EDIFACT demands where EN 16931 allows none.
            else _invoice.AddNote(text, s[0] == "AAI" ? null : s[0]);
            _invoice.Language ??= s[4];
        }

        private void ReadReference(string? qualifier, string? id)
        {
            _reference = null;
            if (qualifier is null) return;
            if (_party is not null && _line is null)
            {
                switch (qualifier)
                {
                    case "VA": _party.AddTaxId(TaxRegistration.Vat, id?.Replace(" ", "")); break;
                    case "FC": _party.AddTaxId(TaxRegistration.TaxNumber, id); break;
                    case "XA": _party.RegistrationId ??= id; break;
                    // Internal customer number; more telling than the additional identification (API).
                    case "IT": _party.PartyId = id ?? _party.PartyId; break;
                    case "API": _party.PartyId ??= id; break;
                }
                return;
            }

            if (id is null) return;
            if (_line is null)
            {
                switch (qualifier)
                {
                    case "YC1": _invoice.RoutingId = id; return;
                    case "VN": _invoice.SalesOrderReference = id; return;
                    case "CT": _invoice.ContractReference = id; return;
                    case "AEP": _invoice.ProjectReference = id; return;
                    case "ON": _invoice.PurchaseOrderReference ??= id; break;
                }
            }
            _reference = new InvoiceReference
            {
                DocumentId = id,
                RffQualifier = qualifier,
                DocumentType = qualifier switch
                {
                    "ON" => InvoiceReference.Order,
                    "DQ" or "AAK" => InvoiceReference.DeliveryNote,
                    "IV" or "OI" => InvoiceReference.Invoice,
                    _ => InvoiceReference.Other,
                },
            };
            if (_line is not null) (_line.References ??= []).Add(_reference);
            else (_invoice.References ??= []).Add(_reference);
        }

        private void ReadParty(Segment s)
        {
            if (_line is not null) return;
            (_hasContact, _reference) = (false, null);
            // DE 3055: 9 = GS1, so the id is a GLN. Anything else, e.g. 92, is a number agreed between the partners.
            var isGln = s[1, 2] == "9" || (s[1, 2] is null && s[1, 0] is { Length: 13 } id && id.All(char.IsAsciiDigit));
            _party = new Party
            {
                Gln = isGln ? s[1, 0] : null,
                PartyId = isGln ? null : s[1, 0],
                NadIdQualifier = s[1, 2],
                Name = Join(s, 3) ?? Join(s, 2),
                Address = new[] { s[4, 0], s[5], s[7], s[8] }.All(v => v is null) ? null : new Address
                {
                    Street = s[4, 0], Additional = s[4, 1], City = s[5], State = s[6], PostalCode = s[7], CountryCode = s[8],
                },
            };
            _isSeller = s[0] is "SU" or "SE" or "II";
            if (_isSeller) _invoice.Seller ??= _party;
            else if (s[0] == "BY") _invoice.Buyer ??= _party;
            else if (s[0] == "IV") _invoice.Invoicee ??= _party;
            else if (s[0] == "DP") _invoice.DeliveryParty ??= _party;
        }

        private static string? Join(Segment s, int element) =>
            Text.Clean(string.Join(" ", Enumerable.Range(0, 5).Select(i => s[element, i]).OfType<string>()));

        private void ReadCommunication(string? value, string? kind)
        {
            if (kind == "TE") _party!.ContactPhone ??= value;
            // Without a contact name the address belongs to the company, not to a person.
            else if (kind == "EM" && _hasContact) _party!.ContactEmail ??= value;
            else if (kind == "EM") (_party!.ElectronicAddress, _party.ElectronicAddressScheme) = (value, "EM");
        }

        private void ReadAmount(string? qualifier, decimal? amount)
        {
            if (qualifier is null || amount is null) return;
            if (_allowance is not null && qualifier is "8" or "23" or "204") _allowance!.Amount = Math.Abs(amount.Value);
            else if (_allowance is not null && qualifier == "25") _allowance.BaseAmount = amount;
            else if (_line is not null)
            {
                if (qualifier == "203") _line.NetAmount = amount;
                else if (qualifier == "124" && _inLineTax) (_line.Tax ??= new LineItemTax { Category = "", CategoryExplicit = false }).Amount = amount;
            }
            else if (_tax is not null)
            {
                if (qualifier == "124") _tax.TaxAmount = amount.Value;
                else if (qualifier is "125" or "79") _tax.TaxableAmount = amount.Value;
            }
            else if (_inSummary) _summary[qualifier] = amount.Value;
        }

        private void ReadTax(Segment s)
        {
            (_allowance, _party) = (null, null);
            var rate = Text.Decimal(s[4, 3]);
            // The category is optional in EDIFACT. A VAT rate above zero can only be "S"; zero could mean several things.
            var category = s[5] ?? (rate > 0 ? TaxCategories.Standard : null);
            if (_line is not null)
            {
                _inLineTax = true;
                _line.Tax = ModelAccess.LineTax(category, rate);
                if (_line.Tax is not null) _line.Tax.CategoryExplicit = s[5] is not null;
            }
            else if (_inSummary)
            {
                _tax = new TaxSummary { Rate = rate ?? 0, Category = category ?? "", TaxableAmount = 0, TaxAmount = 0 };
                _invoice.TaxSummaries!.Add(_tax);
            }
        }

        private void ReadLine(Segment s)
        {
            _line = new LineItem { Id = s[0] ?? (_invoice.LineItems!.Count + 1).ToString(CultureInfo.InvariantCulture) };
            (_party, _allowance, _discount, _terms, _reference, _inLineTax) = (null, null, null, null, null, false);
            _invoice.LineItems!.Add(_line);
            ReadItemId(s[2, 0], s[2, 1], isMain: true);
        }

        private void ReadItemId(string? id, string? kind, bool isMain)
        {
            if (id is null) return;
            switch (kind)
            {
                case "SA" or "SNA" or "MF": _line!.ArticleNumber ??= id; break;
                case "BP" or "IN": _line!.BuyerReference ??= id; break;
                case "EN" or "UP" or "SRV" or "GTIN": _line!.Gtin ??= id; break;
                case null when isMain && id.Length is 8 or 12 or 13 or 14 && id.All(char.IsAsciiDigit): _line!.Gtin ??= id; break;
            }
        }

        private void Finish()
        {
            foreach (var line in _invoice.Lines())
            {
                line.Name = Text.Clean(line.Name);
                if (line.NetAmount is null && line.Allowances().Count == 0 && line.Quantity is { } q && line.UnitPrice is { } p)
                    line.NetAmount = Math.Round(q * p / (line.PriceBaseQuantity is null or 0 ? 1 : line.PriceBaseQuantity.Value), 2, MidpointRounding.AwayFromZero);
            }

            decimal? Sum(string q) => _summary.TryGetValue(q, out var v) ? v : null;
            _totals.LineNetTotal = Sum("79");
            _totals.TaxExclusiveAmount = Sum("125");
            _totals.TaxTotal = Sum("124") ?? Sum("176");
            _totals.TaxInclusiveAmount = Sum("86") ?? Sum("77");
            _totals.PrepaidAmount = Sum("113");
            _totals.PayableAmount = Sum("9") ?? (Sum("77") ?? Sum("86")) - (Sum("113") ?? 0);
            ReadAllowanceTotal(Sum("131"));
            if (_summary.Count > 0) _invoice.Totals = _totals;

            // EDIFACT has no tax on header allowances. With a single rate on the invoice there is only one answer.
            if (_invoice.Taxes().Count == 1)
            {
                foreach (var ac in _invoice.Allowances())
                    (ac.TaxCategory, ac.TaxRate) = (Text.Clean(_invoice.Taxes()[0].Category), _invoice.Taxes()[0].KnownRate());
            }
            var hasTerms = _paymentTerms is not { DueDate: null, MaturityDate: null, CashDiscounts: null };
            if (_account.Iban is not null || hasTerms)
                _invoice.Payment = new PaymentInformation { BankAccount = _account.Iban is null ? null : _account, Terms = hasTerms ? _paymentTerms : null };
        }

        /// <summary>
        /// MOA+131 is the balance of charges and allowances. Most senders write allowances as a negative amount, some as a
        /// positive one; the net total shows which.
        /// </summary>
        private void ReadAllowanceTotal(decimal? balance)
        {
            if (balance is not { } b) return;
            if (_totals is { LineNetTotal: { } line, TaxExclusiveAmount: { } net } && b != 0 && line + b != net && line - b == net) b = -b;
            var charges = _invoice.Allowances().Where(a => a.IsCharge).Sum(a => a.Amount ?? 0);
            if (charges > 0) _totals.ChargeTotal = charges;
            else if (b > 0) (_totals.ChargeTotal, charges) = (b, b);
            _totals.AllowanceTotal = charges - b;
        }
    }
}
