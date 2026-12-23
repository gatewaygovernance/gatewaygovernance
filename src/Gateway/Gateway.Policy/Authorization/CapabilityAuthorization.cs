using System.Text.Json.Nodes;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Policy;
using Platform.Alerts;

namespace Gateway.Policy.Authorization;

/// <summary>
/// What every authorization stage does once a capability is resolved: hand it to later stages and, when an emergency
/// (break-glass) grant authorizes it, flag the request for audit and alert the sponsor. Also the uniform refusal for
/// unknown or ungranted capabilities, which are indistinguishable to the caller (no discovery leakage).
/// </summary>
public static class CapabilityAuthorization
{
    /// <summary>Context item set to <c>true</c> when the call is authorized by a break-glass grant.</summary>
    public const string BreakGlassItem = "policy.break_glass";

    /// <summary>
    /// Records the resolved capability and handles break-glass use.
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <param name="capability">Resolved capability.</param>
    /// <param name="alerts">Sponsor alert publisher.</param>
    /// <param name="now">Current time.</param>
    /// <returns>A task completing when recorded (and alerted).</returns>
    public static async Task RecordAsync(GatewayContext context, ResolvedCapability capability, ISponsorAlertPublisher alerts, DateTimeOffset now)
    {
        context.Items[ResolvedCapability.Item] = capability;
        if (!capability.Grant.BreakGlass) return;

        context.Items[BreakGlassItem] = true;
        var policy = context.RequiredPolicy;
        await alerts.PublishAsync(
            SponsorAlert.For(policy, "break_glass_used", AlertSeverity.Critical, $"{capability.Kind} {capability.ExposedName}, grant expires {capability.Grant.ExpiresAt:O}", context.TraceId, now),
            context.Http.RequestAborted);
    }

    /// <summary>
    /// The refusal for an unknown or ungranted capability.
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <param name="message">Message (e.g. "Unknown tool.").</param>
    /// <param name="reason">Machine-readable reason.</param>
    /// <returns>An <c>invalid params</c> error response.</returns>
    public static JsonRpcResponse Unknown(GatewayContext context, string message, string reason) =>
        JsonRpcResponse.Failure(
            context.Request.Id,
            new JsonRpcError(JsonRpcConstants.InvalidParams, message, new JsonObject { ["reason"] = reason, ["traceId"] = context.TraceId }));
}
