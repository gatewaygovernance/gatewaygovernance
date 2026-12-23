using System.Text.Json;
using System.Text.Json.Nodes;
using Platform.Audit.Transports;

namespace Platform.Audit.Ocsf;

/// <summary>
/// Maps an <see cref="AuditEvent"/> to an OCSF 1.9.0 event (https://schema.ocsf.io), for SIEMs that normalize to the
/// Open Cybersecurity Schema Framework. One audit event becomes one OCSF event of the class that describes it best
/// (<see cref="OcsfClass"/>), with the <c>security_control</c> profile (action and disposition), and <c>ai_operation</c>
/// and <c>trace</c> where the class takes them. Fields OCSF has no place for stay under <c>unmapped</c> with their
/// <c>audit-event.v1</c> names, so the SIEM sees everything the audit record holds; like the audit record, the event
/// carries no tool arguments, results, prompts or tokens.
/// </summary>
public static class OcsfEvent
{
    /// <summary>The OCSF schema version events conform to.</summary>
    public const string SchemaVersion = "1.9.0";

    /// <summary>Product and vendor name in <c>metadata.product</c>.</summary>
    public const string Product = "GatewayGovernance";

    /// <summary>Native fields carried in OCSF attributes; every other non-empty field goes to <c>unmapped</c>.</summary>
    private static readonly HashSet<string> Mapped = new(StringComparer.Ordinal)
    {
        "schemaVersion", "eventId", "timestamp", "source", "eventType", "decision", "reason", "traceId", "agentId",
        "agentPrincipal", "subjectId", "method", "tool", "serverKey", "serverVersion", "sourceAddress", "durationMs",
        "actorId", "entityType", "entityId", "before", "after", "model", "modelVersion", "providerBinding",
        "upstreamModel", "isSecurityRelevant",
    };

    /// <summary>
    /// Maps one audit event.
    /// </summary>
    /// <param name="e">Audit event.</param>
    /// <returns>The OCSF event.</returns>
    public static JsonObject From(AuditEvent e)
    {
        var ocsfClass = OcsfClass.Of(e);
        var (activityId, activityName) = ocsfClass.ActivityOf(e);
        var (severityId, severity) = SeverityOf(e, ocsfClass);
        var (actionId, action) = ActionOf(e);
        var (dispositionId, disposition) = DispositionOf(e, ocsfClass);
        var allowed = e.Decision == AuditDecisions.Allow;
        var ocsf = new JsonObject
        {
            ["class_uid"] = ocsfClass.Uid,
            ["class_name"] = ocsfClass.Name,
            ["category_uid"] = ocsfClass.CategoryUid,
            ["category_name"] = ocsfClass.CategoryName,
            ["activity_id"] = activityId,
            ["activity_name"] = activityName,
            ["type_uid"] = ocsfClass.Uid * 100L + activityId,
            ["type_name"] = $"{ocsfClass.Name}: {activityName}",
            ["time"] = e.Timestamp.ToUnixTimeMilliseconds(),
            ["timezone_offset"] = (int)e.Timestamp.Offset.TotalMinutes,
            ["severity_id"] = severityId,
            ["severity"] = severity,
            ["status_id"] = allowed ? 1 : 2,
            ["status"] = allowed ? "Success" : "Failure",
            ["action_id"] = actionId,
            ["action"] = action,
            ["disposition_id"] = dispositionId,
            ["disposition"] = disposition,
            ["is_alert"] = ocsfClass == OcsfClass.DetectionFinding || e.BreakGlass,
            ["message"] = e.Reason is null ? $"{e.EventType} {e.Decision}" : $"{e.EventType} {e.Decision} ({e.Reason})",
        };
        ocsf.With("status_code", e.Reason)
            .With("duration", e.DurationMs is { } ms ? (long)Math.Round(ms) : null);
        if (ocsfClass != OcsfClass.DetectionFinding)
        {
            ocsf.With("actor", Actor(e) ?? (ocsfClass == OcsfClass.ApiActivity ? new JsonObject { ["user"] = Unauthenticated() } : null));
        }

        AddClassAttributes(ocsf, ocsfClass, e);
        var profiles = new List<string> { "security_control" };
        if (ocsfClass.SupportsAiOperation && AddAiOperation(ocsf, e)) profiles.Add("ai_operation");
        if (ocsfClass.SupportsTrace && e.TraceId is not null)
        {
            ocsf["trace"] = new JsonObject { ["uid"] = e.TraceId };
            profiles.Add("trace");
        }

        ocsf["metadata"] = Metadata(e, profiles);
        // A finding has no actor attribute: the agent is a resource in the Actor role, and the person stays in unmapped.
        ocsf.With("unmapped", Unmapped(e, ocsfClass == OcsfClass.DetectionFinding ? "subjectId" : null));
        return ocsf;
    }

