using System.Net;
using System.Text.Json.Nodes;
using Gateway.IntegrationTests.Infrastructure;
using Gateway.TestSupport;

namespace Gateway.IntegrationTests;

/// <summary>
/// MCP streamable HTTP transport behaviour (MG-F03): negotiation, sessions, methods and message validation.
/// </summary>
public sealed class ProtocolTests : GatewayTestBase
{
    /// <summary>Initialize negotiates the requested supported version and issues a session id.</summary>
    [Theory]
    [InlineData("2025-11-25", "2025-11-25")]
    [InlineData("2025-06-18", "2025-06-18")]
    [InlineData("2099-01-01", "2025-11-25")]
    public async Task Initialize_NegotiatesVersion(string requested, string expected)
    {
        var client = Gateway.Agent(AgentPrincipal);

        var reply = await client.InitializeAsync(requested);

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal(expected, client.ProtocolVersion);
        Assert.NotNull(client.SessionId);
        Assert.True(client.SessionId!.Length >= 43);
        Assert.NotNull(reply.Result!["capabilities"]!["tools"]);
        Assert.False(reply.Result["capabilities"]!["resources"]!["subscribe"]!.GetValue<bool>());
        Assert.NotNull(reply.Result["capabilities"]!["prompts"]);
    }

    /// <summary>After initialization a session id is required.</summary>
    [Fact]
    public async Task Request_WithoutSession_IsRejected()
    {
        var client = Gateway.Agent(AgentPrincipal);
        client.ProtocolVersion = "2025-11-25";

        var reply = await client.ListToolsAsync();

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal("session_required", reply.Reason);
    }

    /// <summary>Unknown session ids get 404 so the client re-initializes.</summary>
    [Fact]
    public async Task UnknownSession_Is404()
    {
        var client = Gateway.Agent(AgentPrincipal);
        client.SessionId = "not-a-real-session";
        client.ProtocolVersion = "2025-11-25";

        var reply = await client.ListToolsAsync();

        Assert.Equal(HttpStatusCode.NotFound, reply.Status);
        Assert.Equal("session_unknown", reply.Reason);
    }

    /// <summary>The protocol version header must match the negotiated version.</summary>
    [Fact]
    public async Task ProtocolVersionMismatch_IsRejected()
    {
        var client = await InitializedAgentAsync();
        client.ProtocolVersion = "2025-06-18";

        var reply = await client.ListToolsAsync();

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal("protocol_version_unsupported", reply.Reason);
    }

    /// <summary>DELETE ends the session; the id is then unknown.</summary>
    [Fact]
    public async Task Delete_TerminatesSession()
    {
        var client = await InitializedAgentAsync();

        var deleted = await client.SendRawAsync(HttpMethod.Delete, null);
        var after = await client.ListToolsAsync();

        Assert.Equal(HttpStatusCode.NoContent, deleted.Status);
        Assert.Equal(HttpStatusCode.NotFound, after.Status);
    }

    /// <summary>Only governed methods are exposed; resource update subscriptions and client-side methods are not.</summary>
    [Theory]
    [InlineData("resources/subscribe")]
    [InlineData("logging/setLevel")]
    [InlineData("sampling/createMessage")]
    public async Task UngovernedMethods_AreNotFound(string method)
    {
        var client = await InitializedAgentAsync();

        var reply = await client.SendAsync(method, new JsonObject());

        Assert.Equal(-32601, reply.Body!["error"]!["code"]!.GetValue<int>());
    }

    /// <summary>Batches, malformed JSON and internal pseudo-methods are rejected.</summary>
    [Theory]
    [InlineData("""[{"jsonrpc":"2.0","id":1,"method":"ping"}]""")]
    [InlineData("""{"jsonrpc":"1.0","id":1,"method":"ping"}""")]
    [InlineData("""{not json""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"gateway/session-terminate"}""")]
    public async Task InvalidMessages_AreBadRequests(string body)
    {
        var client = await InitializedAgentAsync();

        var reply = await client.SendRawAsync(HttpMethod.Post, body);

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
    }

    /// <summary>The SSE GET stream is not offered.</summary>
    [Fact]
    public async Task Get_IsMethodNotAllowed()
    {
        var reply = await Gateway.Agent(AgentPrincipal).SendRawAsync(HttpMethod.Get, null);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, reply.Status);
    }

    /// <summary>Clients must accept JSON.</summary>
    [Fact]
    public async Task NonJsonAccept_IsNotAcceptable()
    {
        var reply = await Gateway.Agent(AgentPrincipal).SendRawAsync(HttpMethod.Post, """{"jsonrpc":"2.0","id":1,"method":"ping"}""", accept: "text/html");

        Assert.Equal(HttpStatusCode.NotAcceptable, reply.Status);
    }

    /// <summary>Protected-resource metadata advertises only issuers trusted for agent tokens, and the scopes their tokens must carry.</summary>
    [Fact]
    public async Task ProtectedResourceMetadata_ListsActorIssuersAndScopes()
    {
        var metadata = JsonNode.Parse(await Gateway.CreateClient().GetStringAsync("/.well-known/oauth-protected-resource"))!;

        Assert.Equal("https://gateway.test/mcp", metadata["resource"]!.ToString());
        var servers = metadata["authorization_servers"]!.AsArray().Select(n => n!.ToString()).ToList();
        Assert.Equal(["https://agents.test"], servers);
        Assert.Equal([TestDefaults.AgentScope], metadata["scopes_supported"]!.AsArray().Select(n => n!.ToString()).ToList());
    }
}
