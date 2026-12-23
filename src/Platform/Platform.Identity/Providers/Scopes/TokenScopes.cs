namespace Platform.Identity.Providers.Scopes;

/// <summary>
/// Reads the scopes a validated token carries from its flattened claims. Scope claims may be space-delimited strings
/// (<c>scp</c>, <c>scope</c>) or multi-valued (<c>roles</c>); both forms are accepted.
/// </summary>
public static class TokenScopes
{
    /// <summary>
    /// Collects the scopes from the named claims.
    /// </summary>
    /// <param name="claims">Flattened claims (multi-valued claims as arrays).</param>
    /// <param name="scopeClaims">Claims that carry scopes.</param>
    /// <returns>The distinct scopes (ordinal, case-sensitive).</returns>
    public static IReadOnlySet<string> Read(IReadOnlyDictionary<string, object> claims, IEnumerable<string> scopeClaims)
    {
        var scopes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var claim in scopeClaims)
        {
            if (!claims.TryGetValue(claim, out var value)) continue;
            foreach (var text in Values(value))
            {
                scopes.UnionWith(text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
        }

        return scopes;
    }

    /// <summary>
    /// Returns a claim value as strings (a single value or the elements of a multi-valued claim).
    /// </summary>
    private static IEnumerable<string> Values(object value) => value switch
    {
        string single => [single],
        IEnumerable<string> many => many,
        _ => [value.ToString() ?? string.Empty],
    };
}
