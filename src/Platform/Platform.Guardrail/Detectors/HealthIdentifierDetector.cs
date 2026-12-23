namespace Platform.Guardrail.Detectors;

/// <summary>
/// <c>health-identifiers</c> (GR-F01, ADR-0015): US National Provider Identifiers (10 digits starting 1 or 2, valid
/// under Luhn with the <c>80840</c> prefix), and prescription and claim numbers stated next to their label.
/// </summary>
public sealed class HealthIdentifierDetector : PatternDetector
{
    /// <summary>Prefix the NPI check digit is computed over (ISO 7812 issuer for US health).</summary>
    private const string NpiPrefix = "80840";

    /// <inheritdoc />
    public override string Pack => "health-identifiers";

    /// <inheritdoc />
    protected override IReadOnlyList<PatternRule> Rules { get; } =
    [
        new("npi", Compile(@"(?<!\d)(?<value>[12]\d{9})(?!\d)"), (_, v) => IsNpi(v)),
        new("rx-number", Compile(@"\b(?:Rx|prescription)\s*(?:number|num|no\.?|#)\W{0,3}(?<value>[A-Z0-9-]{6,12})\b", ignoreCase: true), (_, v) => v.Any(char.IsAsciiDigit)),
        new("claim-number", Compile(@"\bclaim\s*(?:number|num|no\.?|#|id)\W{0,3}(?<value>[A-Z0-9-]{8,20})\b", ignoreCase: true), (_, v) => v.Any(char.IsAsciiDigit)),
    ];

    /// <summary>
    /// Returns whether ten digits form a valid NPI.
    /// </summary>
    /// <param name="digits">Candidate.</param>
    /// <returns><c>true</c> when the check digit is valid.</returns>
    public static bool IsNpi(string digits) => digits.Length == 10 && Checksums.Luhn((NpiPrefix + digits).AsSpan());
}
