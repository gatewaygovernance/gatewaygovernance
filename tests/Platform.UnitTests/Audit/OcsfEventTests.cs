using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Platform.Audit;
using Platform.Audit.Ocsf;
using Platform.Audit.Transports;
using Platform.Identity;

namespace Platform.UnitTests.Audit;

/// <summary>
/// The SIEM sink's OCSF format: every audit event type maps to an event that validates against the official OCSF 1.9.0
/// JSON Schema of its class (Audit/Ocsf/*.schema.json, exported from schema.ocsf.io with the security_control,
/// ai_operation and trace profiles), and the mapping keeps what a SIEM needs without adding content.
/// </summary>
public sealed class OcsfEventTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 12, 10, 30, 0, TimeSpan.Zero);
    private static readonly Guid Agent = Guid.Parse("7d0c6f5e-3f7c-4a8b-9a51-6a2f1c0d9e11");

    private static readonly Dictionary<int, JsonSchema> Schemas = new()
    {
        [3002] = Load("authentication"),
        [2004] = Load("detection_finding"),
        [3004] = Load("entity_management"),
        [6003] = Load("api_activity"),
    };

    /// <summary>One sample per event type and per decision path.</summary>
    public static TheoryData<string, AuditEvent, int> Samples => new()
    {
        { "tool call allowed", Mcp(AuditDecisions.Allow) with { Method = "tools/call", Tool = "claims.lookup", DataClasses = ["phi"], Persona = "nurse" }, 6003 },
        { "tool list", Mcp(AuditDecisions.Allow) with { Method = "tools/list" }, 6003 },
        { "tool not granted", Mcp(AuditDecisions.Deny) with { Method = "tools/call", Tool = "claims.update", Reason = "not_granted" }, 6003 },
        { "unauthenticated", new AuditEvent { Timestamp = At, Source = "mcp-gateway", EventType = AuditEventTypes.McpRequest, Decision = AuditDecisions.Deny, Reason = IdentityReasons.TokenInvalid, SourceAddress = "10.20.1.7" }, 3002 },
        { "anonymous call", new AuditEvent { Timestamp = At, Source = "mcp-gateway", EventType = AuditEventTypes.McpRequest, Decision = AuditDecisions.Error, Reason = "policy_unavailable" }, 6003 },
        { "result redacted", Mcp(AuditDecisions.Allow) with { Method = "tools/call", Tool = "claims.lookup", InspectionOutcome = "redacted", InspectionViolations = new Dictionary<string, int> { ["member_id"] = 2 }, RedactedSpans = 2 }, 2004 },
        { "guardrail block", Mcp(AuditDecisions.Deny) with { EventType = AuditEventTypes.GuardrailDecision, Reason = "prompt_injection" }, 2004 },
        { "model call", Llm(AuditDecisions.Allow) with { InputTokens = 1200, OutputTokens = 300, Cost = 0.0042m, Currency = "USD" }, 6003 },
        { "budget exhausted", Llm(AuditDecisions.Deny) with { Reason = "budget_exhausted" }, 6003 },
        { "virtual key refused", Llm(AuditDecisions.Deny) with { Reason = "credential_invalid", CredentialKind = "virtual_key", CredentialId = "fp:1a2b" }, 3002 },
        { "rate limited", Llm(AuditDecisions.Throttle) with { Reason = "rate_limited" }, 6003 },
        { "model not allowed", Llm(AuditDecisions.Deny) with { Reason = "model_not_allowed" }, 6003 },
        { "prompt blocked", Llm(AuditDecisions.Deny) with { Reason = "prompt_blocked", InspectionViolations = new Dictionary<string, int> { ["prompt_injection"] = 1 } }, 2004 },
        { "data class mismatch", Llm(AuditDecisions.Deny) with { Reason = "data_class_mismatch", DataClasses = ["phi"] }, 2004 },
        { "registry change", Registry(AuditEventTypes.RegistryChange, "created", "Agent") with { After = """{"name":"claims-assistant","state":"active"}""" }, 3004 },
        { "credential revoked", Registry(AuditEventTypes.IdentityLifecycle, "credential.revoked", "AgentLifecycle") with { Before = "not json" }, 3004 },
        { "controls effective", new AuditEvent { Timestamp = At, Source = "llm-gateway", EventType = AuditEventTypes.ControlsEffective, Decision = AuditDecisions.Allow, After = """{"inspection":"enforce"}""" }, 6003 },
        { "context read", Mcp(AuditDecisions.Allow) with { EventType = AuditEventTypes.AgentContext, Reason = "read", Method = null }, 6003 },
        { "trace export", new AuditEvent { Timestamp = At, Source = "observability", EventType = AuditEventTypes.ObservabilityAccess, Decision = AuditDecisions.Allow, Operation = "trace.export", SubjectId = "oid-operator" }, 6003 },
        { "server tool call", Mcp(AuditDecisions.Allow) with { Source = "claims-server", EventType = AuditEventTypes.McpServerCall, Tool = "claims.lookup" }, 6003 },
        { "handoff", Mcp(AuditDecisions.Allow) with { EventType = AuditEventTypes.AgentHandoff, Reason = "handoff.created", Method = null }, 6003 },
        { "break glass", Mcp(AuditDecisions.Allow) with { Method = "tools/call", Tool = "claims.update", BreakGlass = true, Reason = "break_glass:INC-123" }, 6003 },
    };

    /// <summary>Every sample maps to the expected class and validates against that class's OCSF schema.</summary>
    [Theory]
    [MemberData(nameof(Samples))]
    public void Event_ValidatesAgainstItsOcsfClass(string name, AuditEvent auditEvent, int classUid)
    {
        var ocsf = OcsfEvent.From(auditEvent);

        Assert.Equal(classUid, ocsf["class_uid"]!.GetValue<int>());
        Assert.Equal(classUid * 100L + ocsf["activity_id"]!.GetValue<int>(), ocsf["type_uid"]!.GetValue<long>());
        var errors = Validate(Schemas[classUid], ocsf);
        Assert.True(errors.Count == 0, $"{name}: {string.Join("; ", errors)}\n{ocsf.ToJsonString()}");
    }

    /// <summary>Metadata names the OCSF version, the product, the reporting component, the event and the trace.</summary>
    [Fact]
    public void Metadata_IdentifiesTheEventAndItsSource()
    {
        var auditEvent = Mcp(AuditDecisions.Allow) with { Method = "tools/call" };
        var metadata = OcsfEvent.From(auditEvent)["metadata"]!;

        Assert.Equal(OcsfEvent.SchemaVersion, metadata["version"]!.GetValue<string>());
        Assert.Equal("mcp-gateway", metadata["product"]!["feature"]!["name"]!.GetValue<string>());
        Assert.Equal(auditEvent.EventId.ToString(), metadata["uid"]!.GetValue<string>());
        Assert.Equal("4bf92f3577b34da6a3ce929d0e0e4736", metadata["correlation_uid"]!.GetValue<string>());
        Assert.Equal(["security_control", "ai_operation", "trace"], metadata["profiles"]!.AsArray().Select(p => p!.GetValue<string>()));
    }

    /// <summary>A refused credential is an unauthorized logon of medium severity.</summary>
    [Fact]
    public void RefusedCredential_IsUnauthorizedLogon()
    {
        var ocsf = OcsfEvent.From(Llm(AuditDecisions.Deny) with { Reason = "credential_invalid" });

        Assert.Equal("Logon", ocsf["activity_name"]!.GetValue<string>());
        Assert.Equal(26, ocsf["disposition_id"]!.GetValue<int>());
        Assert.Equal(3, ocsf["severity_id"]!.GetValue<int>());
        Assert.Equal(2, ocsf["status_id"]!.GetValue<int>());
    }

    /// <summary>A redacted result is a high-severity alert: the call was allowed but modified, and the finding lists the
    /// kinds of violation with their counts kept in unmapped.</summary>
    [Fact]
    public void RedactedResult_IsModifiedFindingAlert()
    {
        var ocsf = OcsfEvent.From(Mcp(AuditDecisions.Allow) with
        {
            Method = "tools/call",
            Tool = "claims.lookup",
            InspectionOutcome = "redacted",
            InspectionViolations = new Dictionary<string, int> { ["member_id"] = 2, ["ssn"] = 1 },
        });

        Assert.Equal(4, ocsf["action_id"]!.GetValue<int>());
        Assert.Equal(11, ocsf["disposition_id"]!.GetValue<int>());
        Assert.Equal(4, ocsf["severity_id"]!.GetValue<int>());
        Assert.True(ocsf["is_alert"]!.GetValue<bool>());
        Assert.Equal(["member_id", "ssn"], ocsf["finding_info"]!["types"]!.AsArray().Select(t => t!.GetValue<string>()));
        Assert.Equal(2, ocsf["unmapped"]!["inspectionViolations"]!["member_id"]!.GetValue<int>());
    }

    /// <summary>A registry change is an entity change carrying its before and after images.</summary>
    [Fact]
    public void RegistryChange_CarriesTheEntityImages()
    {
        var ocsf = OcsfEvent.From(Registry(AuditEventTypes.RegistryChange, "deleted", "Agent") with { Before = """{"name":"old"}""" });

        Assert.Equal("Delete", ocsf["activity_name"]!.GetValue<string>());
        Assert.Equal("old", ocsf["entity"]!["data"]!["before"]!["name"]!.GetValue<string>());
        Assert.Equal("oid-admin", ocsf["actor"]!["user"]!["uid"]!.GetValue<string>());
    }

    /// <summary>A model call carries the agent and model through the ai_operation profile.</summary>
    [Fact]
    public void ModelCall_NamesAgentAndModel()
    {
        var ocsf = OcsfEvent.From(Llm(AuditDecisions.Allow));

        Assert.Equal(Agent.ToString(), ocsf["ai_agent"]!["uid"]!.GetValue<string>());
        Assert.Equal("gpt-4.1-mini", ocsf["ai_model"]!["name"]!.GetValue<string>());
        Assert.Equal("azure-openai", ocsf["ai_model"]!["ai_provider"]!.GetValue<string>());
    }

    /// <summary>Fields with an OCSF attribute are not repeated in unmapped; the rest are, and empty ones are left out.</summary>
    [Fact]
    public void Unmapped_HoldsOnlyTheRest()
    {
        var unmapped = OcsfEvent.From(Mcp(AuditDecisions.Allow) with { Method = "tools/call", Persona = "nurse", DataClasses = ["phi"] })["unmapped"]!.AsObject();

        Assert.Equal("nurse", unmapped["persona"]!.GetValue<string>());
        Assert.Equal("phi", unmapped["dataClasses"]![0]!.GetValue<string>());
        Assert.False(unmapped.ContainsKey("eventId"));
        Assert.False(unmapped.ContainsKey("tool"));
        Assert.False(unmapped.ContainsKey("breakGlass"));
        Assert.False(unmapped.ContainsKey("observedDataClasses"));
    }

    /// <summary>The credential refusals the identity layer reports are mapped to Authentication.</summary>
    [Theory]
    [InlineData(IdentityReasons.TokenInvalid)]
    [InlineData(IdentityReasons.TokenReplayed)]
    [InlineData(IdentityReasons.IssuerNotTrusted)]
    [InlineData(IdentityReasons.AssuranceInsufficient)]
    public void IdentityReasons_AreAuthenticationFailures(string reason)
    {
        Assert.Contains(reason, OcsfClass.AuthenticationFailures);
    }

    /// <summary>The audit record stays native: a fail-closed sink refuses another format.</summary>
    [Fact]
    public void FailClosedSink_RefusesOcsf()
    {
        var options = new EventSinkOptions { Transport = EventTransportKind.InMemory, Format = EventFormat.Ocsf };

        var error = Assert.Throws<InvalidOperationException>(() => options.Validate("Audit"));
        Assert.Contains("native format", error.Message);
        options.FailClosed = false;
        options.Validate("Siem");
    }

    /// <summary>The webhook posts the batch as a JSON array of OCSF events.</summary>
    [Fact]
    public async Task Webhook_PostsOcsfArray()
    {
        var handler = new CapturingHandler();
        var options = new EventSinkOptions { Transport = EventTransportKind.Http, HttpEndpoint = "https://siem.example.com/ingest", Format = EventFormat.Ocsf, FailClosed = false };
        await using var transport = new HttpEventTransport(options, new HttpClient(handler));

        await transport.SendAsync([Mcp(AuditDecisions.Deny) with { Method = "tools/call", Reason = "not_granted" }, Llm(AuditDecisions.Allow)], CancellationToken.None);

        var body = JsonNode.Parse(handler.Body!)!.AsArray();
        Assert.Equal(2, body.Count);
        Assert.All(body, e => Assert.Equal(OcsfEvent.SchemaVersion, e!["metadata"]!["version"]!.GetValue<string>()));
        Assert.Equal("application/json", handler.ContentType);
    }

    /// <summary>An MCP gateway request by an agent for a person.</summary>
    private static AuditEvent Mcp(string decision) => new()
    {
        Timestamp = At,
        Source = "mcp-gateway",
        EventType = AuditEventTypes.McpRequest,
        Decision = decision,
        TraceId = "4bf92f3577b34da6a3ce929d0e0e4736",
        AgentId = Agent,
        AgentPrincipal = "spn:claims-assistant",
        SubjectId = "oid-nurse-17",
        ServerKey = "claims",
        ServerVersion = "2.3.0",
        DurationMs = 41.7,
    };

    /// <summary>An LLM gateway model call.</summary>
    private static AuditEvent Llm(string decision) => Mcp(decision) with
    {
        Source = "llm-gateway",
        EventType = AuditEventTypes.LlmRequest,
        ServerKey = null,
        ServerVersion = null,
        Operation = "chat.completions",
        Model = "gpt-4.1-mini",
        ModelVersion = "2025-04-14",
        ProviderBinding = "azure-openai",
        UpstreamModel = "gpt-4.1-mini-2025-04-14",
    };

    /// <summary>A registry trail entry.</summary>
    private static AuditEvent Registry(string eventType, string action, string entityType) => new()
    {
        Timestamp = At,
        Source = "registry",
        EventType = eventType,
        Decision = AuditDecisions.Allow,
        Reason = action,
        ActorId = "oid-admin",
        EntityType = entityType,
        EntityId = Agent.ToString(),
        ChainSequence = 42,
        ChainHash = "ab12",
    };

    /// <summary>
    /// Loads a vendored OCSF class schema. Its <c>$id</c> is dropped and a per-load base URI used instead, because the
    /// library's global registry refuses a second schema under the same id (each theory case may load the class).
    /// </summary>
    private static JsonSchema Load(string name)
    {
        var schema = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Audit", "Ocsf", $"{name}.schema.json")))!.AsObject();
        schema.Remove("$id");
        return JsonSchema.FromText(schema.ToJsonString(), baseUri: new Uri($"https://ocsf.test/{name}/{Guid.NewGuid():N}"));
    }

    /// <summary>Evaluates an event and lists the failing locations.</summary>
    private static List<string> Validate(JsonSchema schema, JsonObject instance)
    {
        using var document = JsonDocument.Parse(instance.ToJsonString());
        var results = schema.Evaluate(document.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
        return results.IsValid
            ? []
            : (results.Details ?? []).Where(d => d.Errors is { Count: > 0 })
                .SelectMany(d => d.Errors!.Select(error => $"{d.InstanceLocation}: {error.Key} {error.Value}"))
                .Distinct(StringComparer.Ordinal)
                .ToList();
    }

    /// <summary>Captures the posted body.</summary>
    private sealed class CapturingHandler : HttpMessageHandler
    {
        /// <summary>The posted body.</summary>
        public string? Body { get; private set; }

        /// <summary>The posted media type.</summary>
        public string? ContentType { get; private set; }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            ContentType = request.Content.Headers.ContentType?.MediaType;
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        }
    }
}
