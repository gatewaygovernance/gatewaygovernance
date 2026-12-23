using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Protocol;
using Gateway.Policy.Caching;
using Gateway.Routing.Mrtr;
using Gateway.Routing.Schemas;
using Gateway.TestSupport;
using Gateway.Transport.Protocol;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Platform.Identity;

namespace Gateway.UnitTests;

/// <summary>
/// Building blocks of MCP 2026-07-28 support: version eras, per-request metadata, result shaping, legacy output
/// shapes, the input-request policy, sealed request state and the tool-list change signal.
/// </summary>
public sealed class ProtocolTests
{
    private static readonly StateBinding Binding = new("claims-mcp", "tool:claims_lookup", "https://agents", "spn-a", "https://humans", "human-1", "prod");

    /// <summary>Revisions are classified by date and chosen newest-first within an era.</summary>
    [Fact]
    public void Versions_AreClassifiedAndChosen()
    {
        string[] ours = ["2026-07-28", "2025-11-25", "2025-06-18"];

        Assert.True(ProtocolVersions.IsModern("2026-07-28"));
        Assert.False(ProtocolVersions.IsModern("2025-11-25"));
        Assert.Equal(["2025-11-25", "2025-06-18"], ProtocolVersions.Legacy(ours));
        Assert.Equal("2026-07-28", ProtocolVersions.Newest(ours, ["2025-11-25", "2026-07-28", "2027-01-01"], modern: true));
        Assert.Null(ProtocolVersions.Newest(ours, ["2025-11-25"], modern: true));
    }

    /// <summary>Metadata requires a version and a capabilities object; client info is optional.</summary>
    [Fact]
    public void Metadata_RequiresVersionAndCapabilities()
    {
        var valid = JsonNode.Parse("""{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{"elicitation":{}}}}""")!.AsObject();
        var missing = JsonNode.Parse("""{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28"}}""")!.AsObject();

        Assert.True(RequestMetadata.TryParse(valid, out var metadata));
        Assert.True(metadata!.Declares("elicitation"));
        Assert.False(RequestMetadata.TryParse(missing, out _));
        Assert.True(RequestMetadata.HasVersionField(missing));
        Assert.Null(RequestMetadata.DeclaredVersion(new JsonObject()));
    }

    /// <summary>Modern results gain a result type and the gateway's identity; legacy results lose modern-only fields and backend identity.</summary>
    [Fact]
    public void Results_AreShapedPerEra()
    {
        var shaper = new ResultShaper(Options.Create(new GatewayOptions { ServerName = "gw", ServerVersion = "9" }));
        var backend = JsonRpcResponse.Success(JsonValue.Create(1), JsonNode.Parse("""{"content":[],"resultType":"complete","ttlMs":5,"_meta":{"io.modelcontextprotocol/serverInfo":{"name":"backend"}}}""")!);

        var modern = shaper.Shape(Context(stateless: true), JsonRpcResponse.Success(JsonValue.Create(1), new JsonObject())).Result!;
        var legacy = shaper.Shape(Context(stateless: false), backend).Result!.AsObject();

        Assert.Equal("complete", modern["resultType"]!.GetValue<string>());
        Assert.Equal("gw", modern["_meta"]!["io.modelcontextprotocol/serverInfo"]!["name"]!.GetValue<string>());
        Assert.False(legacy.ContainsKey("resultType") || legacy.ContainsKey("ttlMs") || legacy.ContainsKey("_meta"));
    }

    /// <summary>Non-object output schemas and values are wrapped for legacy agents; object schemas are untouched.</summary>
    [Fact]
    public void NonObjectOutput_IsWrappedForLegacyAgents()
    {
        const string arraySchema = """{"type":"array","items":{"type":"string"}}""";
        var result = new JsonObject { ["structuredContent"] = new JsonArray("a") };

        LegacyOutputShape.WrapResult(result, arraySchema);

        Assert.Equal("object", LegacyOutputShape.Schema(arraySchema)!["type"]!.GetValue<string>());
        Assert.Equal("""{"result":["a"]}""", result["structuredContent"]!.ToJsonString());
        Assert.Equal("""{"type":["object","null"]}""", LegacyOutputShape.Schema("""{"type":["object","null"]}""")!.ToJsonString());
    }

