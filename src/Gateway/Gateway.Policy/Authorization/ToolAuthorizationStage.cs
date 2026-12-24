using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.Controls;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Policy;
using Microsoft.Extensions.Options;
using Platform.Alerts;
using Platform.Controls;
using Platform.Policy;

namespace Gateway.Policy.Authorization;

/// <summary>
/// Contract evaluation for <c>tools/call</c> (contract-authorization, default deny): the requested tool must be in the agent's view for
/// the caller's persona. The resolved tool is handed to later stages (rate limiting, inspection, routing, audit).
/// Unknown and ungranted tools are indistinguishable to the caller. Use of a break-glass grant is flagged on the
/// request (for audit) and alerted to the sponsor.
/// </summary>
/// <param name="alerts">Sponsor alert publisher.</param>
/// <param name="controls">The gateway's controls (contract-authorization mode and shadow periods).</param>
/// <param name="clock">Time source.</param>
public sealed class ToolAuthorizationStage(ISponsorAlertPublisher alerts, IControls controls, TimeProvider clock) : IGatewayStage
{
    /// <summary>Context item set to <c>true</c> when the call is authorized by a break-glass grant.</summary>
    public const string BreakGlassItem = CapabilityAuthorization.BreakGlassItem;

    /// <summary>Method this stage authorizes.</summary>
    public const string ToolsCall = "tools/call";

    /// <summary>Context item holding the resolved <see cref="ExposedTool"/>.</summary>
    public const string ResolvedToolItem = "policy.tool";

    /// <inheritdoc />
    public int Order => StageOrder.Policy + 50;

    /// <summary>
    /// Returns the tool resolved for this request.
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <returns>The tool.</returns>
    /// <exception cref="InvalidOperationException">When authorization has not run.</exception>
    public static ExposedTool RequiredTool(GatewayContext context) =>
        context.Items.TryGetValue(ResolvedToolItem, out var tool) && tool is ExposedTool exposed
            ? exposed
            : throw new InvalidOperationException("Tool authorization has not run.");

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> InvokeAsync(GatewayContext context, GatewayDelegate next)
    {
        if (context.Request.Method != ToolsCall) return await next(context);

        var now = clock.GetUtcNow();
        var name = context.Request.Params?["name"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        var tool = name is null ? null : new ToolView(context.RequiredPolicy, context.Subject?.Persona, now).Find(name);
        if (tool is null && name is not null
            && ShadowTools.For(context.RequiredPolicy, context.Subject, now).FirstOrDefault(t => t.ExposedName == name) is { } shadow
            && ShadowMode.TryRecord(context, controls, GatewayControls.ContractAuthorization, now, GatewayReasons.NotGranted))
        {
            tool = shadow;
        }

        if (tool is null) return CapabilityAuthorization.Unknown(context, "Unknown tool.", GatewayReasons.ToolUnknown);

        context.Items[ResolvedToolItem] = tool;
        await CapabilityAuthorization.RecordAsync(context, new ResolvedCapability(CapabilityKinds.Tool, tool.ExposedName, tool.Server, tool.Tool, tool.Grant), alerts, now);
        return await next(context);
    }
}
