using System.Net;
using System.Text.Json.Nodes;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;
using Platform.Audit;

namespace Gateway.IntegrationTests;

/// <summary>
/// <c>passthrough-mtls</c> sends the raw gateway-audience tokens to the server, so without backend mutual TLS (backend-mtls)
/// a compromised server could replay them to the gateway: with backend-mtls off, the strategy is refused on every call and
/// the startup controls report says so.
/// </summary>
public sealed class PassthroughForwardingTests : GatewayTestBase
{
    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?> { ["Backend:RequireMutualTls"] = "false" };

    /// <summary>Without backend-mtls a passthrough call fails closed before the backend sees a token, and startup reports why.</summary>
    [Fact]
    public async Task WithoutBackendMutualTls_PassthroughIsRefused()
    {
        var client = await InitializedAgentAsync();

        var reply = await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C1" });

        Assert.Equal((HttpStatusCode.ServiceUnavailable, "credential_exchange_failed"), (reply.Status, reply.Reason));
        Assert.DoesNotContain(Backend.Requests, r => r.Authorization is not null || r.SubjectToken is not null);
        var report = await new AuditProbe(Gateway.Services).EventAsync(e => e.EventType == AuditEventTypes.ControlsEffective);
        Assert.Contains("servers registered for passthrough-mtls are refused", report.After, StringComparison.Ordinal);
    }
}

/// <summary>
/// With backend-mtls enforced, passthrough still never sends the tokens over plain HTTP, where the client certificate does
/// not apply.
/// </summary>
public sealed class PassthroughOverHttpTests : GatewayTestBase
{
    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?> { ["Backend:AllowInsecureBackends"] = "true" };

    /// <summary>An <c>http://</c> passthrough server is refused before the backend sees a token.</summary>
    [Fact]
    public async Task HttpEndpoint_IsRefused()
    {
        Gateway.Policies.Set(TestPolicies.ClaimsAgent(AgentPrincipal) with { Servers = [TestPolicies.Server(endpoint: "http://claims-mcp.test/mcp")] });
        var client = await InitializedAgentAsync();

        var reply = await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C1" });

        Assert.Equal((HttpStatusCode.ServiceUnavailable, "credential_exchange_failed"), (reply.Status, reply.Reason));
        Assert.DoesNotContain(Backend.Requests, r => r.Authorization is not null || r.SubjectToken is not null);
    }
}
