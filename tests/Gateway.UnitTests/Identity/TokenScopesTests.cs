using Platform.Identity.Providers.Scopes;

namespace Gateway.UnitTests.Identity;

/// <summary>
/// Reading token scopes from space-delimited and multi-valued claims (token-scopes).
/// </summary>
public sealed class TokenScopesTests
{
    /// <summary>Space-delimited <c>scp</c>/<c>scope</c> values and multi-valued <c>roles</c> are merged; other claims are ignored.</summary>
    [Fact]
    public void Read_MergesDelimitedAndMultiValuedClaims()
    {
        var claims = new Dictionary<string, object>
        {
            ["scp"] = "a  b",
            ["roles"] = new[] { "C", "a" },
            ["groups"] = new[] { "ignored" },
        };

        var scopes = TokenScopes.Read(claims, ["scp", "scope", "roles"]);

        Assert.Equal(["C", "a", "b"], scopes.Order(StringComparer.Ordinal));
    }

    /// <summary>Scopes are case-sensitive, so <c>mcp.invoke</c> does not satisfy <c>Mcp.Invoke</c>.</summary>
    [Fact]
    public void Read_IsCaseSensitive() =>
        Assert.DoesNotContain("Mcp.Invoke", TokenScopes.Read(new Dictionary<string, object> { ["scp"] = "mcp.invoke" }, ["scp"]));
}
