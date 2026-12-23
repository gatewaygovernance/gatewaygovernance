using Gateway.Core.JsonRpc;

namespace Gateway.Core.Pipeline;

/// <summary>
/// Terminal handler for one MCP method (the innermost step of the pipeline). Methods without a handler are answered
/// with <c>Method not found</c>: the gateway exposes only what it can govern.
/// </summary>
public interface IMcpMethodHandler
{
    /// <summary>
    /// Method name, e.g. <c>tools/call</c>.
    /// </summary>
    string Method { get; }

    /// <summary>
    /// Whether the method may be called before a session exists (only <c>initialize</c>).
    /// </summary>
    bool AllowsMissingSession => false;

    /// <summary>
    /// Protocol eras in which the method exists (e.g. <c>initialize</c> and <c>ping</c> are legacy only;
    /// <c>server/discover</c> is modern only). Elsewhere it is answered with <c>Method not found</c>.
    /// </summary>
    ProtocolEras Eras => ProtocolEras.Both;

    /// <summary>
    /// Handles the request.
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <returns>The response, or <c>null</c> for notifications.</returns>
    Task<JsonRpcResponse?> HandleAsync(GatewayContext context);
}

/// <summary>
/// MCP protocol eras a method belongs to.
/// </summary>
[Flags]
public enum ProtocolEras
{
    /// <summary>Session-based revisions (2025-11-25 and earlier).</summary>
    Legacy = 1,

    /// <summary>Stateless revisions (2026-07-28 and later).</summary>
    Modern = 2,

    /// <summary>Both eras.</summary>
    Both = Legacy | Modern,
}
