using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpServer.Sdk.Conformance;
using Platform.Security.Data;
using McpServer.Sdk.Errors;
using McpServer.Sdk.Governance;
using McpServer.Sdk.Hosting;
using McpServer.Sdk.Projection;
using McpServer.Sdk.Tests.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace McpServer.Sdk.Tests;

/// <summary>
/// The SDK's building blocks: tool governance is enforced at startup, projection and schema relaxation work at any
/// depth, the release-gate scan finds bypassed primitives, the channel and options refuse insecure settings, regulated
/// values never print, and every refusal reason belongs to a class.
/// </summary>
public sealed class PrimitiveTests
{
    /// <summary>A connector without tools.</summary>
    private static readonly ToolCatalog NoTools = new([], []);

    /// <summary>A tool without governance, an explicit name or structured output stops the connector (tool-metadata, MS-10).</summary>
    [Theory]
    [InlineData(nameof(UngovernedTools.NoGovernance), "[ToolGovernance] is required")]
    [InlineData(nameof(UngovernedTools.NoScope), "a required scope is mandatory")]
    [InlineData(nameof(UngovernedTools.NoLimit), "the rate limit must be positive")]
    [InlineData(nameof(UngovernedTools.Unstructured), "UseStructuredContent")]
    [InlineData(nameof(UngovernedTools.TextResult), "return a structured type")]
    [InlineData(nameof(UngovernedTools.ObjectResult), "return a structured type")]
    [InlineData(nameof(UngovernedTools.JsonResult), "return a structured type")]
    [InlineData(nameof(UngovernedTools.ListResult), "return a structured type")]
    [InlineData(nameof(UngovernedTools.HandBuiltResult), "return a")]
    [InlineData(nameof(UngovernedTools.OpaqueMember), "opaque to projection")]
    [InlineData(nameof(UngovernedTools.NodeMember), "opaque to projection")]
    [InlineData(nameof(UngovernedTools.NestedOpaqueMember), "opaque to projection")]
    [InlineData(nameof(UngovernedTools.ExtensionDataMember), "[JsonExtensionData]")]
    [InlineData(nameof(UngovernedTools.PolymorphicMember), "polymorphic")]
    public void UngovernedTools_StopStartup(string method, string problem)
    {
        var info = typeof(UngovernedTools).GetMethod(method)!;
        var tool = McpServerTool.Create(info, (object?)null, new McpServerToolCreateOptions());

        var error = Assert.Throws<InvalidOperationException>(() => new ToolCatalog([tool], [new GovernedToolType(typeof(UngovernedTools))]));

        Assert.Contains(problem, error.Message, StringComparison.Ordinal);
    }

    /// <summary>Projection removes hidden properties in nested objects and collection items, for the right viewers.</summary>
    [Fact]
    public void Projection_ReachesEveryDepth()
    {
        var shape = ResultShape.For(typeof(Patient), McpJsonUtilities.DefaultOptions);
        JsonNode Sample() => JsonNode.Parse("""{"id":"P1","diagnosis":"x","visits":[{"date":"d","note":"n"},{"date":"e","note":"m"}],"contact":{"phone":"p","city":"c"}}""")!;

        var member = Sample();
        var clinician = Sample();
        var removedForMember = ResultProjector.Project(member, shape, "member", "external", reidentify: true).Removed;
        var removedForClinician = ResultProjector.Project(clinician, shape, "prescriber", "internal", reidentify: true).Removed;

        Assert.Equal(4, removedForMember);
        Assert.Equal("""{"id":"P1","visits":[{"date":"d"},{"date":"e"}],"contact":{"city":"c"}}""", member.ToJsonString());
        Assert.Equal(0, removedForClinician);
    }

    /// <summary>Identifiers leave only for a caller who may re-identify, at any depth, and stop being required (GR-07).</summary>
    [Fact]
    public void Identifiers_AreRemovedUnlessReidentified()
    {
        var shape = ResultShape.For(typeof(MemberView), McpJsonUtilities.DefaultOptions);
        JsonNode Sample() => JsonNode.Parse("""{"name":"Pat","plan":"gold","claims":[{"claimId":"C1","prescriber":"Dr Lee"}]}""")!;
        var plain = Sample();
        var reidentified = Sample();

        Assert.Equal(new ProjectionCounts(0, 2), ResultProjector.Project(plain, shape, "member", "internal", reidentify: false));
        Assert.Equal("""{"plan":"gold","claims":[{"claimId":"C1"}]}""", plain.ToJsonString());
        Assert.Equal(default, ResultProjector.Project(reidentified, shape, "member", "internal", reidentify: true));
        Assert.Contains("Pat", reidentified.ToJsonString(), StringComparison.Ordinal);

        var schema = JsonNode.Parse("""{"type":"object","required":["name","plan"]}""");
        ProjectionSchema.Relax(schema, shape);
        Assert.Equal("""["plan"]""", schema!["required"]!.ToJsonString());
    }

