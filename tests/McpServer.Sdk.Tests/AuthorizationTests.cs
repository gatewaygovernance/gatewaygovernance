using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using McpServer.Sdk.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Platform.Policy;
using Platform.State.Enforcement;

namespace McpServer.Sdk.Tests;

/// <summary>
/// MS-02, MS-08, MS-10, EP-01: each call is authorized against the access contract the connector reads itself, the
/// token's scopes, the pinned definition and the tool's own limit; a suspension or a contract change applies on the
/// next call.
/// </summary>
public sealed class AuthorizationTests : IDisposable
{
    private readonly ReferenceConnector _connector = new();

    /// <summary>A persona without a grant for the tool is refused, and does not see it.</summary>
    [Fact]
    public async Task PersonasWithoutAGrant_AreRefused()
    {
        _connector.Contract(new Dictionary<string, string> { [ReferenceConnector.Staff] = "internal" });

        var (status, body, _) = await _connector.CallAsync(_connector.PersonToken(ReferenceConnector.Member));
        await using var client = await _connector.ConnectAsync(ReferenceConnector.Member);

        Assert.Equal((HttpStatusCode.Forbidden, "not_granted"), (status, AuthenticationTests.Reason(body).Reason));
        Assert.Empty(await client.ListToolsAsync());
    }

    /// <summary>A token without the tool's scope sees no tools and every call is refused (MS-10).</summary>
    [Fact]
    public async Task TokensWithoutTheToolScope_SeeNothingAndAreRefused()
    {
        _connector.GrantBoth();
        var unscoped = _connector.PersonToken(ReferenceConnector.Staff, scopes: ["other.read"]);

        await using var client = await _connector.ConnectAsync(ReferenceConnector.Staff, unscoped);
        var (status, body, _) = await _connector.CallAsync(unscoped);

        Assert.Empty(await client.ListToolsAsync());
        Assert.Equal((HttpStatusCode.Forbidden, "scope_insufficient"), (status, AuthenticationTests.Reason(body).Reason));
    }

    /// <summary>Exhausting a tool's limit returns 429 with a retry delay (MS-10).</summary>
    [Fact]
    public async Task ToolLimits_ReturnRateLimited()
    {
        _connector.GrantBoth();
        var token = _connector.PersonToken(ReferenceConnector.Staff);
        await using var client = await _connector.ConnectAsync(ReferenceConnector.Staff, token);
        for (var i = 0; i < 60; i++) await client.CallToolAsync("claim_status", new Dictionary<string, object?> { ["claimId"] = "CLM00012345" });

        var (status, body, headers) = await _connector.CallAsync(token);

        Assert.Equal((HttpStatusCode.TooManyRequests, "rate_limited", "rate_limit"), (status, AuthenticationTests.Reason(body).Reason, AuthenticationTests.Reason(body).Class));
        Assert.NotNull(headers.RetryAfter);
    }

    /// <summary>A suspension set by the platform applies to the agent's next call (EP-01, MS-F10 next-call deny).</summary>
    [Fact]
    public async Task SuspendedAgents_AreDeniedOnTheNextCall()
    {
        var policy = _connector.GrantBoth();
        var token = _connector.PersonToken(ReferenceConnector.Staff);
        await using (var client = await _connector.ConnectAsync(ReferenceConnector.Staff, token))
        {
            Assert.NotEqual(true, (await client.CallToolAsync("claim_status", new Dictionary<string, object?> { ["claimId"] = "CLM00012345" })).IsError);
        }

        await _connector.Services.GetRequiredService<IEnforcementStore>().SetAsync(
            new EnforcementAction(policy.AgentId, EnforcementLevel.Suspended, "test", "test", DateTimeOffset.UtcNow, null), CancellationToken.None);
        var (status, body, _) = await _connector.CallAsync(token);

        Assert.Equal((HttpStatusCode.Forbidden, "agent_denied"), (status, AuthenticationTests.Reason(body).Reason));
    }

    /// <summary>Agents that are unregistered, inactive, or registered elsewhere are refused.</summary>
    [Fact]
    public async Task AgentsThatMayNotAct_AreRefused()
    {
        var policy = _connector.GrantBoth();
        var token = _connector.PersonToken(ReferenceConnector.Staff);
        var cases = new (EffectivePolicyDto? Policy, string Reason)[]
        {
            (policy with { LifecycleState = "suspended" }, "agent_not_active"),
            (policy with { IdentityState = "disabled" }, "identity_not_active"),
            (policy with { Environment = "dev" }, "environment_mismatch"),
            (null, "agent_not_registered"),
        };

        foreach (var (changed, reason) in cases)
        {
            if (changed is null) _connector.Registry.Remove(ReferenceConnector.AgentPrincipal);
            else _connector.Registry.Register(changed);

            var (status, body, _) = await _connector.CallAsync(token);

            Assert.Equal((HttpStatusCode.Forbidden, reason), (status, AuthenticationTests.Reason(body).Reason));
        }
    }

