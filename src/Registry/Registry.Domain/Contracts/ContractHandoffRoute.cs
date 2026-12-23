using Registry.Domain.Common;

namespace Registry.Domain.Contracts;

/// <summary>
/// Where an agent hands one persona's tasks to a person (AR-F11, AR-F12, ADR-0021), as an approved contract term: the
/// receiving role and channel, the acknowledgement SLA, the fallback when no one acknowledges, whether the raw transcript
/// may travel, and whether the receiving side is a person reachable in real time.
/// </summary>
/// <param name="Persona">Persona the route is for.</param>
/// <param name="Role">Receiving role (e.g. <c>pharmacy-support</c>).</param>
/// <param name="Channel">Channel name, resolved to an endpoint by the agent's deployment.</param>
/// <param name="AckMinutes">Minutes within which a person or system must acknowledge (AR-F14).</param>
/// <param name="Fallback"><c>hold</c> (wait, with a notice) or <c>close</c> (safe closure with next steps).</param>
/// <param name="TranscriptAllowed">Whether the raw transcript may be sent (AR-F13); otherwise a redacted summary.</param>
/// <param name="RealTime">Whether the role is a person reachable in real time (required from tier 3, AR-F12).</param>
public sealed record ContractHandoffRoute(string Persona, string Role, string Channel, int AckMinutes, string Fallback, bool TranscriptAllowed = false, bool RealTime = false)
{
    /// <summary>Fallback: the task waits with a notice.</summary>
    public const string Hold = "hold";

    /// <summary>Fallback: the task is closed safely with next steps.</summary>
    public const string Close = "close";

    /// <summary>Longest allowed acknowledgement SLA.</summary>
    public const int MaxAckMinutes = 24 * 60;

    /// <summary>
    /// Validates routes against the contract's grants: each names a granted persona, once, with a role, a channel, an SLA
    /// in range and a known fallback. When any route is declared, every granted persona needs one, so no person served
    /// by the agent can be dropped silently.
    /// </summary>
    /// <param name="routes">Declared routes.</param>
    /// <param name="grantedPersonas">Personas the contract grants.</param>
    /// <returns>Normalized routes.</returns>
    /// <exception cref="DomainRuleException">When a route is invalid, repeated, or a granted persona has none.</exception>
    public static List<ContractHandoffRoute> Normalize(IEnumerable<ContractHandoffRoute>? routes, IReadOnlyCollection<string> grantedPersonas)
    {
        var normalized = (routes ?? []).Select(r =>
        {
            var fallback = Guard.NotBlank(r.Fallback, "fallback").ToLowerInvariant();
            if (fallback is not (Hold or Close)) throw new DomainRuleException("contract.handoff_fallback", $"Handoff fallback must be '{Hold}' or '{Close}'.");
            if (r.AckMinutes is < 1 or > MaxAckMinutes) throw new DomainRuleException("contract.handoff_sla", $"Handoff acknowledgement must be 1 to {MaxAckMinutes} minutes.");
            return new ContractHandoffRoute(
                Guard.NotBlank(r.Persona, "persona"), Guard.NotBlank(r.Role, "role"), Guard.NotBlank(r.Channel, "channel"), r.AckMinutes, fallback, r.TranscriptAllowed, r.RealTime);
        }).ToList();

        if (normalized.GroupBy(r => r.Persona).FirstOrDefault(g => g.Count() > 1) is { } duplicate)
        {
            throw new DomainRuleException("contract.handoff_duplicate", $"Persona '{duplicate.Key}' has more than one handoff route.");
        }

        var unknown = normalized.Select(r => r.Persona).Except(grantedPersonas, StringComparer.Ordinal).ToList();
        if (unknown.Count > 0) throw new DomainRuleException("contract.handoff_persona_unknown", $"Handoff routes name personas the contract does not grant: {string.Join(", ", unknown)}.");

        var missing = normalized.Count == 0 ? [] : grantedPersonas.Except(normalized.Select(r => r.Persona), StringComparer.Ordinal).ToList();
        if (missing.Count > 0) throw new DomainRuleException("contract.handoff_missing", $"Every granted persona needs a handoff route; missing: {string.Join(", ", missing)}.");
        return normalized;
    }
}
