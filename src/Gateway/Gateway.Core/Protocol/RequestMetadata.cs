using System.Text.Json.Nodes;

namespace Gateway.Core.Protocol;

/// <summary>
/// Reserved <c>_meta</c> keys of the modern protocol (MCP 2026-07-28, "General fields").
/// </summary>
public static class MetaKeys
{
    /// <summary>The <c>_meta</c> property name.</summary>
    public const string Meta = "_meta";

    /// <summary>Protocol version of the request (required).</summary>
    public const string ProtocolVersion = "io.modelcontextprotocol/protocolVersion";

    /// <summary>Client capabilities relevant to the request (required).</summary>
    public const string ClientCapabilities = "io.modelcontextprotocol/clientCapabilities";

    /// <summary>Client name and version (optional, self-reported).</summary>
    public const string ClientInfo = "io.modelcontextprotocol/clientInfo";

    /// <summary>Minimum log level for request-scoped log notifications (optional).</summary>
    public const string LogLevel = "io.modelcontextprotocol/logLevel";

    /// <summary>Server name and version on results (optional, self-reported).</summary>
    public const string ServerInfo = "io.modelcontextprotocol/serverInfo";

    /// <summary>Correlates a notification with its <c>subscriptions/listen</c> request.</summary>
    public const string SubscriptionId = "io.modelcontextprotocol/subscriptionId";
}

/// <summary>
/// The per-request protocol fields of a modern request. Their presence is what makes a request modern: a modern request
/// is served statelessly, with no session.
/// </summary>
/// <param name="ProtocolVersion">Declared protocol version.</param>
/// <param name="ClientCapabilities">Declared client capabilities for this request.</param>
/// <param name="ClientInfo">Self-reported client identity (display and logging only; never used for decisions).</param>
public sealed record RequestMetadata(string ProtocolVersion, JsonObject ClientCapabilities, JsonObject? ClientInfo)
{
    /// <summary>
    /// Reads the declared protocol version from request parameters without validating the rest.
    /// </summary>
    /// <param name="parameters">Request <c>params</c>.</param>
    /// <returns>The version, or <c>null</c> when the request carries none (a legacy request).</returns>
    public static string? DeclaredVersion(JsonObject? parameters) =>
        parameters?[MetaKeys.Meta] is JsonObject meta && meta[MetaKeys.ProtocolVersion] is JsonValue value && value.TryGetValue<string>(out var version)
            ? version
            : null;

    /// <summary>
    /// Whether the request carries a <c>_meta</c> protocol version field at all (even a malformed one).
    /// </summary>
    /// <param name="parameters">Request <c>params</c>.</param>
    /// <returns><c>true</c> when present.</returns>
    public static bool HasVersionField(JsonObject? parameters) =>
        parameters?[MetaKeys.Meta] is JsonObject meta && meta.ContainsKey(MetaKeys.ProtocolVersion);

    /// <summary>
    /// Parses the required fields.
    /// </summary>
    /// <param name="parameters">Request <c>params</c>.</param>
    /// <param name="metadata">The parsed metadata.</param>
    /// <returns><c>false</c> when a required field is missing or malformed (the request must be refused with <c>-32602</c>).</returns>
    public static bool TryParse(JsonObject? parameters, out RequestMetadata? metadata)
    {
        metadata = null;
        if (parameters?[MetaKeys.Meta] is not JsonObject meta
            || DeclaredVersion(parameters) is not { Length: > 0 } version
            || meta[MetaKeys.ClientCapabilities] is not JsonObject capabilities)
        {
            return false;
        }

        metadata = new RequestMetadata(version, capabilities, meta[MetaKeys.ClientInfo] as JsonObject);
        return true;
    }

    /// <summary>
    /// Whether the client declared a capability (a top-level key of its capabilities object).
    /// </summary>
    /// <param name="capability">Capability name, e.g. <c>elicitation</c>.</param>
    /// <returns><c>true</c> when declared.</returns>
    public bool Declares(string capability) => ClientCapabilities[capability] is JsonObject;
}
