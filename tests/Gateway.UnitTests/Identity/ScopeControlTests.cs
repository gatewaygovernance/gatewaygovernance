using Gateway.Core.Errors;
using Gateway.TestSupport;
using Microsoft.Extensions.Configuration;
using Platform.Controls.Model;
using Platform.Identity;
using Platform.Identity.Providers;
using Platform.Identity.Providers.Scopes;

namespace Gateway.UnitTests.Identity;

/// <summary>
/// token-scopes under the controls file (ADR-0011): a provider must declare scopes unless token-scopes is off for it; audit mode lets
/// a token through with a finding; a provider without scopes fails every enforced check.
/// </summary>
public sealed class ScopeControlTests
{
    /// <summary>A provider without required scopes is refused at startup unless token-scopes is off for it.</summary>
    [Fact]
    public void Factory_RequiresScopes_UnlessOffForProvider()
    {
        var section = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["IdentityProviders:0:Id"] = "saml-idp",
            ["IdentityProviders:0:Type"] = "oidc",
            ["IdentityProviders:0:Issuer"] = "https://issuer.test",
            ["IdentityProviders:0:Audiences:0"] = TestDefaults.Audience,
            ["IdentityProviders:0:Roles:0"] = "Subject",
        }).Build().GetSection(IdentityProviderOptions.SectionName);
        var types = new IdentityProviderTypeRegistry(IdentityProviderTypeRegistry.BuiltIn);
        var notApplicable = TestControls.From(
            "overrides:\n  providers:\n    saml-idp:\n      token-scopes: { mode: off, notApplicable: no scope attribute }",
            PlatformIdentityServiceCollectionExtensions.TokenScopesControl);

        var refused = Assert.Throws<InvalidOperationException>(() => IdentityProviderFactory.Create(section, types, () => new HttpClient(), TimeProvider.System, TestControls.From(string.Empty, PlatformIdentityServiceCollectionExtensions.TokenScopesControl)));
        Assert.Contains("overrides.providers.saml-idp", refused.Message, StringComparison.Ordinal);
        Assert.Single(IdentityProviderFactory.Create(section, types, () => new HttpClient(), TimeProvider.System, notApplicable));
    }

    /// <summary>Enforce refuses a token missing a scope; audit passes it with a finding; off passes it silently.</summary>
    /// <param name="mode">token-scopes mode.</param>
    [Theory]
    [InlineData(ControlMode.Enforce)]
    [InlineData(ControlMode.Audit)]
    [InlineData(ControlMode.Off)]
    public async Task MissingScope_FollowsMode(ControlMode mode)
    {
        var provider = Wrap(["Mcp.Invoke"], mode);

        if (mode == ControlMode.Enforce)
        {
            var rejection = await Assert.ThrowsAsync<IdentityRejection>(() => provider.ValidateTokenAsync("t", Context, CancellationToken.None));
            Assert.Equal(GatewayReasons.ScopeInsufficient, rejection.Reason);
            return;
        }

        var identity = await provider.ValidateTokenAsync("t", Context, CancellationToken.None);
        var expected = mode == ControlMode.Audit ? ["token-scopes:scope_insufficient"] : (string[]?)null;
        Assert.Equal(expected, identity.AuditFindings);
    }

    /// <summary>With no required scopes, an enforced check refuses every token, so an expired exception fails closed.</summary>
    [Fact]
    public async Task NoRequiredScopes_EnforcedCheck_Refuses() =>
        await Assert.ThrowsAsync<IdentityRejection>(() => Wrap([], ControlMode.Enforce).ValidateTokenAsync("t", Context, CancellationToken.None));

    /// <summary>Validation context for a subject token.</summary>
    private static TokenValidationContext Context => new(TokenRole.Subject, "prod");

    /// <summary>
    /// Wraps a provider that accepts any token with a <c>roles: Other</c> claim.
    /// </summary>
    private static ScopeEnforcingIdentityProvider Wrap(List<string> requiredScopes, ControlMode mode) =>
        new(new AcceptingProvider(), new IdentityProviderOptions { Id = "p", RequiredScopes = requiredScopes }, () => mode);

    /// <summary>
    /// A provider that accepts every token.
    /// </summary>
    private sealed class AcceptingProvider : IIdentityProvider
    {
        /// <inheritdoc />
        public string ProviderId => "p";

        /// <inheritdoc />
        public IReadOnlyList<string> Issuers => ["https://issuer.test"];

        /// <inheritdoc />
        public IReadOnlySet<TokenRole> Roles => new HashSet<TokenRole> { TokenRole.Subject };

        /// <inheritdoc />
        public IReadOnlySet<TokenFormat> Formats => new HashSet<TokenFormat> { TokenFormat.Jwt };

        /// <inheritdoc />
        public bool CanHandle(string issuer) => true;

        /// <inheritdoc />
        public Task<ValidatedIdentity> ValidateTokenAsync(string token, TokenValidationContext context, CancellationToken cancellationToken) =>
            Task.FromResult(new ValidatedIdentity("p", context.Role, "u1", "https://issuer.test", new Dictionary<string, object> { ["roles"] = new[] { "Other" } }, DateTimeOffset.UtcNow.AddMinutes(5), null));

        /// <inheritdoc />
        public Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
