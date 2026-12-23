using System.Text.RegularExpressions;

namespace Platform.Guardrail.Detectors;

/// <summary>
/// <c>payment-card</c>: primary account numbers (13–19 digits, known issuer prefixes, Luhn-valid), magnetic-stripe
/// track data, and card security codes stated next to their label.
/// </summary>
public sealed class PaymentCardDetector : PatternDetector
{
    /// <inheritdoc />
    public override string Pack => "payment-card";

    /// <inheritdoc />
    protected override IReadOnlyList<PatternRule> Rules { get; } =
    [
        new("pan", Compile(@"(?<!\d)(?<value>(?:\d[ -]?){12,18}\d)(?!\d)"), (_, value) => IsPan(Digits(value))),
        new("track-data", Compile(@"%B\d{13,19}\^[^^\r\n]{2,26}\^\d{4}|;\d{13,19}=\d{4}\d*\??")),
        new("card-security-code", Compile(@"\b(?:CVV2?|CVC2?|CID|CSC|card verification|security code)\b\W{0,3}(?<value>\d{3,4})\b", ignoreCase: true)),
    ];

    /// <summary>
    /// Returns whether digits form a plausible card number: length, issuer prefix, not a single repeated digit, Luhn-valid.
    /// </summary>
    private static bool IsPan(string digits) =>
        digits.Length is >= 13 and <= 19
        && digits[0] is '2' or '3' or '4' or '5' or '6'
        && digits.Distinct().Count() > 1
        && Checksums.Luhn(digits);
}

/// <summary>
/// <c>financial-account</c>: ABA routing numbers (labelled, checksum-valid), IBANs (mod-97 valid), SWIFT/BIC codes and
/// bank account numbers stated next to their label.
/// </summary>
public sealed class FinancialAccountDetector : PatternDetector
{
    /// <inheritdoc />
    public override string Pack => "financial-account";

    /// <inheritdoc />
    protected override IReadOnlyList<PatternRule> Rules { get; } =
    [
        new("routing-number", Compile(@"\b(?:routing|ABA|RTN|transit)(?:\s*(?:number|no\.?|#))?\W{0,3}(?<value>\d{9})\b", ignoreCase: true), (_, v) => Checksums.AbaRouting(v)),
        new("iban", Compile(@"\b(?<value>[A-Z]{2}\d{2}(?: ?[A-Z0-9]{4}){2,7}(?: ?[A-Z0-9]{1,3})?)\b"), (_, v) => Checksums.Iban(v.Replace(" ", string.Empty, StringComparison.Ordinal))),
        new("swift-bic", Compile(@"\b(?i:SWIFT|BIC)(?i:\s*code)?\W{0,3}(?<value>[A-Z]{6}[A-Z0-9]{2}(?:[A-Z0-9]{3})?)\b")),
        new("account-number", Compile(@"\b(?:account|acct)(?:\s*(?:number|no\.?|#))?\W{0,3}(?<value>\d{6,17})\b", ignoreCase: true)),
    ];
}

/// <summary>
/// <c>health-record</c>: medical record and member numbers (labelled), ICD-10 diagnosis codes (dotted, or labelled),
/// NDC drug codes (hyphenated, or labelled) and dates of birth (labelled).
/// </summary>
public sealed class HealthRecordDetector : PatternDetector
{
    /// <inheritdoc />
    public override string Pack => "health-record";

    /// <inheritdoc />
    protected override IReadOnlyList<PatternRule> Rules { get; } =
    [
        new("medical-record-number", Compile(@"\b(?:MRN|medical record(?:\s*(?:number|no\.?|#))?)\W{0,3}(?<value>[A-Z0-9-]{6,12})\b", ignoreCase: true), (_, v) => v.Any(char.IsAsciiDigit)),
        new("member-id", Compile(@"\b(?:member|subscriber|beneficiary)\s*(?:id|number|no\.?|#)\W{0,3}(?<value>[A-Z0-9-]{6,15})\b", ignoreCase: true), (_, v) => v.Any(char.IsAsciiDigit)),
        new("diagnosis-code", Compile(@"\b(?<value>[A-TV-Z][0-9][0-9AB]\.[0-9A-TV-Z]{1,4})\b|\b(?i:ICD-?10(?:-CM)?|diagnosis(?: code)?|dx)\W{0,3}(?<value>[A-TV-Z][0-9][0-9AB][0-9A-TV-Z]{0,4})\b")),
        new("drug-code", Compile(@"\b(?<value>\d{4}-\d{4}-\d{2}|\d{5}-\d{3}-\d{2}|\d{5}-\d{4}-\d)\b|\bNDC\W{0,3}(?<value>\d{10,11})\b", ignoreCase: true)),
        new("date-of-birth", Compile(@"\b(?:DOB|D\.O\.B\.|date of birth|birth ?date|born(?: on)?)\W{0,3}(?<value>\d{1,2}[/-]\d{1,2}[/-]\d{2,4}|\d{4}-\d{2}-\d{2}|[A-Z][a-z]+ \d{1,2},? \d{4})", ignoreCase: true)),
    ];
}

