using System.Text.Json.Nodes;
using Gateway.Core.Pipeline;
using Microsoft.Extensions.Options;

namespace Gateway.Routing.Mrtr;

/// <summary>
/// Which input requests (elicitation, sampling, roots) a backend may ask an agent for through the gateway. The
/// gateway declares to the backend only capabilities that are both allowed by the platform and declared by the agent on
/// this request, so a conforming backend never asks for anything else; a backend that does is refused.
/// </summary>
/// <param name="options">Multi round-trip options.</param>
public sealed class InputRequestPolicy(IOptions<MrtrOptions> options)
{
    /// <summary>Elicitation request method.</summary>
    public const string Elicitation = "elicitation/create";

    /// <summary>Sampling request method.</summary>
    public const string Sampling = "sampling/createMessage";

    /// <summary>Roots request method.</summary>
    public const string Roots = "roots/list";

    /// <summary>
    /// The client capabilities to declare to a modern backend for this call: empty for legacy agents (they cannot answer
    /// input requests through the gateway), otherwise the allowed subset of the agent's declared capabilities.
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <returns>Capabilities object.</returns>
    public JsonObject ForwardedCapabilities(GatewayContext context)
    {
        var forwarded = new JsonObject();
        if (context.Metadata is not { } metadata) return forwarded;

        var settings = options.Value;
        if (settings.AllowedInputRequests.Contains(Elicitation) && metadata.ClientCapabilities["elicitation"] is JsonObject elicitation)
        {
            var modes = new JsonObject();
            foreach (var mode in settings.AllowedElicitationModes.Where(m => DeclaresMode(elicitation, m))) modes[mode] = new JsonObject();
            if (modes.Count > 0) forwarded["elicitation"] = modes;
        }

        if (settings.AllowedInputRequests.Contains(Sampling) && metadata.Declares("sampling")) forwarded["sampling"] = new JsonObject();
        if (settings.AllowedInputRequests.Contains(Roots) && metadata.Declares("roots")) forwarded["roots"] = new JsonObject();
        return forwarded;
    }

    /// <summary>
    /// Checks an interim result's input requests against what was declared to the backend.
    /// </summary>
    /// <param name="inputRequests">The <c>inputRequests</c> map, if any.</param>
    /// <param name="declared">Capabilities declared to the backend for this call.</param>
    /// <returns>A content-free description of the first violation, or <c>null</c>.</returns>
    public string? FindViolation(JsonNode? inputRequests, JsonObject declared)
    {
        if (inputRequests is null) return null;
        if (inputRequests is not JsonObject map) return "inputRequests is not an object";
        if (map.Count > options.Value.MaxInputRequests) return "too many input requests";

        foreach (var (key, value) in map)
        {
            var method = value?["method"] is JsonValue m && m.TryGetValue<string>(out var text) ? text : null;
            var allowed = method switch
            {
                Elicitation => declared["elicitation"] is JsonObject modes && modes.ContainsKey(ElicitationMode(value!)),
                Sampling => declared.ContainsKey("sampling"),
                Roots => declared.ContainsKey("roots"),
                _ => false,
            };
            if (!allowed) return $"input request '{key}' ({method ?? "no method"}) is not allowed";
        }

        return null;
    }

    /// <summary>
    /// Whether an elicitation capability covers a mode (an empty capability means form only, per the specification).
    /// </summary>
    private static bool DeclaresMode(JsonObject elicitation, string mode) =>
        elicitation.ContainsKey(mode) || (mode == "form" && elicitation.Count == 0);

    /// <summary>
    /// The mode of an elicitation request (<c>form</c> when unspecified).
    /// </summary>
    private static string ElicitationMode(JsonNode request) =>
        request["params"]?["mode"] is JsonValue mode && mode.TryGetValue<string>(out var text) ? text : "form";
}
