using Gateway.Core.Pipeline;
using Platform.Policy;

namespace Gateway.Core.Policy;

/// <summary>
/// The capability (tool, prompt or resource) a request was authorized for, with the grant and pinned catalog entry
/// that authorize it. Set by the authorization stages and read by every kind-independent consumer: rate limiting,
/// credential forwarding scope, inspection and audit.
/// </summary>
/// <param name="Kind">Capability kind (<see cref="CapabilityKinds"/>).</param>
/// <param name="ExposedName">Name the agent sees and audit records name (never a resource URI).</param>
/// <param name="Server">Hosting server.</param>
/// <param name="Entry">Pinned catalog entry.</param>
/// <param name="Grant">Authorizing grant.</param>
public sealed record ResolvedCapability(string Kind, string ExposedName, CatalogServerDto Server, ICatalogCapabilityDto Entry, PolicyGrantDto Grant)
{
    /// <summary>Context item holding the resolved capability.</summary>
    public const string Item = "policy.capability";

    /// <summary>Data classes the persona's grant allows.</summary>
    public IReadOnlySet<string> GrantedDataClasses => Grant.DataClasses.ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Rate-limit counter key for this capability and agent (tools keep their original key shape).
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <returns>The key.</returns>
    public string RateKey(Guid agentId) =>
        Kind == CapabilityKinds.Tool ? $"{agentId}:{Server.Key}:{Entry.Name}" : $"{agentId}:{Server.Key}:{Kind}:{Entry.Name}";

    /// <summary>
    /// The capability resolved for a request, if any.
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <returns>The capability, or <c>null</c>.</returns>
    public static ResolvedCapability? Of(GatewayContext context) =>
        context.Items.TryGetValue(Item, out var value) ? value as ResolvedCapability : null;

    /// <summary>
    /// The capability resolved for a request.
    /// </summary>
    /// <param name="context">Request context.</param>
    /// <returns>The capability.</returns>
    /// <exception cref="InvalidOperationException">When authorization has not run.</exception>
    public static ResolvedCapability Required(GatewayContext context) =>
        Of(context) ?? throw new InvalidOperationException("Capability authorization has not run.");
}