/// <summary>
/// <c>common-pii</c>: US social security numbers (structurally valid; unformatted only when labelled), e-mail addresses
/// and phone numbers (NANP with separators, or E.164).
/// </summary>
public sealed class CommonPiiDetector : PatternDetector
{
    /// <inheritdoc />
    public override string Pack => "common-pii";

    /// <inheritdoc />
    protected override IReadOnlyList<PatternRule> Rules { get; } =
    [
        new("ssn", Compile(@"(?<!\d)(?<value>(?<a>\d{3})[- ](?<g>\d{2})[- ](?<s>\d{4}))(?!\d)|\b(?i:SSN|social security(?: number| no\.?)?)\W{0,3}(?<value>(?<a>\d{3})(?<g>\d{2})(?<s>\d{4}))\b"), ValidSsn),
        new("email", Compile(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,24}\b")),
        new("phone", Compile(@"(?<![\d+])(?:\+?1[ .-]?)?(?:\(\d{3}\) ?|\d{3}[ .-])\d{3}[ .-]\d{4}(?!\d)|(?<![\w+])\+[1-9]\d{7,14}(?!\d)")),
    ];

    /// <summary>
    /// Validates SSN structure using the named area/group/serial groups.
    /// </summary>
    private static bool ValidSsn(Match match, string value) =>
        Checksums.Ssn(match.Groups["a"].Value, match.Groups["g"].Value, match.Groups["s"].Value);
}

/// <summary>
/// <c>government-id</c>: passport and driver's licence numbers (labelled), US taxpayer identifiers other than the SSN
/// (ITIN and EIN, labelled and structurally valid), classification banners and portion markings (<c>SECRET//…</c>,
/// <c>(S//NF)</c>), and control markings (<c>CUI</c>, <c>NOFORN</c>, <c>FOUO</c> and similar). Markings are matched in
/// upper case only, as they are written.
/// </summary>
public sealed class GovernmentIdDetector : PatternDetector
{
    /// <summary>A classification level opening a banner (<c>SECRET//</c>) or portion marking (<c>(S//</c>).</summary>
    private const string ClassificationPrefix = @"(?:\b(?:TOP SECRET|SECRET|CONFIDENTIAL)|\((?:TS|S|C))//";

    /// <summary>The marking text after <c>//</c>: upper-case words separated by single spaces, ending at a word boundary.</summary>
    private const string MarkingTail = @"[A-Z0-9][A-Z0-9,/-]*(?: [A-Z0-9][A-Z0-9,/-]*)*\b";

    /// <inheritdoc />
    public override string Pack => "government-id";

    /// <inheritdoc />
    protected override IReadOnlyList<PatternRule> Rules { get; } =
    [
        new("passport-number", Compile(@"\bpassport(?:\s*(?:number|num|no\.?|#))?\W{0,3}(?<value>[A-Z0-9]{6,9})\b", ignoreCase: true), (_, v) => v.Any(char.IsAsciiDigit)),
        new("driver-license-number", Compile(@"\b(?:driv(?:er['’]?s?|ing)\s*licen[cs]e|DLN?(?=[\s:#]))(?:\s*(?:number|num|no\.?|#))?\W{0,3}(?<value>[A-Z0-9-]{5,20})\b", ignoreCase: true), (_, v) => Digits(v).Length >= 4),
        new("itin", Compile(@"\b(?:ITIN|individual taxpayer identification number)\W{0,3}(?<value>\d{3}[- ]?\d{2}[- ]?\d{4})\b", ignoreCase: true), (_, v) => Checksums.Itin(Digits(v))),
        new("ein", Compile(@"\b(?:F?EIN|employer identification number|federal tax id(?:entification number)?)(?:\s*(?:number|no\.?|#))?\W{0,3}(?<value>\d{2}-?\d{7})\b", ignoreCase: true), (_, v) => Checksums.Ein(Digits(v))),
        new("classification-marking", Compile(ClassificationPrefix + MarkingTail + @"\)?")),

        // Controls inside a classified marking (SECRET//NOFORN) are part of that finding, not a second one.
        new("control-marking", Compile(@"(?<!" + ClassificationPrefix + @"[A-Z0-9 ,/-]*)(?:\bCUI(?://" + MarkingTail + @")?\b|\b(?:NOFORN|ORCON|IMCON|PROPIN|RELIDO|FOUO)\b)")),
    ];
}

/// <summary>
/// A pack defined in configuration (<c>Inspection:CustomPacks</c>): named regexes, each reporting a finding kind that
/// profiles map to data classes.
/// </summary>
/// <param name="pack">Pack id.</param>
/// <param name="rules">Kind and pattern pairs.</param>
public sealed class ConfiguredPatternDetector(string pack, IEnumerable<(string Kind, string Pattern)> rules) : PatternDetector
{
    /// <inheritdoc />
    public override string Pack => pack;

    /// <inheritdoc />
    protected override IReadOnlyList<PatternRule> Rules { get; } = rules.Select(r => new PatternRule(r.Kind, Compile(r.Pattern))).ToList();
}
