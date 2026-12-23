using System.Net;
using System.Text.Json.Nodes;
using McpServer.Sdk.Tests.Infrastructure;
using ModelContextProtocol.Client;
using Platform.Audit;

namespace McpServer.Sdk.Tests;

/// <summary>
/// MS-01, MS-02, MS-05: the connector is an OAuth resource server for its own audience only, reachable only through the
/// gateway, and every call carries both the agent and the person.
/// </summary>
public sealed class AuthenticationTests : IDisposable
{
    private readonly ReferenceConnector _connector = new();

    /// <summary>Protected-resource metadata names this audience, the trusted issuers and the tool scopes.</summary>
    [Fact]
    public async Task Metadata_PublishesResourceIssuersAndScopes()
    {
        using var client = _connector.CreateClient();
        foreach (var path in new[] { "/.well-known/oauth-protected-resource", "/.well-known/oauth-protected-resource/mcp" })
        {
            var metadata = JsonNode.Parse(await client.GetStringAsync(path))!;

            Assert.Equal(ReferenceConnector.Audience, metadata["resource"]!.GetValue<string>());
            Assert.Equal([_connector.People.Issuer], metadata["authorization_servers"]!.AsArray().Select(i => i!.GetValue<string>()));
            Assert.Equal(["claims.read"], metadata["scopes_supported"]!.AsArray().Select(s => s!.GetValue<string>()));
        }
    }

    /// <summary>A call without a token is challenged with the metadata location, and audited.</summary>
    [Fact]
    public async Task MissingToken_IsChallenged()
    {
        _connector.GrantBoth();

        var (status, body, headers) = await _connector.CallAsync(token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Contains("resource_metadata=\"http://localhost/.well-known/oauth-protected-resource/mcp\"", headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        Assert.Equal(("subject_token_missing", "authorization"), Reason(body));
        Assert.Equal(AuditDecisions.Deny, (await _connector.AuditEventAsync(e => e.Reason == "subject_token_missing")).Decision);
    }

    /// <summary>Every path the router maps to the MCP endpoint is guarded, so a case or trailing-slash variant is challenged too.</summary>
    /// <param name="path">Request path.</param>
    /// <param name="method">MCP method.</param>
    [Theory]
    [InlineData("/MCP", "initialize")]
    [InlineData("/mcp/", "initialize")]
    [InlineData("/Mcp/", "ping")]
    public async Task PathVariants_AreGuarded(string path, string method)
    {
        var initialize = new JsonObject
        {
            ["protocolVersion"] = "2025-06-18",
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "probe", ["version"] = "1.0" },
        };

        var (status, body, _) = await _connector.SendAsync(method, method == "initialize" ? initialize : null, new Dictionary<string, string>(), path);

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal("subject_token_missing", Reason(body).Reason);
    }

    /// <summary>A token issued for another server is refused, however valid otherwise (MS-01).</summary>
    [Fact]
    public async Task TokensForAnotherAudience_AreRefused()
    {
        _connector.GrantBoth();

        var (status, body, _) = await _connector.CallAsync(_connector.PersonToken(ReferenceConnector.Staff, audience: "api://another-server"));

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal("authorization", Reason(body).Class);
    }

    /// <summary>Each half of the dual token alone is refused (MS-02).</summary>
    [Fact]
    public async Task EachTokenAlone_IsRefused()
    {
        _connector.GrantBoth();

        var personOnly = await _connector.CallAsync(_connector.PersonToken(ReferenceConnector.Staff), principal: null);
        var agentOnly = await _connector.CallAsync(token: null);

        Assert.Equal((HttpStatusCode.Unauthorized, "actor_token_missing"), (personOnly.Status, Reason(personOnly.Body).Reason));
        Assert.Equal((HttpStatusCode.Unauthorized, "subject_token_missing"), (agentOnly.Status, Reason(agentOnly.Body).Reason));
    }

    /// <summary>A request without the gateway's certificate is refused before any token is read (MS-05).</summary>
    [Fact]
    public async Task RequestsNotFromTheGateway_AreRefused()
    {
        _connector.GrantBoth();
        _connector.ThroughGateway = false;

        var (status, body, _) = await _connector.CallAsync(_connector.PersonToken(ReferenceConnector.Staff));

        Assert.Equal((HttpStatusCode.Forbidden, "gateway_channel_required"), (status, Reason(body).Reason));
    }

    /// <summary>Under token exchange, the agent principal header must name the actor the token was exchanged for, when it names one.</summary>
    [Fact]
    public async Task AgentPrincipal_IsBoundToTheExchangedToken()
    {
        _connector.GrantBoth();
        string Token(string claim, object value) => _connector.People.Token(
            "person-staff", ReferenceConnector.Audience, new Dictionary<string, object> { ["persona"] = ReferenceConnector.Staff, ["scope"] = "claims.read", [claim] = value });

        var otherAct = await _connector.CallAsync(Token("act", new Dictionary<string, object> { ["sub"] = "spn-other-agent" }));
        var otherAzp = await _connector.CallAsync(Token("azp", "spn-other-agent"));
        var sameAct = await _connector.CallAsync(Token("act", new Dictionary<string, object> { ["sub"] = ReferenceConnector.AgentPrincipal }));
        var sameAzp = await _connector.CallAsync(Token("azp", ReferenceConnector.AgentPrincipal));

        Assert.Equal((HttpStatusCode.Unauthorized, "token_invalid"), (otherAct.Status, Reason(otherAct.Body).Reason));
        Assert.Equal((HttpStatusCode.Unauthorized, "token_invalid"), (otherAzp.Status, Reason(otherAzp.Body).Reason));
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (sameAct.Status, sameAzp.Status));
    }

