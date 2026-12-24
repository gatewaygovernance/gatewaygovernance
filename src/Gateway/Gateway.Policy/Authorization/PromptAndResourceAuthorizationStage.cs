using System.Text.Json.Nodes;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Policy;
using Platform.Alerts;
using Platform.Policy;

namespace Gateway.Policy.Authorization;

/// <summary>
/// Contract evaluation for <c>prompts/get</c> and <c>resources/read</c> (contract-authorization, default deny), the counterpart of
/// <see cref="ToolAuthorizationStage"/>: the prompt must be in the caller's prompt view; the URI must be covered by
/// exactly one granted resource (static URI or safe template expansion). Unknown and ungranted capabilities are
/// indistinguishable. Shadow mode does not apply: prompts and resources are always enforced.
/// </summary>
/// <param name="alerts">Sponsor alert publisher.</param>
/// <param name="clock">Time source.</param>
public sealed class PromptAndResourceAuthorizationStage(ISponsorAlertPublisher alerts, TimeProvider clock) : IGatewayStage
{
    /// <summary>Prompt retrieval method.</summary>
    public const string PromptsGet = "prompts/get";

    /// <summary>Resource read method.</summary>
    public const string ResourcesRead = "resources/read";

    /// <inheritdoc />
    public int Order => StageOrder.Policy + 50;

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> InvokeAsync(GatewayContext context, GatewayDelegate next)
    {
        var method = context.Request.Method;
        if (method is not (PromptsGet or ResourcesRead)) return await next(context);

        var now = clock.GetUtcNow();
        var persona = context.Subject?.Persona;
        var resolved = method == PromptsGet
            ? Prompt(context, new PromptView(context.RequiredPolicy, persona, now))
            : Resource(context, new ResourceView(context.RequiredPolicy, persona, now));
        if (resolved is null)
        {
            return method == PromptsGet
                ? CapabilityAuthorization.Unknown(context, "Unknown prompt.", GatewayReasons.PromptUnknown)
                : CapabilityAuthorization.Unknown(context, "Unknown resource.", GatewayReasons.ResourceUnknown);
        }

        await CapabilityAuthorization.RecordAsync(context, resolved, alerts, now);
        return await next(context);
    }

    /// <summary>
    /// Resolves the requested prompt by exposed name.
    /// </summary>
    private static ResolvedCapability? Prompt(GatewayContext context, PromptView view) =>
        Text(context, "name") is { } name && view.Find(name) is { } granted
            ? new ResolvedCapability(CapabilityKinds.Prompt, name, granted.Server, granted.Entry, granted.Grant)
            : null;

    /// <summary>
    /// Resolves the requested URI to the single granted resource covering it; the exposed name is the resource's
    /// registered name, never the URI.
    /// </summary>
    private static ResolvedCapability? Resource(GatewayContext context, ResourceView view) =>
        Text(context, "uri") is { } uri && view.Match(uri) is { } granted
            ? new ResolvedCapability(CapabilityKinds.Resource, granted.Entry.Name, granted.Server, granted.Entry, granted.Grant)
            : null;

    /// <summary>
    /// A string parameter.
    /// </summary>
    private static string? Text(GatewayContext context, string name) =>
        context.Request.Params?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
