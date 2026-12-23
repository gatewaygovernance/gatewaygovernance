using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;

namespace Gateway.IntegrationTests;

/// <summary>
/// The stateless protocol revision (MCP 2026-07-28, SEP-2575/2567/2243/2549) served alongside the session-based
/// revisions: discovery, per-request metadata validation, header/body agreement, era-specific methods, caching hints,
/// Origin checks, and the gateway's own era selection toward backends.
/// </summary>
public sealed class ModernProtocolTests : GatewayTestBase
{
    /// <summary><c>server/discover</c> lists both eras' versions, the tools capability and caching hints, without a session.</summary>
    [Fact]
    public async Task Discover_DescribesTheGateway()
    {
        var reply = await Gateway.ModernAgent(AgentPrincipal).DiscoverAsync();

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var result = reply.Result!;
        Assert.Equal("complete", result["resultType"]!.GetValue<string>());
        Assert.Contains("2026-07-28", Strings(result["supportedVersions"]!.AsArray()));
        Assert.Contains("2025-11-25", Strings(result["supportedVersions"]!.AsArray()));
        Assert.True(result["capabilities"]!["tools"]!["listChanged"]!.GetValue<bool>());
        Assert.Equal("private", result["cacheScope"]!.GetValue<string>());
        Assert.True(result["ttlMs"]!.GetValue<long>() > 0);
        Assert.Equal("mcp-gateway", result["_meta"]!["io.modelcontextprotocol/serverInfo"]!["name"]!.GetValue<string>());
        Assert.False(reply.Headers.Contains("Mcp-Session-Id"));
    }

    /// <summary>A stateless agent lists and calls tools; the gateway speaks the modern revision to the backend, mirroring headers.</summary>
    [Fact]
    public async Task ListAndCall_AreStateless_EndToEnd()
    {
        var client = Gateway.ModernAgent(AgentPrincipal);

        var list = await client.ListToolsAsync();
        var call = await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C123" });

        Assert.Equal(["claims_lookup"], Strings(list.Result!["tools"]!.AsArray().Select(t => t!["name"])));
        Assert.Equal("private", list.Result!["cacheScope"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, call.Status);
        Assert.Equal("complete", call.Result!["resultType"]!.GetValue<string>());
        Assert.Contains("Claim C123", call.Result!["content"]![0]!["text"]!.GetValue<string>());
        Assert.Contains(Backend.Protocols, p => p is { ProtocolVersion: "2026-07-28", Method: "server/discover" });
        Assert.Contains(Backend.Protocols, p => p is { ProtocolVersion: "2026-07-28", Method: "tools/call", SessionId: "" });
    }

    /// <summary>Requests whose metadata or mirrored headers are missing, malformed or disagree with the body are refused before reaching a backend.</summary>
    /// <param name="case">Which defect to introduce.</param>
    /// <param name="code">Expected JSON-RPC error code.</param>
    [Theory]
    [InlineData("no-version-header", -32020)]
    [InlineData("version-mismatch", -32020)]
    [InlineData("method-mismatch", -32020)]
    [InlineData("name-mismatch", -32020)]
    [InlineData("param-header-missing", -32020)]
    [InlineData("param-header-mismatch", -32020)]
    [InlineData("no-capabilities", -32602)]
    public async Task InvalidRequests_AreRefused(string @case, int code)
    {
        var client = Gateway.ModernAgent(AgentPrincipal);
        var meta = @case == "no-capabilities"
            ? new JsonObject { ["io.modelcontextprotocol/protocolVersion"] = StatelessMcpClient.Version }
            : null;
        var parameters = new JsonObject { ["name"] = "claims_lookup", ["arguments"] = new JsonObject { ["claimId"] = "C1" } };

        var reply = await client.SendAsync("tools/call", parameters, request =>
        {
            if (@case != "param-header-missing") request.Headers.TryAddWithoutValidation("Mcp-Param-ClaimId", @case == "param-header-mismatch" ? "C2" : "C1");
            Replace(request, @case switch
            {
                "no-version-header" => ("MCP-Protocol-Version", null),
                "version-mismatch" => ("MCP-Protocol-Version", "2026-08-01"),
                "method-mismatch" => ("Mcp-Method", "tools/list"),
                "name-mismatch" => ("Mcp-Name", "member_profile"),
                _ => (string.Empty, null),
            });
        }, meta);

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal(code, reply.Body!["error"]!["code"]!.GetValue<int>());
        Assert.DoesNotContain(Backend.Calls, c => c.Tool == "claims_lookup");
    }

    /// <summary>An unsupported version is refused with the supported versions, so the client can retry.</summary>
    [Fact]
    public async Task UnsupportedVersion_ListsSupportedVersions()
    {
        var client = Gateway.ModernAgent(AgentPrincipal);
        var meta = new JsonObject
        {
            ["io.modelcontextprotocol/protocolVersion"] = "2099-01-01",
            ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject(),
        };

        var reply = await client.SendAsync("tools/list", new JsonObject(), r => Replace(r, ("MCP-Protocol-Version", "2099-01-01")), meta);

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal(-32022, reply.Body!["error"]!["code"]!.GetValue<int>());
        Assert.Equal("2099-01-01", reply.Body!["error"]!["data"]!["requested"]!.GetValue<string>());
        Assert.Contains("2026-07-28", Strings(reply.Body!["error"]!["data"]!["supported"]!.AsArray()));
    }

    /// <summary>Header values outside plain ASCII travel Base64-encoded and are decoded before comparison.</summary>
    [Fact]
    public async Task EncodedNameHeader_IsDecoded()
    {
        var client = Gateway.ModernAgent(AgentPrincipal);
        var parameters = new JsonObject { ["name"] = "claims_lookup", ["arguments"] = new JsonObject { ["claimId"] = "C7" } };

        var reply = await client.SendAsync("tools/call", parameters, request =>
        {
            request.Headers.TryAddWithoutValidation("Mcp-Param-ClaimId", "C7");
            Replace(request, ("Mcp-Name", "=?base64?" + Convert.ToBase64String(Encoding.UTF8.GetBytes("claims_lookup")) + "?="));
        });

        Assert.Equal(HttpStatusCode.OK, reply.Status);
    }

    /// <summary>
    /// Session-era methods do not exist for stateless requests (404 Method not found, audited as a deny); a stray session
    /// header is ignored.
    /// </summary>
    [Fact]
    public async Task LegacyMethods_AreNotFound_AndSessionHeadersIgnored()
    {
        var client = Gateway.ModernAgent(AgentPrincipal);

        var initialize = await client.SendAsync("initialize", new JsonObject { ["protocolVersion"] = "2026-07-28" });
        var ping = await client.SendAsync("ping", new JsonObject());
        var withSession = await client.SendAsync("tools/list", new JsonObject(), r => r.Headers.TryAddWithoutValidation("Mcp-Session-Id", "forged"));

        Assert.Equal((HttpStatusCode.NotFound, -32601), (initialize.Status, initialize.Body!["error"]!["code"]!.GetValue<int>()));
        Assert.Equal(HttpStatusCode.NotFound, ping.Status);
        Assert.Equal(HttpStatusCode.OK, withSession.Status);
        var audited = await new AuditProbe(Gateway.Services).EventAsync(e => e.Method == "ping" && e.Reason == "method_unknown");
        Assert.Equal(Platform.Audit.AuditDecisions.Deny, audited.Decision);
    }

    /// <summary>Stateless requests are authenticated like every other request.</summary>
    [Fact]
    public async Task StatelessRequests_StillRequireBothTokens()
    {
        var anonymous = new StatelessMcpClient(Gateway.CreateClient(), null, null);
        var noSubject = new StatelessMcpClient(Gateway.CreateClient(), Gateway.AgentIssuer.Token(AgentPrincipal), null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.DiscoverAsync()).Status);
        Assert.Equal("subject_token_missing", (await noSubject.ListToolsAsync()).Reason);
    }

