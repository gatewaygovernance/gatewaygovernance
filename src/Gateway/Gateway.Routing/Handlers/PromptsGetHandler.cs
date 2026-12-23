using System.Text.Json.Nodes;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Policy;
using Gateway.Inspection;
using Gateway.Policy.Authorization;
using Platform.Policy;

namespace Gateway.Routing.Handlers;

/// <summary>
/// <c>prompts/get</c>: a rendered prompt is server-written text the agent's model will read as instructions, so it is
/// governed like a tool result. The prompt must be granted (<see cref="PromptAndResourceAuthorizationStage"/>), its
/// arguments match the registered declaration (schema validation stage), the server must still advertise it as pinned,
/// and the rendered prompt is rebuilt from its defined fields (<see cref="ResultAllowlist"/>) and its description and
/// messages inspected (sensitive data, prompt injection) before the agent sees them.
/// </summary>
/// <param name="runner">Shared proxy path.</param>
/// <param name="inspector">Response-path inspector.</param>
public sealed class PromptsGetHandler(ProxiedRequestRunner runner, ResultInspector inspector) : IMcpMethodHandler
{
    /// <inheritdoc />
    public string Method => PromptAndResourceAuthorizationStage.PromptsGet;

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> HandleAsync(GatewayContext context)
    {
        var capability = ResolvedCapability.Required(context);
        var prompt = (CatalogPromptDto)capability.Entry;
        var parameters = new JsonObject { ["name"] = prompt.Name, ["arguments"] = context.Request.Params?["arguments"]?.DeepClone() ?? new JsonObject() };
        var outcome = await runner.RunAsync(context, capability, parameters, prompt.Name, []);
        if (outcome.Response is not null) return outcome.Response;

        var result = ResultAllowlist.Prompt(outcome.Result!);
        await inspector.InspectAsync(context, capability.ExposedName, prompt.InspectionMode, capability.GrantedDataClasses, ResultSegments.ForPrompt(result));
        return JsonRpcResponse.Success(context.Request.Id, result);
    }
}
