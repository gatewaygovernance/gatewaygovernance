namespace McpServer.Sdk.Pipeline;

/// <summary>
/// Endpoint metadata marking the MCP endpoints <see cref="McpCallGuard"/> guards. The guard keys on the routed endpoint,
/// never on the request path, so every path variant the router accepts is guarded.
/// </summary>
public sealed class GuardedMcpEndpoint
{
    /// <summary>The single instance.</summary>
    public static GuardedMcpEndpoint Instance { get; } = new();

    /// <summary>
    /// Creates the marker; use <see cref="Instance"/>.
    /// </summary>
    private GuardedMcpEndpoint()
    {
    }
}