    /// <summary>A browser origin is refused before anything else, in both eras (DNS-rebinding protection).</summary>
    [Fact]
    public async Task ForeignOrigin_IsRefused()
    {
        var modern = await Gateway.ModernAgent(AgentPrincipal).SendAsync("tools/list", new JsonObject(), r => r.Headers.TryAddWithoutValidation("Origin", "https://attacker.example"));
        var legacy = Gateway.Agent(AgentPrincipal);
        var legacyReply = await legacy.SendRawAsync(HttpMethod.Post, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""", origin: "https://attacker.example");

        Assert.Equal((HttpStatusCode.Forbidden, "origin_not_allowed"), (modern.Status, modern.Reason));
        Assert.Equal(HttpStatusCode.Forbidden, legacyReply.Status);
    }

    /// <summary>A session-based agent can use a modern backend; it receives a legacy-shaped result.</summary>
    [Fact]
    public async Task LegacyAgent_UsesModernBackend()
    {
        var client = await InitializedAgentAsync();

        var call = await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C9" });

        Assert.Equal(HttpStatusCode.OK, call.Status);
        Assert.Null(call.Result!["resultType"]);
        Assert.Null(call.Result!["_meta"]?["io.modelcontextprotocol/serverInfo"]);
        Assert.Contains(Backend.Protocols, p => p is { ProtocolVersion: "2026-07-28", Method: "tools/call" });
    }

    /// <summary>
    /// A legacy-only backend is detected and spoken to with <c>initialize</c>; a stateless agent's calls share one backend
    /// session scoped to that agent and user (one initialization for both calls).
    /// </summary>
    [Fact]
    public async Task LegacyOnlyBackend_FallsBackToSessions()
    {
        Backend.LegacyOnly = true;
        var client = Gateway.ModernAgent(AgentPrincipal);

        var first = await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C1" });
        var second = await client.CallToolAsync("claims_lookup", new JsonObject { ["claimId"] = "C2" });

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.Status, second.Status));
        Assert.Equal("complete", second.Result!["resultType"]!.GetValue<string>());
        var initializations = Backend.Protocols.Count(p => p.ProtocolVersion.Length == 0);
        var legacyRequests = Backend.Protocols.Count(p => p.ProtocolVersion == "2025-11-25");
        Assert.Equal(1, initializations);
        Assert.True(legacyRequests >= 3, string.Join(" | ", Backend.Protocols));
    }

    /// <summary>
    /// Returns string values of a JSON array or node sequence.
    /// </summary>
    private static List<string> Strings(IEnumerable<JsonNode?>? nodes) => (nodes ?? []).Select(n => n!.GetValue<string>()).ToList();


    /// <summary>
    /// Replaces (or with a null value removes) a request header.
    /// </summary>
    private static void Replace(HttpRequestMessage request, (string Name, string? Value) header)
    {
        if (header.Name.Length == 0) return;
        request.Headers.Remove(header.Name);
        if (header.Value is not null) request.Headers.TryAddWithoutValidation(header.Name, header.Value);
    }
}
