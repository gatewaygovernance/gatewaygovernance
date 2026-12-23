using System.Text.Json.Nodes;

namespace Gateway.Core.Protocol;

/// <summary>
/// Caching hints on cacheable results (MCP 2026-07-28, SEP-2549: <c>ttlMs</c> and <c>cacheScope</c>). Gateway results
/// are always <c>private</c>: the tool list is filtered per agent and persona, so a shared cache must never serve it
/// to another authorization context.
/// </summary>
public static class CacheHints
{
    /// <summary>Scope for results that may only be reused within the same authorization context.</summary>
    public const string Private = "private";

    /// <summary>
    /// Adds the hints to a modern result (legacy results carry none).
    /// </summary>
    /// <param name="result">Result object.</param>
    /// <param name="stateless">Whether the request is modern.</param>
    /// <param name="ttl">Freshness hint.</param>
    public static void Apply(JsonObject result, bool stateless, TimeSpan ttl)
    {
        if (!stateless) return;
        result["ttlMs"] = (long)Math.Max(0, ttl.TotalMilliseconds);
        result["cacheScope"] = Private;
    }
}
