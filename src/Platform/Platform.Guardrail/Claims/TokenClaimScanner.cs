using System.Text;
using Platform.Guardrail.Detectors;

namespace Platform.Guardrail.Claims;

/// <summary>
/// Finds token claims that carry sensitive data (token-claim-screening). Each claim is scanned as "<c>claim name: value</c>" with the
/// name split into words (<c>member_id</c> becomes <c>member id</c>), so the keyword-anchored detectors see the context
/// the claim name gives a bare value.
/// </summary>
/// <param name="detectors">Detectors to run.</param>
/// <param name="ignoredFindings">Finding kinds that do not count.</param>
public sealed class TokenClaimScanner(IReadOnlyList<ISensitiveDataDetector> detectors, IEnumerable<string> ignoredFindings)
{
    private readonly HashSet<string> _ignored = ignoredFindings.ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Returns the names of claims that carry sensitive data, never their values.
    /// </summary>
    /// <param name="claims">Validated token claims (multi-valued claims as string sequences).</param>
    /// <returns>Claim names, sorted.</returns>
    public IReadOnlyList<string> Scan(IReadOnlyDictionary<string, object> claims) =>
        claims
            .Where(claim => Values(claim.Value).Any(value => Detects($"{Words(claim.Key)}: {value}")))
            .Select(claim => claim.Key)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Returns whether any detector reports a finding that is not ignored.
    /// </summary>
    private bool Detects(string text) =>
        detectors.Any(d => d.Detect(text).Any(span => !_ignored.Contains(span.Kind)));

    /// <summary>
    /// Returns a claim value as strings (a single value or the elements of a multi-valued claim).
    /// </summary>
    private static IEnumerable<string> Values(object value) => value switch
    {
        string single => [single],
        IEnumerable<string> many => many,
        _ => [value.ToString() ?? string.Empty],
    };

    /// <summary>
    /// Splits a claim name into lower-case words at separators and camel-case boundaries (<c>memberId</c> → <c>member id</c>).
    /// </summary>
    private static string Words(string name)
    {
        var words = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (c is '_' or '-' or '.' or ':' or '/')
            {
                words.Append(' ');
                continue;
            }

            if (char.IsUpper(c) && i > 0 && char.IsLower(name[i - 1])) words.Append(' ');
            words.Append(char.ToLowerInvariant(c));
        }

        return words.ToString();
    }
}
