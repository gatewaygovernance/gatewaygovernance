using System.Security.Claims;
using Observability.Core.Directory;
using Observability.Core.Security;

namespace Observability.Api.Security;

/// <summary>
/// What a caller may see (OB-O03): an operator sees every agent; a reader sees the agents they sponsor, matched on
/// their registry identity; nobody else sees any.
/// </summary>
/// <param name="directory">Registry agents and people.</param>
public sealed class ViewerScope(IAgentDirectory directory)
{
    /// <summary>
    /// The agents a caller may see.
    /// </summary>
    /// <param name="user">Caller.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>null</c> for every agent, else the visible agent ids (possibly none).</returns>
    public async Task<IReadOnlySet<Guid>?> AgentsAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        if (user.IsInRole(ObservabilityRoles.Operator)) return null;
        if (!user.IsInRole(ObservabilityRoles.Reader) || user.Subject() is not { } subject) return new HashSet<Guid>();
        var persons = await directory.PersonsAsync(subject, cancellationToken);
        if (persons.Count == 0) return new HashSet<Guid>();
        return (await directory.AgentsAsync(cancellationToken)).Where(a => persons.Any(a.IsSponsoredBy)).Select(a => a.Id).ToHashSet();
    }

    /// <summary>
    /// Whether a caller may see one agent's data.
    /// </summary>
    /// <param name="user">Caller.</param>
    /// <param name="agentId">Agent, or <c>null</c> for an unattributed trace (operators only).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> when visible.</returns>
    public async Task<bool> CanSeeAsync(ClaimsPrincipal user, Guid? agentId, CancellationToken cancellationToken)
    {
        var scope = await AgentsAsync(user, cancellationToken);
        return scope is null || (agentId is { } id && scope.Contains(id));
    }
}
