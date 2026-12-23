using System.Text.Json.Nodes;
using Gateway.Audit;
using Gateway.Core.Errors;
using Gateway.Core.Forwarding;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Identity.Forwarding;
using Gateway.Identity.Forwarding.Secrets;
using Gateway.TestSupport;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Platform.Policy;

namespace Gateway.UnitTests.Identity;

/// <summary>
/// Gateway-injected third-party credentials (ID-07): read from the mounted secret store, refreshed on rotation, injected
/// in the registered header, never alongside the caller's tokens, and fail closed when unavailable. The audit event
/// names the secret reference used, so secret access joins to the agent and trace (SC-03).
/// </summary>
public sealed class GatewayInjectedForwardingTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("mcpgw-secrets-").FullName;
    private readonly ManualClock _clock = new();

    /// <summary>The credential is injected with its scheme; neither caller token nor the subject header is sent.</summary>
    [Fact]
    public async Task Apply_InjectsCredential_AndNoCallerTokens()
    {
        await File.WriteAllTextAsync(Path.Combine(_directory, "saas-key"), "s3cr3t\n");
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://saas.test/mcp");

        var context = Context();
        await Strategy().ApplyAsync(request, Server(new GatewayInjectedCredentialDto("saas-key", "Authorization", "Bearer")), null, context, CancellationToken.None);

        Assert.Equal("Bearer s3cr3t", request.Headers.Authorization!.ToString());
        var audit = new GatewayAuditEventFactory(Options.Create(new Gateway.Core.GatewayOptions()), _clock, new AuditMethodName([])).Create(context, "allow", null, TimeSpan.Zero);
        Assert.Equal((InjectedCredentials.Kind, "saas-key", "trace-1"), (audit.CredentialKind, audit.CredentialId, audit.TraceId));
        Assert.False(request.Headers.Contains("X-Subject-Token"));
        Assert.False(request.Headers.Contains("X-Agent-Principal"));
    }

    /// <summary>A raw-value header (no scheme) carries the value as is.</summary>
    [Fact]
    public async Task Apply_WithoutScheme_SendsRawValue()
    {
        await File.WriteAllTextAsync(Path.Combine(_directory, "saas-key"), "k-123");
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://saas.test/mcp");

        await Strategy().ApplyAsync(request, Server(new GatewayInjectedCredentialDto("saas-key", "X-Api-Key", null)), null, Context(), CancellationToken.None);

        Assert.Equal(["k-123"], request.Headers.GetValues("X-Api-Key"));
    }

    /// <summary>A rotated secret is picked up once the refresh interval passes, without restart (SC-02).</summary>
    [Fact]
    public async Task Store_PicksUpRotation_AfterRefreshInterval()
    {
        var path = Path.Combine(_directory, "rotating");
        await File.WriteAllTextAsync(path, "old");
        var store = Store();
        Assert.Equal("old", await store.GetAsync("rotating", CancellationToken.None));

        await File.WriteAllTextAsync(path, "new");
        Assert.Equal("old", await store.GetAsync("rotating", CancellationToken.None));
        _clock.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal("new", await store.GetAsync("rotating", CancellationToken.None));
    }

    /// <summary>Missing, empty, path-like references and unregistered credentials all fail closed.</summary>
    [Fact]
    public async Task Unavailable_FailsClosed()
    {
        await File.WriteAllTextAsync(Path.Combine(_directory, "empty"), "  ");
        var store = Store();

        foreach (var secretRef in new[] { "missing", "empty", "../empty" })
        {
            var rejection = await Assert.ThrowsAsync<GatewayRejection>(async () => await store.GetAsync(secretRef, CancellationToken.None));
            Assert.Equal((503, GatewayReasons.CredentialInjectionFailed), (rejection.HttpStatus, rejection.Reason));
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://saas.test/mcp");
        var unregistered = await Assert.ThrowsAsync<GatewayRejection>(() => Strategy().ApplyAsync(request, Server(null), null, Context(), CancellationToken.None));
        Assert.Equal(GatewayReasons.CredentialInjectionFailed, unregistered.Reason);
    }

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>
    /// A store over the test directory.
    /// </summary>
    private MountedSecretStore Store() =>
        new(Options.Create(new SecretStoreOptions { SecretsDirectory = _directory, RefreshInterval = TimeSpan.FromMinutes(1) }), _clock);

    /// <summary>
    /// The strategy over a fresh store.
    /// </summary>
    private GatewayInjectedForwardingStrategy Strategy() => new(Store(), NullLogger<GatewayInjectedForwardingStrategy>.Instance);

    /// <summary>
    /// A gateway-injected server.
    /// </summary>
    private static CatalogServerDto Server(GatewayInjectedCredentialDto? credential) =>
        new("saas", "SaaS", "https://saas.test/mcp", "1.0.0", "saas", CredentialForwardingNames.GatewayInjected, false, [], InjectedCredential: credential);

    /// <summary>
    /// A request context holding caller tokens that must not be forwarded.
    /// </summary>
    private static GatewayContext Context() =>
        new(new DefaultHttpContext(), new JsonRpcRequest(JsonValue.Create(1), "tools/call", null), "trace-1")
        {
            Policy = TestPolicies.ClaimsAgent("spn-test"),
            ActorToken = "actor-token",
            SubjectToken = "subject-token",
        };
}
