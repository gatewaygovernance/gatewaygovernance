using System.Reflection;
using Gateway.TestSupport;
using LlmGateway.Pipeline;
using LlmGateway.Pipeline.Credentials;
using LlmGateway.Pipeline.Errors;
using LlmGateway.Pipeline.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Configuration;
using Platform.Policy;

namespace LlmGateway.UnitTests;

/// <summary>
/// Model routing (contract-authorization), binding validation, virtual key caching, integration settings and the error contract.
/// </summary>
public sealed class RoutingTests
{
    private static readonly IReadOnlySet<string> Adapters = new HashSet<string> { "openai-compatible" };

    /// <summary>Unpinned requests take the first bound allowlisted version; pins must be allowlisted and bound.</summary>
    [Fact]
    public void Router_ResolvesOnlyAllowlistedBoundVersions()
    {
        var router = new ModelRouter(BindingCatalogSource.Fixed(new BindingCatalog([Binding("m", "v2", "eu"), Binding("m", "v2", "us"), Binding("m", "v1", "eu")], Adapters, false)));
        var allowlist = new ModelAllowlist("p", [new AllowedModel("m", "vendor-m", ["v1", "v2"], null)]);

        var (route, unlisted) = router.Resolve("m", allowlist, enforce: true);
        Assert.Equal(("v2", 2, false), (route.Version, route.Bindings.Count, unlisted));
        Assert.Equal("v1", router.Resolve("m@v1", allowlist, enforce: true).Route.Version);
        Assert.Equal(LlmReasons.ModelNotAllowed, Assert.Throws<LlmRejection>(() => router.Resolve("m@v3", allowlist, enforce: true)).Reason);
        Assert.Equal(LlmReasons.ModelNotAllowed, Assert.Throws<LlmRejection>(() => router.Resolve("other", allowlist, enforce: true)).Reason);
        Assert.Equal(LlmReasons.ModelUnbound, Assert.Throws<LlmRejection>(() => router.Resolve("other", allowlist, enforce: false)).Reason);
    }

    /// <summary>In audit, an unlisted but bound model is routed and flagged.</summary>
    [Fact]
    public void Router_InAudit_RoutesUnlistedBoundModels()
    {
        var router = new ModelRouter(BindingCatalogSource.Fixed(new BindingCatalog([Binding("m", "v1", "eu")], Adapters, false)));
        var (route, unlisted) = router.Resolve("m", new ModelAllowlist("p", []), enforce: false);
        Assert.True(unlisted);
        Assert.Null(route.Allowed);
    }

    /// <summary>Insecure, incomplete, path-escaping and duplicate bindings refuse startup.</summary>
    [Fact]
    public void Bindings_AreValidated()
    {
        var insecure = Binding("m", "v1", "eu");
        insecure.Endpoint = "http://models.test/v1";
        var escaping = Binding("m", "v2", "eu");
        escaping.Credential = new BindingCredential { SecretRef = "../etc/passwd" };
        var error = Assert.Throws<InvalidOperationException>(() => new BindingCatalog([insecure, escaping, Binding("m", "v2", "eu"), Binding("m", "v2", "eu")], Adapters, false));

        Assert.Contains("https", error.Message, StringComparison.Ordinal);
        Assert.Contains("secretRef", error.Message, StringComparison.Ordinal);
        Assert.Contains("more than once", error.Message, StringComparison.Ordinal);
        _ = new BindingCatalog([insecure], Adapters, allowInsecure: true);
    }

    /// <summary>Active results are cached up to a minute (never past expiry), inactive ones for ten seconds, by key hash.</summary>
    [Fact]
    public async Task KeyCache_BoundsHowLongResultsAreTrusted()
    {
        var clock = new ManualClock();
        var source = new CountingValidator(new CredentialIntrospection(true, Guid.NewGuid(), "a", "p", "prod", clock.GetUtcNow().AddHours(1)));
        var cache = new CachedVirtualKeyValidator(source, clock);

        await cache.IntrospectAsync("mcpk_a", CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(59));
        await cache.IntrospectAsync("mcpk_a", CancellationToken.None);
        Assert.Equal(1, source.Calls);
        clock.Advance(TimeSpan.FromSeconds(2));
        await cache.IntrospectAsync("mcpk_a", CancellationToken.None);
        Assert.Equal(2, source.Calls);

        source.Result = CredentialIntrospection.Inactive;
        await cache.IntrospectAsync("mcpk_b", CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(11));
        await cache.IntrospectAsync("mcpk_b", CancellationToken.None);
        Assert.Equal(4, source.Calls);
        Assert.StartsWith("sha256:", VirtualKey.Fingerprint("mcpk_a"), StringComparison.Ordinal);
        Assert.DoesNotContain("mcpk_a", VirtualKey.Fingerprint("mcpk_a"), StringComparison.Ordinal);
    }