    /// <summary>An identifier's data class must be one the tool declares, so every grant acknowledges it (GR-07).</summary>
    [Fact]
    public void Identifiers_NeedTheirDataClassOnTheTool()
    {
        var tool = McpServerTool.Create(typeof(IdentifyingTools).GetMethod(nameof(IdentifyingTools.Lookup))!, (object?)null, new McpServerToolCreateOptions());

        var error = Assert.Throws<InvalidOperationException>(() => new ToolCatalog([tool], [new GovernedToolType(typeof(IdentifyingTools))]));

        Assert.Contains("[Identifier(\"demographics\")]", error.Message, StringComparison.Ordinal);
    }

    /// <summary>A prompt without governance or a description stops the connector (MS-F05).</summary>
    [Theory]
    [InlineData(nameof(UngovernedContext.NoGovernance), "[ContextGovernance] is required")]
    [InlineData(nameof(UngovernedContext.NoDescription), "a description is required")]
    public void UngovernedPrompts_StopStartup(string method, string problem)
    {
        var prompt = McpServerPrompt.Create(typeof(UngovernedContext).GetMethod(method)!, (object?)null, new McpServerPromptCreateOptions());

        var error = Assert.Throws<InvalidOperationException>(() => new ContextCatalog([prompt], [], [new GovernedContextType(typeof(UngovernedContext))], NoTools));

        Assert.Contains(problem, error.Message, StringComparison.Ordinal);
    }

    /// <summary>A resource template the gateway cannot check stops the connector (ADR-0010).</summary>
    [Fact]
    public void UncheckableResourceTemplates_StopStartup()
    {
        var resource = McpServerResource.Create(typeof(UngovernedContext).GetMethod(nameof(UngovernedContext.Wildcard))!, (object?)null, new McpServerResourceCreateOptions());

        var error = Assert.Throws<InvalidOperationException>(() => new ContextCatalog([], [resource], [new GovernedContextType(typeof(UngovernedContext))], NoTools));

        Assert.Contains("the URI template is not supported", error.Message, StringComparison.Ordinal);
    }

    /// <summary>Resource templates that can match the same URI stop the connector, so the resource authorized is the resource read.</summary>
    [Fact]
    public void OverlappingResourceTemplates_StopStartup()
    {
        McpServerResource Resource(string method) => McpServerResource.Create(typeof(OverlappingContext).GetMethod(method)!, (object?)null, new McpServerResourceCreateOptions());

        var error = Assert.Throws<InvalidOperationException>(() => new ContextCatalog(
            [], [Resource(nameof(OverlappingContext.ById)), Resource(nameof(OverlappingContext.ByName))], [new GovernedContextType(typeof(OverlappingContext))], NoTools));

        Assert.Contains("by_id, by_name: the URI templates overlap", error.Message, StringComparison.Ordinal);
        Assert.True(UriTemplateOverlap.Overlaps("claims://a/{x}.json", "claims://a/{y}"));
        Assert.True(UriTemplateOverlap.Overlaps("claims://a/{x}/b", "claims://a/c/{y}"));
        Assert.False(UriTemplateOverlap.Overlaps("claims://reference/status-codes/{code}", "claims://reference/other/{code}"));
        Assert.False(UriTemplateOverlap.Overlaps("claims://a/{x}", "claims://a/{x}/b"));
    }

    /// <summary>A prompt or resource may not declare a data class the connector's tools mark as identifiers: it is never de-identified (GR-07).</summary>
    [Fact]
    public void IdentifyingContext_StopsStartup()
    {
        var tool = McpServerTool.Create(typeof(IdentifiedTools).GetMethod(nameof(IdentifiedTools.Lookup))!, (object?)null, new McpServerToolCreateOptions());
        var tools = new ToolCatalog([tool], [new GovernedToolType(typeof(IdentifiedTools))]);
        var resource = McpServerResource.Create(typeof(IdentifyingContext).GetMethod(nameof(IdentifyingContext.Roster))!, (object?)null, new McpServerResourceCreateOptions());

        var error = Assert.Throws<InvalidOperationException>(() => new ContextCatalog([], [resource], [new GovernedContextType(typeof(IdentifyingContext))], tools));

        Assert.Contains("member_roster: data class 'demographics' marks identifiers", error.Message, StringComparison.Ordinal);
        _ = new ContextCatalog([], [resource], [new GovernedContextType(typeof(IdentifyingContext))], NoTools);
    }

