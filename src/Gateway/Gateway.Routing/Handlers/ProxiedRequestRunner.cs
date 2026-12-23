using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Policy;
using Gateway.Inspection;
using Gateway.Routing.Backend;
using Gateway.Routing.Manifests;
using Gateway.Routing.Mrtr;
using Microsoft.Extensions.Options;
using Platform.Security.Mcp;

namespace Gateway.Routing.Handlers;

/// <summary>
/// The outcome of a proxied request: either a response to return as-is (a relayed error or an interim
/// <c>input_required</c> result), or the backend's complete result for the method handler to validate and inspect.
/// </summary>
/// <param name="Response">Response to return, when the handler is done.</param>
/// <param name="Result">Complete result, otherwise.</param>
public sealed record ProxyOutcome(JsonRpcResponse? Response, JsonObject? Result);

/// <summary>
/// The shared path of every request the gateway proxies to a backend (<c>tools/call</c>, <c>prompts/get</c>,
/// <c>resources/read</c>):
/// <list type="number">
/// <item>Confirm the backend still advertises the capability as pinned (rug-pull defense).</item>
/// <item>On a retry, open the gateway-sealed request state and forward only the backend's state and the responses to
/// input requests actually relayed.</item>
/// <item>Call the backend, declaring only allowed and agent-declared input capabilities.</item>
/// <item>Relay errors without backend details or messages (<see cref="BackendErrorRelay"/>).</item>
/// <item>Relay an interim <c>input_required</c> result only to a modern agent, within policy, after inspecting
/// everything the server wrote into it, with its state sealed (MCP 2026-07-28, SEP-2322).</item>
/// </list>
/// </summary>
/// <param name="backend">Backend MCP client.</param>
/// <param name="manifests">Manifest verifier.</param>
/// <param name="inspector">Response-path inspector.</param>
/// <param name="inputPolicy">Relayed input requests policy.</param>
/// <param name="states">Request state sealing.</param>
/// <param name="options">Gateway options (environment).</param>
public sealed class ProxiedRequestRunner(
    McpBackendClient backend,
    ManifestVerifier manifests,
    ResultInspector inspector,
    InputRequestPolicy inputPolicy,
    RequestStateProtector states,
    IOptions<GatewayOptions> options)
{
    private const string InputRequired = "input_required";

    /// <summary>
    /// Proxies the request for the resolved capability.
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <param name="capability">Authorized capability.</param>
    /// <param name="parameters">Backend parameters (server-side name or URI, arguments).</param>
    /// <param name="mirroredName">Value of <c>Mcp-Name</c> toward modern backends.</param>
    /// <param name="paramHeaders">Tool parameters mirrored into headers (tools only).</param>
    /// <param name="onProgress">Receives the backend's progress notifications while the call runs, if given.</param>
    /// <returns>The outcome.</returns>
    public async Task<ProxyOutcome> RunAsync(
        GatewayContext context, ResolvedCapability capability, JsonObject parameters, string mirroredName, IReadOnlyList<McpParamHeader> paramHeaders, Func<JsonObject, Task>? onProgress = null)
    {
        await manifests.EnsureVerifiedAsync(capability.Server, capability.Kind, capability.Entry, context);

        var binding = Binding(context, capability);
        if (context.IsStateless) AddRetryFields(context, binding, parameters);

        var declared = inputPolicy.ForwardedCapabilities(context);
        var reply = await backend.CallAsync(capability.Server, capability.Entry, context.Request.Method, parameters, mirroredName, paramHeaders, declared, context, onProgress);
        if (reply["error"] is JsonObject error) return new ProxyOutcome(BackendErrorRelay.Relay(context, error), null);

        var result = reply["result"]?.DeepClone() as JsonObject ?? new JsonObject();
        var resultType = result["resultType"] is JsonValue type && type.TryGetValue<string>(out var text) ? text : "complete";
        if (resultType == InputRequired) return new ProxyOutcome(await InterimAsync(context, capability, binding, declared, result), null);
        return resultType == "complete"
            ? new ProxyOutcome(null, result)
            : throw BackendTransport.Failure(capability.Server, "returned an unknown result type");
    }

    /// <summary>
    /// On a retry, opens the sealed state and forwards the backend's own state and the relayed input responses.
    /// </summary>
    /// <exception cref="GatewayRejection">400 <c>request_state_invalid</c> when the state does not verify.</exception>
    private void AddRetryFields(GatewayContext context, StateBinding binding, JsonObject parameters)
    {
        var token = context.Request.Params?["requestState"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        var responses = context.Request.Params?["inputResponses"] as JsonObject;
        if (token is null && responses is null) return;

        if (token is null || !states.TryOpen(token, binding, out var opened))
        {
            throw new GatewayRejection(400, JsonRpcConstants.InvalidParams, GatewayReasons.RequestStateInvalid,
                "The request state is invalid, has expired, or belongs to another caller or request.");
        }

        if (opened!.BackendState is { } backendState) parameters["requestState"] = backendState;
        if (responses is null) return;

        var relayed = new JsonObject();
        foreach (var key in opened.InputKeys)
        {
            if (responses[key] is { } answer) relayed[key] = answer.DeepClone();
        }

        parameters["inputResponses"] = relayed;
    }

    /// <summary>
    /// Relays an interim result asking the agent for input, after policy checks and inspection.
    /// </summary>
    private async Task<JsonRpcResponse> InterimAsync(GatewayContext context, ResolvedCapability capability, StateBinding binding, JsonObject declared, JsonObject result)
    {
        var inputRequests = result["inputRequests"] as JsonObject;
        var backendState = result["requestState"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        var violation = !context.IsStateless ? "asked a legacy-protocol agent for input"
            : inputRequests is null && backendState is null ? "returned an empty input-required result"
            : inputPolicy.FindViolation(result["inputRequests"], declared);
        if (violation is not null) throw BackendTransport.Failure(capability.Server, violation, GatewayReasons.InputRequestRefused);

        var interim = new JsonObject { ["resultType"] = InputRequired };
        if (inputRequests is not null)
        {
            await inspector.InspectAsync(context, capability.ExposedName, capability.Entry.InspectionMode, capability.GrantedDataClasses, ResultSegments.All(inputRequests));
            interim["inputRequests"] = inputRequests.DeepClone();
        }

        interim["requestState"] = states.Seal(binding, backendState, inputRequests?.Select(r => r.Key).ToList() ?? []);
        context.Items[GatewayReasons.InputRequired] = true;
        return JsonRpcResponse.Success(context.Request.Id, interim);
    }

    /// <summary>
    /// The binding of this request's multi round-trip state: caller, subject, environment, server and capability
    /// (kind and server-side name), so state cannot be replayed against another prompt, resource or tool.
    /// </summary>
    private StateBinding Binding(GatewayContext context, ResolvedCapability capability)
    {
        var actor = context.RequiredActor;
        return new StateBinding(
            capability.Server.Key, $"{capability.Kind}:{capability.Entry.Name}", actor.Issuer, actor.Subject, context.Subject?.Issuer, context.Subject?.Subject, options.Value.Environment);
    }
}