    /// <summary>
    /// Adds the attributes the class requires or recommends.
    /// </summary>
    private static void AddClassAttributes(JsonObject ocsf, OcsfClass ocsfClass, AuditEvent e)
    {
        if (ocsfClass == OcsfClass.Authentication)
        {
            ocsf["user"] = User(e.SubjectId ?? e.AgentPrincipal) ?? Unauthenticated();
            ocsf["auth_protocol_id"] = 6;
            ocsf["auth_protocol"] = "OAUTH 2.0";
            ocsf["service"] = new JsonObject { ["name"] = e.Source };
            ocsf.With("src_endpoint", e.SourceAddress is null ? null : new JsonObject { ["ip"] = e.SourceAddress });
        }
        else if (ocsfClass == OcsfClass.DetectionFinding)
        {
            ocsf["finding_info"] = FindingInfo(e);
            ocsf.With("resources", Resources(e, withAgent: true));
        }
        else if (ocsfClass == OcsfClass.EntityManagement)
        {
            ocsf["entity"] = new JsonObject { ["type_id"] = 99 }
                .With("uid", e.EntityId)
                .With("type", e.EntityType)
                .With("name", e.EntityId is null ? e.EntityType ?? "unknown" : null)
                .With("data", e.Before is null && e.After is null ? null : new JsonObject().With("before", ParseJson(e.Before)).With("after", ParseJson(e.After)));
            ocsf.With("comment", e.Reason);
        }
        else
        {
            ocsf["api"] = new JsonObject
            {
                ["operation"] = e.Method ?? e.Operation ?? e.EventType,
                ["service"] = new JsonObject { ["name"] = e.ServerKey ?? e.Source }.With("version", e.ServerVersion),
            };
            ocsf["src_endpoint"] = e.SourceAddress is null
                ? new JsonObject { ["name"] = e.AgentPrincipal ?? e.SubjectId ?? "unknown" }
                : new JsonObject { ["ip"] = e.SourceAddress };
            ocsf.With("resources", Resources(e, withAgent: false));
        }
    }

    /// <summary>
    /// Adds <c>ai_agent</c> and <c>ai_model</c> (the <c>ai_operation</c> profile) when the event names an agent or model.
    /// </summary>
    /// <returns>Whether anything was added.</returns>
    private static bool AddAiOperation(JsonObject ocsf, AuditEvent e)
    {
        if (e.AgentId is not null || e.AgentPrincipal is not null)
        {
            ocsf["ai_agent"] = new JsonObject().With("uid", e.AgentId?.ToString()).With("name", e.AgentPrincipal);
        }

        if (e.Model is not null)
        {
            ocsf["ai_model"] = new JsonObject { ["name"] = e.Model, ["ai_provider"] = e.ProviderBinding ?? "unknown" }
                .With("version", e.ModelVersion)
                .With("uid", e.UpstreamModel);
        }

        return ocsf.ContainsKey("ai_agent") || ocsf.ContainsKey("ai_model");
    }

    /// <summary>
    /// The person the call was made for (or the registry's acting user), and the agent as the acting application.
    /// </summary>
    private static JsonObject? Actor(AuditEvent e)
    {
        var actor = new JsonObject()
            .With("user", e.SubjectId is not null ? User(e.SubjectId)!.With("type_id", 1).With("type", "User") : User(e.ActorId))
            .With("app_uid", e.AgentId?.ToString())
            .With("app_name", e.AgentPrincipal);
        return actor.Count > 0 ? actor : null;
    }

    /// <summary>A user by id, or <c>null</c>.</summary>
    private static JsonObject? User(string? uid) => uid is null ? null : new JsonObject { ["uid"] = uid };

    /// <summary>The caller of a request refused before it was authenticated.</summary>
    private static JsonObject Unauthenticated() => new() { ["name"] = "unauthenticated", ["type_id"] = 0, ["type"] = "Unknown" };

    /// <summary>
    /// The tool and model a call targeted and, for a finding (which has no actor attribute), the agent in the Actor role.
    /// </summary>
    private static JsonArray? Resources(AuditEvent e, bool withAgent)
    {
        var resources = new JsonArray();
        if (e.Tool is not null) resources.Add(Resource(e.Tool, e.Tool, "mcp_tool", 1, "Target").With("version", e.ServerVersion).With("namespace", e.ServerKey));
        if (e.Model is not null) resources.Add(Resource(e.Model, e.Model, "ai_model", 1, "Target").With("version", e.ModelVersion));
        if (withAgent && (e.AgentId is not null || e.AgentPrincipal is not null))
        {
            resources.Add(Resource(e.AgentId?.ToString() ?? e.AgentPrincipal!, e.AgentPrincipal, "ai_agent", 2, "Actor"));
        }

        return resources.Count > 0 ? resources : null;
    }

    /// <summary>A resource with its role (Target or Actor).</summary>
    private static JsonObject Resource(string uid, string? name, string type, int roleId, string role) =>
        new JsonObject { ["uid"] = uid, ["type"] = type, ["role_id"] = roleId, ["role"] = role }.With("name", name);

