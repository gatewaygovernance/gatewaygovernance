using System.Diagnostics;
using System.Text.Json;
using LlmGateway.Pipeline.Model;
using LlmGateway.Pipeline.Routing;
using Microsoft.AspNetCore.Http;
using Platform.Identity;
using Platform.Policy;

namespace LlmGateway.Pipeline;

/// <summary>
/// How the agent authenticated (ADR-0017 decision 4).
/// </summary>
public static class CredentialKinds
{
    /// <summary>A registry-issued <c>mcpk_</c> key.</summary>
    public const string VirtualKey = "virtual-key";

    /// <summary>A token from the agent's identity provider.</summary>
    public const string Workload = "workload";
}

/// <summary>
/// The authenticated caller.
/// </summary>
/// <param name="CredentialKind">See <see cref="CredentialKinds"/>.</param>
/// <param name="Principal">Agent identity principal.</param>
/// <param name="Provider">Identity provider id (<c>registry</c> for virtual keys).</param>
/// <param name="CredentialId">Virtual key fingerprint (a SHA-256 prefix), never the key.</param>
/// <param name="KeyAgentId">Agent the registry bound the virtual key to.</param>
/// <param name="Subject">Validated subject token, when the agent acts for a person.</param>
public sealed record LlmCaller(
    string CredentialKind,
    string Principal,
    string Provider,
    string? CredentialId = null,
    Guid? KeyAgentId = null,
    ValidatedIdentity? Subject = null)
{
    /// <summary>Persona used without a subject token (resolved question 3).</summary>
    public const string SystemPersona = "system";

    /// <summary>The caller's persona: the subject's, or <see cref="SystemPersona"/>.</summary>
    public string Persona => Subject?.Persona ?? SystemPersona;
}

/// <summary>
/// Per-call state shared by the stages.
/// </summary>
/// <param name="http">HTTP context.</param>
/// <param name="operation">Operation (see <see cref="LlmOperations"/>).</param>
/// <param name="body">Request body as received.</param>
/// <param name="surface">Inbound surface that parses the body.</param>
public sealed class LlmContext(HttpContext http, string operation, JsonElement body, IInboundSurface surface)
{
    /// <summary>HTTP context.</summary>
    public HttpContext Http { get; } = http;

    /// <summary>Operation.</summary>
    public string Operation { get; } = operation;

    /// <summary>Request body as received; parsed into <see cref="Chat"/> by the validation stage.</summary>
    public JsonElement Body { get; } = body;

    /// <summary>Inbound surface.</summary>
    public IInboundSurface Surface { get; } = surface;

    /// <summary>W3C trace id.</summary>
    public string TraceId { get; } = Activity.Current?.TraceId.ToString() ?? ActivityTraceId.CreateRandom().ToString();

    /// <summary>Response id returned to the agent.</summary>
    public string RequestId { get; } = "chatcmpl-" + Guid.NewGuid().ToString("N");

    /// <summary>Fingerprint of a presented virtual key, recorded even when the key is refused (DET-007).</summary>
    public string? PresentedCredential { get; set; }

    /// <summary>Authenticated caller.</summary>
    public LlmCaller? Caller { get; set; }

    /// <summary>Effective policy.</summary>
    public EffectivePolicyDto? Policy { get; set; }

    /// <summary>Chat request, once parsed.</summary>
    public ChatRequest? Chat { get; set; }

    /// <summary>Embedding request, once parsed.</summary>
    public EmbeddingRequest? Embedding { get; set; }

    /// <summary>Resolved route.</summary>
    public ModelRoute? Route { get; set; }

    /// <summary>Binding that served the call.</summary>
    public ProviderBinding? ServedBy { get; set; }

    /// <summary>The provider's chat answer.</summary>
    public ChatCompletion? Completion { get; set; }

    /// <summary>The provider's embeddings.</summary>
    public EmbeddingResult? Embeddings { get; set; }

    /// <summary>Usage charged for the call.</summary>
    public TokenUsage? Usage { get; set; }

    /// <summary>Cost of the call, when the binding is priced.</summary>
    public decimal? Cost { get; set; }

    /// <summary>Utilization (0-1) of the most-consumed budget after the call.</summary>
    public double? BudgetUtilization { get; set; }

    /// <summary>Time waiting for the provider, in milliseconds.</summary>
    public double? UpstreamMs { get; set; }

    /// <summary>Time to the first streamed token, in milliseconds.</summary>
    public double? TimeToFirstTokenMs { get; set; }

    /// <summary>Whether the response was streamed to the agent.</summary>
    public bool Streamed { get; set; }

    /// <summary>Whether a binding failed and the call moved on to another binding of the same model.</summary>
    public bool FailedOver { get; set; }

    /// <summary>Bindings whose attempt timed out: the provider may have run it in full, so budgets charge each its worst case.</summary>
    public List<ProviderBinding> TimedOutBindings { get; } = [];

    /// <summary>Prompt version the agent declared, validated.</summary>
    public string? PromptVersion { get; set; }

    /// <summary>Inspection outcome (<c>passed</c>, <c>flagged</c>, <c>redacted</c>, <c>blocked</c>).</summary>
    public string? InspectionOutcome { get; set; }

    /// <summary>Inspection findings by <c>{hook}:{kind}</c> (counts only).</summary>
    public Dictionary<string, int> InspectionViolations { get; } = new(StringComparer.Ordinal);

    /// <summary>Redacted spans.</summary>
    public int RedactedSpans { get; set; }

    /// <summary>Would-be denials of controls in audit mode, as <c>{control}:{reason}</c>.</summary>
    public List<string> AuditFindings { get; } = [];

    /// <summary>Policy, once resolved (stages after policy resolution).</summary>
    public EffectivePolicyDto RequiredPolicy => Policy ?? throw new InvalidOperationException("Policy has not been resolved.");

    /// <summary>Caller, once authenticated.</summary>
    public LlmCaller RequiredCaller => Caller ?? throw new InvalidOperationException("The caller has not been authenticated.");

    /// <summary>Route, once resolved.</summary>
    public ModelRoute RequiredRoute => Route ?? throw new InvalidOperationException("The model has not been routed.");

    /// <summary>
    /// Records a would-be denial of a control in audit mode.
    /// </summary>
    /// <param name="controlId">Control id.</param>
    /// <param name="reason">The denial reason that was not enforced.</param>
    public void RecordAuditFinding(string controlId, string reason)
    {
        var finding = Platform.Controls.Model.ControlFinding.Format(controlId, reason);
        if (!AuditFindings.Contains(finding, StringComparer.Ordinal)) AuditFindings.Add(finding);
    }
}