    /// <summary>A tool whose running definition differs from the pinned one is refused until re-registered (MS-08).</summary>
    [Fact]
    public async Task ToolsThatDifferFromTheirRegistration_AreRefused()
    {
        var policy = _connector.GrantBoth();
        var server = policy.Servers[0];
        _connector.Registry.Register(policy with { Servers = [server with { Tools = [server.Tools[0] with { ManifestHash = new string('0', 64) }] }] });

        var (status, body, _) = await _connector.CallAsync(_connector.PersonToken(ReferenceConnector.Staff));

        Assert.Equal((HttpStatusCode.ServiceUnavailable, "manifest_mismatch"), (status, AuthenticationTests.Reason(body).Reason));
    }

    /// <summary>An expired break-glass grant no longer authorizes the call.</summary>
    [Fact]
    public async Task ExpiredGrants_AreRefused()
    {
        var policy = _connector.GrantBoth();
        _connector.Registry.Register(policy with { Grants = [.. policy.Grants.Select(g => g with { BreakGlass = true, ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) })] });

        var (status, body, _) = await _connector.CallAsync(_connector.PersonToken(ReferenceConnector.Staff));

        Assert.Equal((HttpStatusCode.Forbidden, "not_granted"), (status, AuthenticationTests.Reason(body).Reason));
    }

    /// <summary>Without the registry and without a cached contract, calls fail closed.</summary>
    [Fact]
    public async Task UnavailableContracts_FailClosed()
    {
        _connector.Registry.Down = true;

        var (status, body, _) = await _connector.CallAsync(_connector.PersonToken(ReferenceConnector.Staff));

        Assert.Equal((HttpStatusCode.ServiceUnavailable, "policy_unavailable", "upstream"), (status, AuthenticationTests.Reason(body).Reason, AuthenticationTests.Reason(body).Class));
    }

    /// <summary>
    /// Under passthrough with two providers trusted for agents, an agent token reaches the contract only from the
    /// provider that vouches for the principal; a contract that records none binds to neither (ADR-0012).
    /// </summary>
    [Fact]
    public async Task Passthrough_AgentsFromAnotherProvider_AreNotRegistered()
    {
        const string gateway = "api://mcp-gateway";
        foreach (var (key, value) in _connector.PassthroughSettings(gateway)) _connector.Settings[key] = value;
        _connector.Settings["IdentityProviders:0:Roles:1"] = "Actor";
        var policy = _connector.GrantBoth();
        var scope = new Dictionary<string, object> { ["scope"] = "claims.read" };
        var person = _connector.People.Token("person-staff", gateway, new Dictionary<string, object> { ["persona"] = ReferenceConnector.Staff });
        Task<(HttpStatusCode Status, JsonNode? Body, HttpResponseHeaders Headers)> CallAs(string agentToken) => _connector.SendAsync(
            "tools/call",
            new JsonObject { ["name"] = "claim_status", ["arguments"] = new JsonObject { ["claimId"] = "CLM00012345" } },
            new Dictionary<string, string> { ["Authorization"] = $"Bearer {agentToken}", [_connector.Options.SubjectTokenHeader] = person });

        _connector.Registry.Register(policy with { IdentityProvider = "agents" });
        var forged = await CallAs(_connector.People.Token(ReferenceConnector.AgentPrincipal, gateway, scope));
        var genuine = await CallAs(_connector.Agents.Token(ReferenceConnector.AgentPrincipal, gateway, scope));
        _connector.Registry.Register(policy);
        var unbound = await CallAs(_connector.Agents.Token(ReferenceConnector.AgentPrincipal, gateway, scope));

        Assert.Equal((HttpStatusCode.Forbidden, "agent_not_registered"), (forged.Status, AuthenticationTests.Reason(forged.Body).Reason));
        Assert.Equal(HttpStatusCode.OK, genuine.Status);
        Assert.Equal((HttpStatusCode.Forbidden, "agent_not_registered"), (unbound.Status, AuthenticationTests.Reason(unbound.Body).Reason));
    }

    /// <inheritdoc />
    public void Dispose() => _connector.Dispose();
}
