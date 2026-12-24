using Gateway.Inspection;
using Gateway.Inspection.Claims;
using Microsoft.Extensions.Options;
using Platform.Guardrail.Detectors;
using Platform.Identity;

namespace Gateway.UnitTests.Inspection;

/// <summary>
/// Token claim screening (token-claim-screening): sensitive identifiers from any industry (payment, banking, health, national ID) are
/// found through the claim name's context, while the claims an ordinary workforce or workload token carries pass.
/// </summary>
public sealed class TokenClaimScreenTests
{
    /// <summary>Claims of a typical Entra workforce token, none of which is sensitive.</summary>
    private static readonly Dictionary<string, object> OrdinaryClaims = new()
    {
        ["aud"] = "api://mcp-gateway",
        ["iss"] = "https://login.microsoftonline.com/00000000-0000-0000-0000-000000000000/v2.0",
        ["iat"] = "1762300000",
        ["exp"] = "1762303600",
        ["aio"] = "E2RgYJgL3Pn8vF7a9+Ub1lMXq2zAA=",
        ["oid"] = "8f1c2a3b-4d5e-4f60-9a7b-1c2d3e4f5a6b",
        ["tid"] = "00000000-0000-0000-0000-000000000000",
        ["uti"] = "AbC12dEfGh34IjKlMn56Op",
        ["ver"] = "2.0",
        ["name"] = "Pat Doe",
        ["preferred_username"] = "pat.doe@example.com",
        ["roles"] = new[] { "Mcp.Invoke", "Claims.Read" },
        ["persona"] = "pharmacy_user",
    };

    /// <summary>An ordinary token passes.</summary>
    [Fact]
    public void OrdinaryClaims_Pass() => Assert.Empty(Screen().Screen(Identity(OrdinaryClaims)));

    /// <summary>A sensitive identifier in a claim is reported by claim name, whatever the industry or naming style.</summary>
    /// <param name="claim">Claim name.</param>
    /// <param name="value">Claim value.</param>
    [Theory]
    [InlineData("card", "4111 1111 1111 1111")]
    [InlineData("account_number", "12345678901")]
    [InlineData("routingNumber", "021000021")]
    [InlineData("ssn", "123-45-6789")]
    [InlineData("member_id", "M12345678")]
    [InlineData("memberId", "M12345678")]
    [InlineData("custom:subscriber-number", "88812345")]
    [InlineData("mrn", "AB123456")]
    [InlineData("dx", "E11.9")]
    [InlineData("passport_number", "X12345678")]
    [InlineData("driversLicense", "D1234567")]
    [InlineData("itin", "912-70-1234")]
    [InlineData("classification", "SECRET//NOFORN")]
    [InlineData("marking", "CUI")]
    public void SensitiveClaim_IsReportedByName(string claim, string value)
    {
        var claims = new Dictionary<string, object>(OrdinaryClaims) { [claim] = value };

        Assert.Equal([claim], Screen().Screen(Identity(claims)));
    }

    /// <summary>Multi-valued claims are screened element by element.</summary>
    [Fact]
    public void MultiValuedClaim_IsScreened() =>
        Assert.Equal(["member_ids"], Screen().Screen(Identity(new Dictionary<string, object> { ["member_ids"] = new[] { "none", "member id M12345678" } })));

    /// <summary>Extra packs and ignored findings are configurable; screening can be disabled.</summary>
    [Fact]
    public void Packs_IgnoredFindings_AndDisable_AreConfigurable()
    {
        var claims = new Dictionary<string, object>(OrdinaryClaims) { ["email"] = "pat@example.com", ["ssn"] = "123-45-6789" };

        Assert.Equal(["ssn"], Screen().Screen(Identity(claims)));
        Assert.Equal(["email", "preferred_username", "ssn"], Screen(o => o.IgnoredFindings = ["phone"]).Screen(Identity(claims)));
        Assert.Empty(Screen(o => o.Packs = ["health-record"]).Screen(Identity(claims)));
        Assert.Empty(Screen(o => o.Enabled = false).Screen(Identity(claims)));
    }

    /// <summary>An unknown pack fails at construction rather than silently screening nothing.</summary>
    [Fact]
    public void UnknownPack_Fails() => Assert.Throws<InvalidOperationException>(() => Screen(o => o.Packs = ["no-such-pack"]));

    /// <summary>
    /// Builds a screen with optional token claim settings.
    /// </summary>
    private static DetectorTokenClaimScreen Screen(Action<TokenClaimOptions>? configure = null)
    {
        var options = new InspectionOptions();
        configure?.Invoke(options.TokenClaims);
        var wrapped = Options.Create(options);
        return new DetectorTokenClaimScreen(wrapped.Value.DetectorCatalog(), wrapped);
    }

    /// <summary>
    /// Builds a subject identity with the given claims.
    /// </summary>
    private static ValidatedIdentity Identity(IReadOnlyDictionary<string, object> claims) =>
        new("p", TokenRole.Subject, "s", "https://issuer.test", claims, DateTimeOffset.UtcNow.AddMinutes(5), null);
}