    /// <summary>An expired token is refused.</summary>
    [Fact]
    public async Task ExpiredTokens_AreRefused()
    {
        _connector.GrantBoth();
        var expired = _connector.People.Token("person", ReferenceConnector.Audience, new Dictionary<string, object> { ["persona"] = ReferenceConnector.Staff, ["scope"] = "claims.read" }, TimeSpan.FromMinutes(-10));

        var (status, _, _) = await _connector.CallAsync(expired);

        Assert.Equal(HttpStatusCode.Unauthorized, status);
    }

    /// <summary>Under passthrough, the agent's token and the person's token are both validated (ADR-0002 fallback).</summary>
    [Fact]
    public async Task Passthrough_ValidatesBothTokens()
    {
        const string gateway = "api://mcp-gateway";
        foreach (var (key, value) in _connector.PassthroughSettings(gateway)) _connector.Settings[key] = value;
        _connector.GrantBoth();
        var agent = _connector.Agents.Token(ReferenceConnector.AgentPrincipal, gateway, new Dictionary<string, object> { ["scope"] = "claims.read" });
        var person = _connector.People.Token("person-staff", gateway, new Dictionary<string, object> { ["persona"] = ReferenceConnector.Staff });

        await using var client = await _connector.ConnectPassthroughAsync(agent, person);
        var result = await client.CallToolAsync("claim_status", new Dictionary<string, object?> { ["claimId"] = "CLM00012345" });
        var forged = await _connector.SendAsync(
            "tools/call",
            new JsonObject { ["name"] = "claim_status" },
            new Dictionary<string, string> { ["Authorization"] = $"Bearer {person}", ["X-Subject-Token"] = person });

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(HttpStatusCode.Unauthorized, forged.Status);
    }

    /// <inheritdoc />
    public void Dispose() => _connector.Dispose();

    /// <summary>
    /// Reads the reason and class of a refusal.
    /// </summary>
    internal static (string Reason, string Class) Reason(JsonNode? body) =>
        (body!["error"]!["data"]!["reason"]!.GetValue<string>(), body["error"]!["data"]!["class"]!.GetValue<string>());
}
