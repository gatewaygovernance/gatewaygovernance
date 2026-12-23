using Gateway.Core.Pipeline;

namespace Gateway.Transport.Pipeline;

/// <summary>
/// Index of the MCP methods the gateway exposes. Anything not registered is answered with "Method not found".
/// </summary>
/// <param name="handlers">Registered method handlers.</param>
public sealed class McpMethodRegistry(IEnumerable<IMcpMethodHandler> handlers)
{
    /// <summary>Prefix of gateway-internal pseudo-methods that agents may not invoke over POST.</summary>
    public const string InternalPrefix = "gateway/";

    private readonly IReadOnlyDictionary<string, IMcpMethodHandler> _handlers = handlers.ToDictionary(h => h.Method, StringComparer.Ordinal);

    /// <summary>
    /// Finds the handler for a method.
    /// </summary>
    /// <param name="method">Method name.</param>
    /// <returns>The handler, or <c>null</c>.</returns>
    public IMcpMethodHandler? Find(string method) => _handlers.GetValueOrDefault(method);

    /// <summary>
    /// Returns whether a method may be invoked without an established session.
    /// </summary>
    /// <param name="method">Method name.</param>
    /// <returns><c>true</c> only for registered methods that allow it (initialization).</returns>
    public bool AllowsMissingSession(string method) => Find(method)?.AllowsMissingSession ?? false;
}
