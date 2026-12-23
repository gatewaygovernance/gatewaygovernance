using McpServer.Sdk.Governance;
using McpServer.Sdk.Identity;
using Microsoft.AspNetCore.Http;
using Platform.Policy;

namespace McpServer.Sdk.Pipeline;

/// <summary>
/// One authorized call (a tool call, a prompt or a resource read), carried from the request guard to the filters and
/// the upstream handlers. Its presence is what lets a capability run: the filters refuse anything the guard did not
/// authorize.
/// </summary>
/// <param name="Caller">Agent and person.</param>
/// <param name="Capability">Governed capability.</param>
/// <param name="Policy">The agent's effective policy (access contract).</param>
/// <param name="Catalog">The capability as registered in the catalog.</param>
/// <param name="Audience">The persona's audience.</param>
/// <param name="Reidentify">Whether identifiers may leave the connector (GR-07).</param>
public sealed record McpCall(McpCaller Caller, IGovernedCapability Capability, EffectivePolicyDto Policy, ICatalogCapabilityDto Catalog, string Audience, bool Reidentify = false)
{
    private const string ItemKey = "mcp-server.call";

    private long _upstreamTicks;

    /// <summary>The tool, for a tool call.</summary>
    /// <exception cref="InvalidOperationException">When the call is not a tool call.</exception>
    public ToolDescriptor Tool => Capability as ToolDescriptor ?? throw new InvalidOperationException("The call is not a tool call.");

    /// <summary>Whether a domain system failed during the call.</summary>
    public bool UpstreamFailed { get; private set; }

    /// <summary>Time spent waiting for domain systems so far.</summary>
    public TimeSpan Upstream => TimeSpan.FromTicks(Interlocked.Read(ref _upstreamTicks));

    /// <summary>
    /// Records one domain-system call.
    /// </summary>
    /// <param name="elapsed">Elapsed time.</param>
    /// <param name="failed">Whether the domain system failed.</param>
    public void AddUpstream(TimeSpan elapsed, bool failed)
    {
        Interlocked.Add(ref _upstreamTicks, elapsed.Ticks);
        if (failed) UpstreamFailed = true;
    }

    /// <summary>
    /// Returns the call authorized for a request, if any.
    /// </summary>
    /// <param name="http">HTTP context.</param>
    /// <returns>The call, or <c>null</c>.</returns>
    public static McpCall? Of(HttpContext? http) => http?.Items[ItemKey] as McpCall;

    /// <summary>
    /// Attaches the call to its request.
    /// </summary>
    /// <param name="http">HTTP context.</param>
    public void Attach(HttpContext http) => http.Items[ItemKey] = this;
}
