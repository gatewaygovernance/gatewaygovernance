namespace Gateway.Core.Sessions;

/// <summary>
/// An agent's MCP session at the gateway, bound to the agent identity, issuer and environment that created it (session-binding).
/// Stored in a shared store so any replica can serve it (MG-O01).
/// </summary>
public sealed class GatewaySession
{
    /// <summary>Hash of the session id (the raw id is never stored).</summary>
    public string IdHash { get; init; } = string.Empty;

    /// <summary>Actor principal the session is bound to.</summary>
    public string ActorPrincipal { get; init; } = string.Empty;

    /// <summary>Issuer of the actor token that created the session.</summary>
    public string ActorIssuer { get; init; } = string.Empty;

    /// <summary>Gateway environment the session was created in.</summary>
    public string Environment { get; init; } = string.Empty;

    /// <summary>Negotiated MCP protocol version.</summary>
    public string ProtocolVersion { get; init; } = string.Empty;

    /// <summary>Creation time (absolute lifetime anchor).</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Last activity time (idle timeout anchor).</summary>
    public DateTimeOffset LastSeenAt { get; set; }

    /// <summary>Backend MCP sessions by server key and (hashed) subject.</summary>
    public Dictionary<string, BackendSession> BackendSessions { get; init; } = new();
}

/// <summary>
/// The gateway's own MCP session with one backend server, on behalf of one agent session.
/// </summary>
/// <param name="SessionId">Backend <c>Mcp-Session-Id</c>, or <c>null</c> for stateless servers.</param>
/// <param name="ProtocolVersion">Protocol version negotiated with the backend.</param>
public sealed record BackendSession(string? SessionId, string ProtocolVersion);