    /// <summary>
    /// The finding: a guardrail decision, or an inspection outcome with the kinds of violation found (counts are in
    /// <c>unmapped.inspectionViolations</c>).
    /// </summary>
    private static JsonObject FindingInfo(AuditEvent e)
    {
        var target = e.Tool ?? e.Model;
        var title = e.EventType == AuditEventTypes.GuardrailDecision
            ? e.Reason is null ? $"Guardrail {e.Decision}" : $"Guardrail {e.Decision}: {e.Reason}"
            : target is null ? $"Inspection {e.InspectionOutcome}" : $"Inspection {e.InspectionOutcome} on {target}";
        var types = e.InspectionViolations.Keys.Order(StringComparer.Ordinal).ToList();
        if (types.Count == 0 && e.Reason is not null) types.Add(e.Reason);
        return new JsonObject { ["uid"] = e.EventId.ToString(), ["title"] = title }
            .With("types", types.Count == 0 ? null : new JsonArray([.. types.Select(t => (JsonNode)t)]));
    }

    /// <summary>
    /// OCSF metadata: schema version, product (the reporting component as its feature), event id, trace id as the
    /// correlation id, and the native event type and schema.
    /// </summary>
    private static JsonObject Metadata(AuditEvent e, List<string> profiles) => new JsonObject
    {
        ["version"] = SchemaVersion,
        ["product"] = new JsonObject
        {
            ["uid"] = "gatewaygovernance",
            ["name"] = Product,
            ["vendor_name"] = Product,
            ["feature"] = new JsonObject { ["uid"] = e.Source, ["name"] = e.Source },
        },
        ["uid"] = e.EventId.ToString(),
        ["event_code"] = e.EventType,
        ["log_name"] = "audit",
        ["log_version"] = $"audit-event.v{e.SchemaVersion}",
        ["profiles"] = new JsonArray([.. profiles.Select(p => (JsonNode)p)]),
    }.With("correlation_uid", e.TraceId);

    /// <summary>
    /// The native fields with no OCSF attribute, by their <c>audit-event.v1</c> names, leaving out empty values.
    /// </summary>
    /// <param name="e">Audit event.</param>
    /// <param name="keep">A mapped field this class has no attribute for.</param>
    private static JsonObject? Unmapped(AuditEvent e, string? keep)
    {
        var native = JsonSerializer.SerializeToNode(e, AuditJson.Options)!.AsObject();
        var unmapped = new JsonObject();
        foreach (var (name, value) in native)
        {
            if ((Mapped.Contains(name) && name != keep) || IsEmpty(value)) continue;
            unmapped[name] = value!.DeepClone();
        }

        return unmapped.Count > 0 ? unmapped : null;
    }

    /// <summary>Whether a native value carries nothing (null, false, zero, or an empty list or map).</summary>
    private static bool IsEmpty(JsonNode? value) => value switch
    {
        null => true,
        JsonArray array => array.Count == 0,
        JsonObject map => map.Count == 0,
        _ => value.GetValueKind() switch
        {
            JsonValueKind.False or JsonValueKind.Null => true,
            JsonValueKind.Number => value.GetValue<double>() == 0,
            _ => false,
        },
    };

    /// <summary>A registry before or after image: its JSON, or the text when it is not JSON.</summary>
    private static JsonNode? ParseJson(string? text)
    {
        if (text is null) return null;
        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return text;
        }
    }

    /// <summary>
    /// Severity: findings are High (Medium when only flagged), break-glass use High, refused credentials and an
    /// exhausted budget Medium, other refusals and errors Low, and everything allowed Informational.
    /// </summary>
    private static (int, string) SeverityOf(AuditEvent e, OcsfClass ocsfClass)
    {
        if (ocsfClass == OcsfClass.DetectionFinding) return e.InspectionOutcome == "flagged" ? (3, "Medium") : (4, "High");
        if (e.BreakGlass) return (4, "High");
        if (ocsfClass == OcsfClass.Authentication || e.Reason == "budget_exhausted") return (3, "Medium");
        return e.Decision == AuditDecisions.Allow ? (1, "Informational") : (2, "Low");
    }

    /// <summary>The control's action: allowed (modified when redacted) or denied.</summary>
    private static (int, string) ActionOf(AuditEvent e) => e.Decision switch
    {
        AuditDecisions.Allow when e.InspectionOutcome == "redacted" => (4, "Modified"),
        AuditDecisions.Allow => (1, "Allowed"),
        _ => (2, "Denied"),
    };

    /// <summary>What happened to the request: allowed, corrected (redacted), detected (flagged), blocked, rejected (rate
    /// ceiling), unauthorized (refused credential) or error.</summary>
    private static (int, string) DispositionOf(AuditEvent e, OcsfClass ocsfClass) => e.Decision switch
    {
        _ when ocsfClass == OcsfClass.Authentication => (26, "Unauthorized"),
        AuditDecisions.Allow when e.InspectionOutcome == "redacted" => (11, "Corrected"),
        AuditDecisions.Allow when e.InspectionOutcome == "flagged" => (15, "Detected"),
        AuditDecisions.Allow => (1, "Allowed"),
        AuditDecisions.Throttle => (25, "Rejected"),
        AuditDecisions.Error => (27, "Error"),
        _ => (2, "Blocked"),
    };

    /// <summary>
    /// Sets a property when the value is not null.
    /// </summary>
    private static JsonObject With(this JsonObject target, string name, JsonNode? value)
    {
        if (value is not null) target[name] = value;
        return target;
    }
}
