namespace Platform.Audit.Ocsf;

/// <summary>
/// The OCSF event classes an audit event maps to, with the profiles each one supports here.
/// </summary>
/// <param name="Uid">Class id.</param>
/// <param name="Name">Class caption.</param>
/// <param name="CategoryUid">Category id.</param>
/// <param name="CategoryName">Category caption.</param>
/// <param name="SupportsAiOperation">Whether the class takes the <c>ai_operation</c> profile (<c>ai_agent</c>, <c>ai_model</c>).</param>
/// <param name="SupportsTrace">Whether the class takes the <c>trace</c> profile.</param>
internal sealed record OcsfClass(int Uid, string Name, int CategoryUid, string CategoryName, bool SupportsAiOperation, bool SupportsTrace)
{
    /// <summary>A call to an API: MCP requests, model calls, server tool calls, context and control-plane access.</summary>
    public static readonly OcsfClass ApiActivity = new(6003, "API Activity", 6, "Application Activity", true, true);

    /// <summary>A refused credential (invalid, replayed, untrusted or missing token).</summary>
    public static readonly OcsfClass Authentication = new(3002, "Authentication", 3, "Identity & Access Management", true, false);

    /// <summary>A guardrail or inspection finding.</summary>
    public static readonly OcsfClass DetectionFinding = new(2004, "Detection Finding", 2, "Findings", false, false);

    /// <summary>A registry change or an agent identity lifecycle event.</summary>
    public static readonly OcsfClass EntityManagement = new(3004, "Entity Management", 3, "Identity & Access Management", true, false);

    /// <summary>
    /// Refusal reasons that mean the caller's credential failed (Platform.Identity, the LLM gateway and the MCP server
    /// SDK use these codes); a test keeps the list in step with them.
    /// </summary>
    internal static readonly HashSet<string> AuthenticationFailures = new(StringComparer.Ordinal)
    {
        "token_invalid", "token_replayed", "token_claims_sensitive", "issuer_not_trusted", "audience_mismatch",
        "credential_missing", "credential_invalid", "actor_token_missing", "subject_token_missing",
        "assurance_insufficient", "workload_identity_required",
    };

    /// <summary>
    /// Refusal reasons that are detections in themselves (the LLM gateway's blocked prompts and completions, and data
    /// sent where its classification does not allow), as in the detection pack's OCSF mapping.
    /// </summary>
    internal static readonly HashSet<string> FindingReasons = new(StringComparer.Ordinal)
    {
        "prompt_blocked", "completion_blocked", "data_class_mismatch", "regulated_data_outside_production",
    };

    /// <summary>
    /// Picks the class that describes an event best: a refused credential, then a finding, then an entity change, and
    /// otherwise an API call.
    /// </summary>
    /// <param name="e">Audit event.</param>
    /// <returns>The class.</returns>
    public static OcsfClass Of(AuditEvent e)
    {
        if (e.Decision != AuditDecisions.Allow && e.Reason is not null && AuthenticationFailures.Contains(e.Reason)) return Authentication;
        if (IsFinding(e)) return DetectionFinding;
        return e.EventType is AuditEventTypes.RegistryChange or AuditEventTypes.IdentityLifecycle ? EntityManagement : ApiActivity;
    }

    /// <summary>
    /// Whether an event reports a guardrail or inspection finding.
    /// </summary>
    /// <param name="e">Audit event.</param>
    /// <returns><c>true</c> for a guardrail decision, an inspection outcome other than passed, or a finding reason.</returns>
    public static bool IsFinding(AuditEvent e) =>
        e.EventType == AuditEventTypes.GuardrailDecision || e.InspectionOutcome is not (null or "passed")
        || (e.Reason is not null && FindingReasons.Contains(e.Reason));

    /// <summary>
    /// The activity within this class.
    /// </summary>
    /// <param name="e">Audit event.</param>
    /// <returns>Activity id and caption.</returns>
    public (int Id, string Name) ActivityOf(AuditEvent e)
    {
        if (this == Authentication) return (1, "Logon");
        if (this == DetectionFinding) return (1, "Create");
        if (this == EntityManagement) return EntityActivity(e.Reason);
        return ApiActivityOf(e);
    }

    /// <summary>
    /// Registry actions (<c>created</c>, <c>updated</c>, <c>deleted</c>) and lifecycle kinds (<c>identity.created</c>,
    /// <c>credential.revoked</c>, ...) as Create, Delete or Update.
    /// </summary>
    private static (int, string) EntityActivity(string? action) => action switch
    {
        "created" or "identity.created" or "credential.issued" => (1, "Create"),
        "deleted" or "identity.removed" or "credential.revoked" => (4, "Delete"),
        _ => (3, "Update"),
    };

    /// <summary>
    /// Reads (MCP list, read and get methods; agent context reads; control-plane trace and content reads) as Read,
    /// writes and pack changes as Update, deletes as Delete, a health report as Create, and every other call (a tool
    /// call, a model call) as Other.
    /// </summary>
    private static (int, string) ApiActivityOf(AuditEvent e)
    {
        var operation = e.EventType == AuditEventTypes.AgentContext ? e.Reason : e.Method ?? e.Operation;
        return operation switch
        {
            "read" or "trace.read" or "trace.search" or "trace.export" or "trace.replay" or "content.view" => (2, "Read"),
            "write" or "pack.change" => (3, "Update"),
            "delete" => (4, "Delete"),
            "health.report" => (1, "Create"),
            not null when operation.EndsWith("/list", StringComparison.Ordinal) || operation.EndsWith("/read", StringComparison.Ordinal)
                || operation.EndsWith("/get", StringComparison.Ordinal) => (2, "Read"),
            _ => (99, "Other"),
        };
    }
}