    /// <summary>Projected properties are no longer required anywhere in the output schema.</summary>
    [Fact]
    public void Schemas_StopRequiringProjectedProperties()
    {
        var shape = ResultShape.For(typeof(Patient), McpJsonUtilities.DefaultOptions);
        var schema = JsonNode.Parse("""
            {"type":"object","required":["id","diagnosis","visits","contact"],"properties":{
              "visits":{"type":"array","items":{"type":"object","required":["date","note"]}},
              "contact":{"type":"object","required":["phone","city"]}}}
            """);

        ProjectionSchema.Relax(schema, shape);

        Assert.Equal("""["id","visits","contact"]""", schema!["required"]!.ToJsonString());
        Assert.Equal("""["date"]""", schema["properties"]!["visits"]!["items"]!["required"]!.ToJsonString());
        Assert.Equal("""["city"]""", schema["properties"]!["contact"]!["required"]!.ToJsonString());
    }

    /// <summary>The release-gate scan flags a connector that authorizes requests itself (MS-F10).</summary>
    [Fact]
    public void ConformanceScan_FindsOwnAuthorization()
    {
        using var connector = new ReferenceConnector();

        var violations = ConnectorConformance.Check(typeof(PrimitiveTests).Assembly, connector.Catalog);

        Assert.Contains(violations, v => v.Contains(nameof(HomeGrownAuthorization), StringComparison.Ordinal) && v.StartsWith("MS-F10", StringComparison.Ordinal));
        Assert.Empty(ConnectorConformance.Check(typeof(Program).Assembly, connector.Catalog));
    }

    /// <summary>The gateway certificate check cannot be turned off outside Development, nor left without a pin.</summary>
    [Fact]
    public void InsecureChannelSettings_AreRefused()
    {
        Assert.Throws<InvalidOperationException>(() => new GatewayChannelOptions { AllowWithoutCertificate = true }.Validate(isDevelopment: false));
        Assert.Throws<InvalidOperationException>(() => new GatewayChannelOptions().Validate(isDevelopment: false));
        Assert.Throws<InvalidOperationException>(() => new GatewayChannelOptions { Thumbprints = ["not-a-sha256"] }.Validate(isDevelopment: false));
        new GatewayChannelOptions { AllowWithoutCertificate = true }.Validate(isDevelopment: true);
    }

    /// <summary>Behind a TLS-terminating sidecar, the forwarded certificate hash of the last hop must be the gateway's.</summary>
    [Fact]
    public void ForwardedCertificates_ArePinned()
    {
        var pin = new string('a', 64);
        var channel = new McpServer.Sdk.Identity.GatewayChannel(Microsoft.Extensions.Options.Options.Create(new ConnectorOptions
        {
            Gateway = { CertificateSource = GatewayCertificateSource.ForwardedHeader, Thumbprints = [pin] },
        }));
        Microsoft.AspNetCore.Http.HttpContext Request(string? header, string peer = "127.0.0.1")
        {
            var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
            http.Connection.RemoteIpAddress = System.Net.IPAddress.Parse(peer);
            if (header is not null) http.Request.Headers["X-Forwarded-Client-Cert"] = header;
            return http;
        }

        var other = new string('b', 64);
        channel.Verify(Request($"By=spiffe://mesh/ns/x;Hash={pin};Subject=\"CN=gateway\""));
        channel.Verify(Request($"By=spiffe://mesh/ns/x;Subject=\"CN=gateway,O=a;b\";Hash={pin}", peer: "::1"));
        Assert.Throws<McpServerDenial>(() => channel.Verify(Request($"Hash={pin},Hash={other}")));
        Assert.Throws<McpServerDenial>(() => channel.Verify(Request(null)));
        Assert.Throws<McpServerDenial>(() => channel.Verify(Request($"Hash={pin}", peer: "10.0.0.7")));
        Assert.Throws<McpServerDenial>(() => channel.Verify(Request($"Hash={other};Subject=\"x,Hash={pin};y\"")));
        Assert.Throws<McpServerDenial>(() => channel.Verify(Request($"Hash={pin};Subject=\"unterminated")));
    }

