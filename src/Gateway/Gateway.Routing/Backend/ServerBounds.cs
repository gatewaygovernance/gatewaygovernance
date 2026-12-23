using System.Text.Json.Nodes;
using Platform.Policy;

namespace Gateway.Routing.Backend;

/// <summary>
/// The limits that apply to one server's calls (MS-F09, ADR-0013 decision 6): its registered bounds, each capped by
/// the gateway's own <see cref="BackendOptions"/> ceiling, so a registration can only tighten a limit.
/// </summary>
/// <param name="Timeout">Longest call.</param>
/// <param name="MaxResponseBytes">Largest reply.</param>
/// <param name="MaxItems">Most entries in a reply's result list, or <c>null</c> for no item bound.</param>
public sealed record ServerBounds(TimeSpan Timeout, int MaxResponseBytes, int? MaxItems)
{
    /// <summary>Result lists counted against <see cref="MaxItems"/>.</summary>
    private static readonly string[] ListProperties = ["content", "tools", "prompts", "resources", "resourceTemplates", "contents"];

    /// <summary>
    /// Returns the limits for a server.
    /// </summary>
    /// <param name="server">Server.</param>
    /// <param name="options">Gateway ceilings.</param>
    /// <returns>The effective limits.</returns>
    public static ServerBounds For(CatalogServerDto server, BackendOptions options)
    {
        var bounds = server.Bounds;
        var timeout = bounds?.TimeoutSeconds is { } seconds && TimeSpan.FromSeconds(seconds) < options.RequestTimeout ? TimeSpan.FromSeconds(seconds) : options.RequestTimeout;
        var maxBytes = bounds?.MaxResponseBytes is { } bytes ? Math.Min(bytes, options.MaxResponseBytes) : options.MaxResponseBytes;
        return new ServerBounds(timeout, maxBytes, bounds?.MaxItems);
    }

    /// <summary>
    /// Returns the length of the longest result list in a JSON-RPC reply.
    /// </summary>
    /// <param name="body">Reply.</param>
    /// <returns>Entry count; 0 when there is none.</returns>
    public static int ItemCount(JsonObject? body) =>
        body?["result"] is JsonObject result
            ? ListProperties.Select(p => result[p] is JsonArray list ? list.Count : 0).Max()
            : 0;
}

/// <summary>
/// A backend reply exceeded the size limit.
/// </summary>
public sealed class ResponseTooLargeException() : Exception("Backend response exceeds the size limit.");