    /// <summary>Only allowed and declared input capabilities are forwarded; legacy agents get none.</summary>
    [Fact]
    public void InputPolicy_ForwardsAllowedDeclaredCapabilities()
    {
        var policy = new InputRequestPolicy(Options.Create(new MrtrOptions()));
        var context = Context(stateless: true, capabilities: """{"elicitation":{"form":{},"url":{}},"sampling":{},"roots":{}}""");

        var forwarded = policy.ForwardedCapabilities(context);

        Assert.Equal("""{"elicitation":{"form":{}}}""", forwarded.ToJsonString());
        Assert.Empty(policy.ForwardedCapabilities(Context(stateless: false)));
        Assert.Null(policy.FindViolation(JsonNode.Parse("""{"a":{"method":"elicitation/create","params":{"message":"m"}}}"""), forwarded));
        Assert.NotNull(policy.FindViolation(JsonNode.Parse("""{"a":{"method":"elicitation/create","params":{"mode":"url"}}}"""), forwarded));
        Assert.NotNull(policy.FindViolation(JsonNode.Parse("""{"a":{"method":"roots/list"}}"""), forwarded));
    }

    /// <summary>Sealed state opens only for the same binding, unmodified and unexpired, across replicas sharing the key.</summary>
    [Fact]
    public void RequestState_IsBoundAndExpires()
    {
        var clock = new ManualClock();
        var key = Convert.ToBase64String(new byte[32]);
        var issuer = Protector(clock, key);
        var token = issuer.Seal(Binding, "backend-state", ["confirm"]);

        Assert.True(Protector(clock, key).TryOpen(token, Binding, out var opened));
        Assert.Equal(("backend-state", "confirm"), (opened!.BackendState, Assert.Single(opened.InputKeys)));
        Assert.False(issuer.TryOpen(token, Binding with { SubjectId = "human-2" }, out _));
        Assert.False(issuer.TryOpen(token, Binding with { Capability = "prompt:claims_lookup" }, out _));
        Assert.False(issuer.TryOpen(token[..^3] + "AAA", Binding, out _));
        Assert.False(Protector(clock, Convert.ToBase64String(Enumerable.Repeat((byte)1, 32).ToArray())).TryOpen(token, Binding, out _));
        clock.Advance(TimeSpan.FromMinutes(11));
        Assert.False(issuer.TryOpen(token, Binding, out _));
    }

    /// <summary>A change signalled while a waiter is busy is not lost; global changes reach every agent.</summary>
    [Fact]
    public async Task ChangeSignal_NeverLosesChanges()
    {
        var signal = new ToolListChangeSignal();
        var agent = Guid.NewGuid();
        var seen = signal.Version(agent);

        signal.Notify(agent);
        var afterAgent = await signal.WaitForChangeAsync(agent, seen, CancellationToken.None);
        var pending = signal.WaitForChangeAsync(agent, afterAgent, CancellationToken.None);
        Assert.False(pending.IsCompleted);
        signal.Notify(null);
        var afterGlobal = await pending.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(afterAgent > seen);
        Assert.True(afterGlobal > afterAgent);
    }

    /// <summary>
    /// A request context in the given era.
    /// </summary>
    private static GatewayContext Context(bool stateless, string capabilities = "{}")
    {
        var context = new GatewayContext(new DefaultHttpContext(), new JsonRpcRequest(JsonValue.Create(1), "tools/call", null), "trace");
        if (stateless) context.Metadata = new RequestMetadata("2026-07-28", JsonNode.Parse(capabilities)!.AsObject(), null);
        context.Actor = new ValidatedIdentity("entra", TokenRole.Actor, "spn-a", "https://agents", new Dictionary<string, object>(), DateTimeOffset.UtcNow.AddHours(1), null);
        return context;
    }

    /// <summary>
    /// A protector with a fixed key.
    /// </summary>
    private static RequestStateProtector Protector(TimeProvider clock, string key) =>
        new(Options.Create(new MrtrOptions { StateKey = key }), clock, NullLogger<RequestStateProtector>.Instance);
}
