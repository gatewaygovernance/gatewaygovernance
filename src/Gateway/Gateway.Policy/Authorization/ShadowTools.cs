using Platform.Identity;
using Platform.Identity.Assurance;
using Platform.Policy;

namespace Gateway.Policy.Authorization;

/// <summary>
/// Shadow mode's extra tools (plan item 7.2): attested catalog tools on the agent's servers that the contract does not
/// grant yet, listed and routed so the would-be denial can be observed. Only the grant itself is relaxed: the caller's
/// persona must be one the policy lists and must meet its identity provider and assurance (persona-assurance), a non-production
/// identity never reaches a regulated category (nonprod-data), and results are inspected against the data classes the
/// contract grants the persona, never the ones the tool declares. A name offered by more than one server, or containing
/// the namespace separator, is not offered.
/// </summary>
public static class ShadowTools
{
    /// <summary>
    /// Returns the shadow tools available to the caller.
    /// </summary>
    /// <param name="policy">Effective policy.</param>
    /// <param name="subject">Validated subject token, if any.</param>
    /// <param name="now">Evaluation time (for grant expiry).</param>
    /// <returns>The tools, each with a synthetic grant carrying the persona's contract-granted data classes.</returns>
    public static IReadOnlyList<ExposedTool> For(EffectivePolicyDto policy, ValidatedIdentity? subject, DateTimeOffset now)
    {
        if (subject?.Persona is not { } persona || policy.Personas?.Any(p => p.Id == persona) != true || SubjectAssurance.Check(policy, subject) is not null)
        {
            return [];
        }

        var granted = policy.Grants
            .Where(g => g.Persona == persona && (g.ExpiresAt is null || now < g.ExpiresAt))
            .SelectMany(g => g.DataClasses)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return policy.Servers
            .SelectMany(s => s.Tools
                .Where(t => t.Attested && !t.Name.Contains(GrantedCapabilities.NamespaceSeparator, StringComparison.Ordinal) && !GrantedCapabilities.IsRegulated(policy, t))
                .Select(t => (Server: s, Tool: t)))
            .GroupBy(t => t.Tool.Name, StringComparer.Ordinal)
            .Where(g => g.Count() == 1)
            .Select(g => g.First())
            .Select(t => new ExposedTool(t.Tool.Name, t.Server, t.Tool, new PolicyGrantDto(persona, t.Server.Key, t.Tool.Name, granted, null)))
            .ToList();
    }
}