    /// <summary>A connector cannot target a third party's injected credential, or skip its audience.</summary>
    [Fact]
    public void InvalidConnectorSettings_AreRefused()
    {
        var valid = new ConnectorOptions { Key = "k", Name = "n", Audience = "api://k", OwnerEmail = "o@example.test", Gateway = { AllowWithoutCertificate = true } };
        valid.Validate(isDevelopment: true);

        Assert.Throws<InvalidOperationException>(() => new ConnectorOptions { Key = "k", Name = "n", OwnerEmail = "o@example.test" }.Validate(true));
        Assert.Throws<InvalidOperationException>(() => new ConnectorOptions { Key = "k", Name = "n", Audience = "a", OwnerEmail = "o", Forwarding = "gateway-injected", Gateway = { AllowWithoutCertificate = true } }.Validate(true));
    }

    /// <summary>Log redaction is not a connector's choice (MS-12).</summary>
    [Fact]
    public void LogRedaction_CannotBeTurnedOff()
    {
        using var connector = new ReferenceConnector();
        connector.Settings["Telemetry:RedactLogs"] = "false";

        var error = Assert.ThrowsAny<Exception>(() => connector.CreateClient());

        Assert.Contains("cannot be turned off", error.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A regulated value never prints, but serializes as itself toward a domain system.</summary>
    [Fact]
    public void SensitiveValues_NeverPrint()
    {
        var name = new Sensitive<string>("Pat Member");
        var record = new { Name = name };

        Assert.Equal("[REDACTED]", name.ToString());
        Assert.Equal("[REDACTED]", $"{name}");
        Assert.Equal("""{"Name":"Pat Member"}""", JsonSerializer.Serialize(record));
        Assert.Equal("Pat Member", JsonSerializer.Deserialize<Sensitive<string>>("\"Pat Member\"").Value);
    }

    /// <summary>Every refusal reason belongs to one of the four error-contract classes (MS-F06).</summary>
    [Fact]
    public void EveryReason_HasAClass()
    {
        var reasons = typeof(McpServerReasons).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetValue(null)!)
            .Where(r => r != McpServerReasons.ToolFailed);

        Assert.All(reasons, r => Assert.NotEqual(McpServerReasonClasses.Internal, McpServerReasonClasses.ClassOf(r)));
    }

    /// <summary>
    /// Tools that are not fully governed.
    /// </summary>
    public sealed class UngovernedTools
    {
        /// <summary>No governance.</summary>
        [McpServerTool(Name = "no_governance", UseStructuredContent = true), Description("d")]
        public static Result NoGovernance() => new("x");

        /// <summary>No scope.</summary>
        [McpServerTool(Name = "no_scope", UseStructuredContent = true), Description("d")]
        [ToolGovernance(["claims"], "", writes: false, idempotent: true, callsPerMinute: 1)]
        public static Result NoScope() => new("x");

        /// <summary>No limit.</summary>
        [McpServerTool(Name = "no_limit", UseStructuredContent = true), Description("d")]
        [ToolGovernance(["claims"], "s", writes: false, idempotent: true, callsPerMinute: 0)]
        public static Result NoLimit() => new("x");

        /// <summary>No structured output.</summary>
        [McpServerTool(Name = "unstructured"), Description("d")]
        [ToolGovernance(["claims"], "s", writes: false, idempotent: true, callsPerMinute: 1)]
        public static Result Unstructured() => new("x");

        /// <summary>A text result.</summary>
        [McpServerTool(Name = "text_result", UseStructuredContent = true), Description("d")]
        [ToolGovernance(["claims"], "s", writes: false, idempotent: true, callsPerMinute: 1)]
        public static string TextResult() => "x";

        /// <summary>An untyped result.</summary>
        [McpServerTool(Name = "object_result", UseStructuredContent = true), Description("d")]
        [ToolGovernance(["claims"], "s", writes: false, idempotent: true, callsPerMinute: 1)]
        public static object ObjectResult() => new Result("x");

        /// <summary>A raw JSON result.</summary>
        [McpServerTool(Name = "json_result", UseStructuredContent = true), Description("d")]
        [ToolGovernance(["claims"], "s", writes: false, idempotent: true, callsPerMinute: 1)]
        public static JsonElement JsonResult() => JsonDocument.Parse("{}").RootElement;

        /// <summary>A collection at the root (wrapped by the MCP SDK, so its item rules would not apply).</summary>
        [McpServerTool(Name = "list_result", UseStructuredContent = true), Description("d")]
        [ToolGovernance(["claims"], "s", writes: false, idempotent: true, callsPerMinute: 1)]
        public static List<Result> ListResult() => [];

        /// <summary>A hand-built MCP result.</summary>
        [McpServerTool(Name = "hand_built_result", UseStructuredContent = true), Description("d")]
        [ToolGovernance(["claims"], "s", writes: false, idempotent: true, callsPerMinute: 1)]
        public static ModelContextProtocol.Protocol.CallToolResult HandBuiltResult() => new();

        /// <summary>An untyped member.</summary>
        [McpServerTool(Name = "opaque_member", UseStructuredContent = true), Description("d")]
        [ToolGovernance(["claims"], "s", writes: false, idempotent: true, callsPerMinute: 1)]
        public static OpaqueResult OpaqueMember() => new("x", null);

        /// <summary>A JSON node member.</summary>
        [McpServerTool(Name = "node_member", UseStructuredContent = true), Description("d")]
        [ToolGovernance(["claims"], "s", writes: false, idempotent: true, callsPerMinute: 1)]
        public static NodeResult NodeMember() => new(null);

        /// <summary>An untyped value deep in a collection.</summary>
        [McpServerTool(Name = "nested_opaque_member", UseStructuredContent = true), Description("d")]
        [ToolGovernance(["claims"], "s", writes: false, idempotent: true, callsPerMinute: 1)]
        public static NestedOpaqueResult NestedOpaqueMember() => new([]);

        /// <summary>Extension data.</summary>
        [McpServerTool(Name = "extension_data_member", UseStructuredContent = true), Description("d")]
        [ToolGovernance(["claims"], "s", writes: false, idempotent: true, callsPerMinute: 1)]
        public static ExtensionResult ExtensionDataMember() => new() { Value = "x" };

        /// <summary>A polymorphic member.</summary>
        [McpServerTool(Name = "polymorphic_member", UseStructuredContent = true), Description("d")]
        [ToolGovernance(["claims"], "s", writes: false, idempotent: true, callsPerMinute: 1)]
        public static PolymorphicResult PolymorphicMember() => new(new DerivedPart("x"));
    }

    /// <summary>A result with an untyped member.</summary>
    /// <param name="Value">Value.</param>
    /// <param name="Extra">Untyped.</param>
    public sealed record OpaqueResult(string Value, object? Extra);

    /// <summary>A result with a JSON node member.</summary>
    /// <param name="Raw">Raw JSON.</param>
    public sealed record NodeResult(JsonObject? Raw);

    /// <summary>A result with untyped values in a dictionary.</summary>
    /// <param name="Rows">Rows.</param>
    public sealed record NestedOpaqueResult(List<Dictionary<string, object>> Rows);

    /// <summary>A result with extension data.</summary>
    public sealed class ExtensionResult
    {
        /// <summary>Value.</summary>
        public string Value { get; set; } = string.Empty;

        /// <summary>Anything else.</summary>
        [System.Text.Json.Serialization.JsonExtensionData]
        public Dictionary<string, JsonElement>? Rest { get; set; }
    }

    /// <summary>A result with a polymorphic member.</summary>
    /// <param name="Part">Part.</param>
    public sealed record PolymorphicResult(BasePart Part);

    /// <summary>A polymorphic base.</summary>
    [System.Text.Json.Serialization.JsonDerivedType(typeof(DerivedPart), "derived")]
    public abstract record BasePart;

    /// <summary>A derived part.</summary>
    /// <param name="Secret">Only on the derived type.</param>
    public sealed record DerivedPart(string Secret) : BasePart;

    /// <summary>A result.</summary>
    /// <param name="Value">Value.</param>
    public sealed record Result(string Value);

    /// <summary>A nested result with projection rules.</summary>
    /// <param name="Id">Id.</param>
    /// <param name="Diagnosis">Clinicians only.</param>
    /// <param name="Visits">Visits.</param>
    /// <param name="Contact">Contact.</param>
    public sealed record Patient(string Id, [property: VisibleTo("prescriber")] string Diagnosis, List<Visit> Visits, Contact Contact);

    /// <summary>A visit.</summary>
    /// <param name="Date">Date.</param>
    /// <param name="Note">Staff only.</param>
    public sealed record Visit(string Date, [property: VisibleTo(Audience = "internal")] string Note);

    /// <summary>A contact.</summary>
    /// <param name="Phone">Staff only.</param>
    /// <param name="City">City.</param>
    public sealed record Contact([property: VisibleTo(Audience = "internal")] string Phone, string City);

    /// <summary>A member, with identifiers.</summary>
    /// <param name="Name">Identifier.</param>
    /// <param name="Plan">Plan.</param>
    /// <param name="Claims">Claims.</param>
    public sealed record MemberView([property: Identifier("demographics")] string Name, string Plan, List<MemberClaim> Claims);

    /// <summary>A member's claim.</summary>
    /// <param name="ClaimId">Claim.</param>
    /// <param name="Prescriber">Identifier.</param>
    public sealed record MemberClaim(string ClaimId, [property: Identifier("demographics")] string Prescriber);

    /// <summary>A tool returning identifiers whose data class it does not declare.</summary>
    public sealed class IdentifyingTools
    {
        /// <summary>Looks up a member.</summary>
        /// <returns>The member.</returns>
        [McpServerTool(Name = "member_lookup", UseStructuredContent = true)]
        [Description("Looks up a member.")]
        [ToolGovernance(["claims"], "claims.read", writes: false, idempotent: true, callsPerMinute: 10)]
        public static MemberView Lookup() => new("Pat", "gold", []);
    }

    /// <summary>A tool returning identifiers of a data class it declares.</summary>
    public sealed class IdentifiedTools
    {
        /// <summary>Looks up a member.</summary>
        /// <returns>The member.</returns>
        [McpServerTool(Name = "member_lookup", UseStructuredContent = true)]
        [Description("Looks up a member.")]
        [ToolGovernance(["claims", "demographics"], "claims.read", writes: false, idempotent: true, callsPerMinute: 10)]
        public static MemberView Lookup() => new("Pat", "gold", []);
    }

    /// <summary>A resource serving a data class the connector's tools mark as identifiers.</summary>
    public sealed class IdentifyingContext
    {
        /// <summary>Every member.</summary>
        /// <returns>Text.</returns>
        [McpServerResource(UriTemplate = "claims://members/roster", Name = "member_roster")]
        [Description("Every member.")]
        [ContextGovernance(["demographics"], "claims.read", 10)]
        public static string Roster() => "x";
    }

    /// <summary>Resource templates matching the same URIs.</summary>
    public sealed class OverlappingContext
    {
        /// <summary>By id.</summary>
        /// <param name="id">Id.</param>
        /// <returns>Text.</returns>
        [McpServerResource(UriTemplate = "claims://files/{id}", Name = "by_id")]
        [Description("A file by id.")]
        [ContextGovernance(["claims"], "claims.read", 10)]
        public static string ById(string id) => id;

        /// <summary>By name.</summary>
        /// <param name="name">Name.</param>
        /// <returns>Text.</returns>
        [McpServerResource(UriTemplate = "claims://files/{name}", Name = "by_name")]
        [Description("A file by name.")]
        [ContextGovernance(["claims"], "claims.read", 10)]
        public static string ByName(string name) => name;
    }

    /// <summary>Prompts and resources that must not start.</summary>
    public sealed class UngovernedContext
    {
        /// <summary>No governance.</summary>
        /// <returns>Text.</returns>
        [McpServerPrompt(Name = "no_governance")]
        [Description("No governance.")]
        public static string NoGovernance() => "x";

        /// <summary>No description.</summary>
        /// <returns>Text.</returns>
        [McpServerPrompt(Name = "no_description")]
        [ContextGovernance(["claims"], "claims.read", 10)]
        public static string NoDescription() => "x";

        /// <summary>A template with a multi-segment variable.</summary>
        /// <param name="path">Path.</param>
        /// <returns>Text.</returns>
        [McpServerResource(UriTemplate = "claims://files/{+path}", Name = "wildcard")]
        [Description("Any file.")]
        [ContextGovernance(["claims"], "claims.read", 10)]
        public static string Wildcard(string path) => path;
    }

    /// <summary>What a connector must not do: authorize requests itself.</summary>
    public sealed class HomeGrownAuthorization : IAuthorizationHandler
    {
        /// <inheritdoc />
        public Task HandleAsync(AuthorizationHandlerContext context) => Task.CompletedTask;
    }
}