    /// <summary>Every integration is required, contradictions refuse startup, and memory budgets are refused in production.</summary>
    [Fact]
    public void Integrations_AreExplicit()
    {
        var valid = new LlmIntegrations { Policy = "registry", Credentials = "registry", Guardrail = "library", Budgets = "postgres" };
        valid.Validate("https://registry.test", production: true);

        Assert.Throws<InvalidOperationException>(() => new LlmIntegrations().Validate(null, production: false));
        Assert.Throws<InvalidOperationException>(() => valid.Validate(null, production: true));
        Assert.Throws<InvalidOperationException>(() => new LlmIntegrations { Policy = "registry", Credentials = "registry", Guardrail = "library", Budgets = "memory" }.Validate("https://r", production: true));
        Assert.Throws<InvalidOperationException>(() => new LlmIntegrations { Policy = "file", PolicyFile = "/p", Credentials = "file", CredentialsFile = "/k", Guardrail = "library", Budgets = "postgres" }.Validate("https://r", production: true));
        Assert.Throws<InvalidOperationException>(() => new LlmGatewayOptions { AllowInsecureBackends = true }.Validate());
    }

    /// <summary>Every reason the gateway can send belongs to one of the four published classes.</summary>
    [Fact]
    public void EveryReason_HasAClass()
    {
        var reasons = typeof(LlmReasons).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetValue(null)!).Where(r => r != LlmReasons.InternalError);
        Assert.All(reasons, r => Assert.NotEqual(LlmReasonClasses.Internal, LlmReasonClasses.ClassOf(r)));
    }

    /// <summary>
    /// A valid binding.
    /// </summary>
    /// <summary>LG-02: a binding that calls a provider model other than the approved one is never used.</summary>
    [Fact]
    public void Binding_ForAnotherProviderModel_IsNotRouted()
    {
        var rogue = Binding("m", "v1", "us");
        rogue.UpstreamModel = "unapproved-model";
        var router = new ModelRouter(BindingCatalogSource.Fixed(new BindingCatalog([rogue, Binding("m", "v1", "eu")], Adapters, false)));
        var allowlist = new ModelAllowlist("p", [new AllowedModel("m", "vendor-m", ["v1"], null)]);

        var (route, _) = router.Resolve("m", allowlist, enforce: true);

        Assert.Equal("eu", Assert.Single(route.Bindings).Region);
        Assert.Throws<LlmRejection>(() => new ModelRouter(BindingCatalogSource.Fixed(new BindingCatalog([rogue], Adapters, false))).Resolve("m", allowlist, enforce: true));
    }

    /// <summary>LG-F03: a changed providers file takes effect without a restart; an invalid or empty change keeps the last good bindings.</summary>
    [Fact]
    public async Task Bindings_ReloadWithoutRestart_AndKeepTheLastGoodSet()
    {
        var directory = Directory.CreateTempSubdirectory("bindings-");
        var file = Path.Combine(directory.FullName, "providers.yaml");
        await File.WriteAllTextAsync(file, ProvidersYaml("v1", "https://models.test/v1"));
        var configuration = new ConfigurationBuilder().AddYamlDirectory(directory.FullName, TimeSpan.FromMilliseconds(100)).Build();
        using var source = new BindingCatalogSource(configuration, Adapters, false, NullLogger<BindingCatalogSource>.Instance);
        Assert.Equal("v1", source.Current.For("m").Single().Version);

        await File.WriteAllTextAsync(file, ProvidersYaml("v2", "https://models.test/v1"));
        for (var i = 0; i < 50 && source.Current.For("m").Single().Version != "v2"; i++) await Task.Delay(100);
        Assert.Equal("v2", source.Current.For("m").Single().Version);

        await File.WriteAllTextAsync(file, ProvidersYaml("v3", "http://insecure.test/v1"));
        await Task.Delay(600);
        Assert.Equal("v2", source.Current.For("m").Single().Version);

        await File.WriteAllTextAsync(file, string.Empty);
        await Task.Delay(600);
        Assert.Equal("v2", source.Current.For("m").Single().Version);
        directory.Delete(recursive: true);
    }

    /// <summary>
    /// A providers file with one binding of model <c>m</c>.
    /// </summary>
    private static string ProvidersYaml(string version, string endpoint) =>
        $"bindings:\n  - model: m\n    version: {version}\n    adapter: openai-compatible\n    endpoint: {endpoint}\n    upstreamModel: vendor-m\n";

    private static ProviderBinding Binding(string model, string version, string region) => new()
    {
        Model = model,
        Version = version,
        Region = region,
        Adapter = "openai-compatible",
        Endpoint = "https://models.test/v1",
        UpstreamModel = "vendor-" + model,
    };

    /// <summary>
    /// A validator that counts calls.
    /// </summary>
    private sealed class CountingValidator(CredentialIntrospection result) : IVirtualKeyValidator
    {
        /// <summary>Result to return.</summary>
        public CredentialIntrospection Result { get; set; } = result;

        /// <summary>Calls made.</summary>
        public int Calls { get; private set; }

        /// <inheritdoc />
        public Task<CredentialIntrospection> IntrospectAsync(string key, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Result);
        }
    }
}
