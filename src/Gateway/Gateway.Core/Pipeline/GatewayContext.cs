using Gateway.Core.Inspection;
using Gateway.Core.JsonRpc;
using Gateway.Core.Protocol;
using Gateway.Core.Sessions;
using Microsoft.AspNetCore.Http;
using Platform.Identity;
using Platform.Policy;

namespace Gateway.Core.Pipeline;

/// <summary>
/// Per-request state shared by every pipeline stage. Raw tokens are kept only for forwarding/exchange and are never
/// logged or written to audit records.
/// </summary>
/// <param name="http">The HTTP context.</param>
/// <param name="request">The parsed JSON-RPC request.</param>
/// <param name="traceId">W3C trace id for correlation.</param>
public sealed class GatewayContext(HttpContext http, JsonRpcRequest request, string traceId)
{
    /// <summary>The HTTP context.</summary>
    public HttpContext Http { get; } = http;

    /// <summary>The parsed JSON-RPC request.</summary>
    public JsonRpcRequest Request { get; } = request;

    /// <summary>Trace id.</summary>
    public string TraceId { get; } = traceId;

    /// <summary>Raw actor token (agent).</summary>
    public string? ActorToken { get; set; }

    /// <summary>Raw subject token (human).</summary>
    public string? SubjectToken { get; set; }

    /// <summary>Validated actor identity.</summary>
    public ValidatedIdentity? Actor { get; set; }

    /// <summary>Validated subject identity.</summary>
    public ValidatedIdentity? Subject { get; set; }

    /// <summary>Inspection of the tool result, when a tool was called (for audit).</summary>
    public InspectionReport? Inspection { get; set; }

    /// <summary>The bound MCP session (legacy revisions only; absent during <c>initialize</c> and for modern requests).</summary>
    public GatewaySession? Session { get; set; }

    /// <summary>Per-request protocol fields of a modern (stateless) request; <c>null</c> for legacy requests.</summary>
    public RequestMetadata? Metadata { get; set; }

    /// <summary>Relay for the call's progress notifications (MS-N07), when the agent asked for progress and accepts a stream.</summary>
    public IProgressRelay? Progress { get; init; }

    /// <summary>Whether the request uses a modern, stateless protocol revision.</summary>
    public bool IsStateless => Metadata is not null;

    /// <summary>The agent's effective policy from the registry.</summary>
    public EffectivePolicyDto? Policy { get; set; }

    /// <summary>MCP protocol version of the request (negotiated for a session, or declared per request).</summary>
    public string? ProtocolVersion { get; set; }

    /// <summary>Free-form values stages hand to later stages (e.g. decision details for audit).</summary>
    public IDictionary<string, object?> Items { get; } = new Dictionary<string, object?>();

    /// <summary>
    /// Returns the validated actor, failing if the identity stage has not run.
    /// </summary>
    public ValidatedIdentity RequiredActor => Actor ?? throw new InvalidOperationException("Actor identity has not been validated.");

    /// <summary>
    /// Returns the policy, failing if the policy stage has not run.
    /// </summary>
    public EffectivePolicyDto RequiredPolicy => Policy ?? throw new InvalidOperationException("Policy has not been resolved.");
}
