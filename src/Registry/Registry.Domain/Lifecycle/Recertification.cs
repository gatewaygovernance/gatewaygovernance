using Registry.Domain.Common;

namespace Registry.Domain.Lifecycle;

/// <summary>
/// Outcome of a recertification (SP-05, ADR-0012 decision 7).
/// </summary>
public enum RecertificationDecision
{
    /// <summary>Keep the agent and its scopes; the clock restarts.</summary>
    Renew,

    /// <summary>Keep the agent with fewer scopes; the reduction goes through the contract workflow and the clock restarts.</summary>
    Reduce,

    /// <summary>Retire the agent.</summary>
    Retire,
}

/// <summary>
/// One recertification decision, with the grants the reviewer saw and which of them were added since the previous
/// cycle, so accumulated scope is reviewed rather than inherited.
/// </summary>
public sealed class Recertification : IAuditable
{
    private Recertification()
    {
    }

    /// <summary>Record id.</summary>
    public Guid Id { get; private set; }

    /// <summary>Agent.</summary>
    public Guid AgentId { get; private set; }

    /// <summary>Decision.</summary>
    public RecertificationDecision Decision { get; private set; }

    /// <summary>Who decided.</summary>
    public string DecidedBy { get; private set; } = string.Empty;

    /// <summary>When.</summary>
    public DateTimeOffset DecidedAt { get; private set; }

    /// <summary>Reviewer's notes; required unless the decision is a plain renewal.</summary>
    public string? Notes { get; private set; }

    /// <summary>Grants in force when the decision was made (<c>persona/server/tool</c>).</summary>
    public List<string> GrantsReviewed { get; private set; } = [];

    /// <summary>Grants in force now that were not in force at the previous recertification.</summary>
    public List<string> GrantsAdded { get; private set; } = [];

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Records a decision.
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="decision">Decision.</param>
    /// <param name="decidedBy">Reviewer.</param>
    /// <param name="notes">Notes; required for reduce and retire.</param>
    /// <param name="grants">Grants in force now.</param>
    /// <param name="previous">The previous recertification, if any.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The record.</returns>
    /// <exception cref="DomainRuleException">When a reduce or retire decision has no notes.</exception>
    public static Recertification Record(
        Guid agentId, RecertificationDecision decision, string decidedBy, string? notes, IReadOnlyCollection<string> grants, Recertification? previous, DateTimeOffset now)
    {
        if (decision != RecertificationDecision.Renew && Guard.Optional(notes) is null)
        {
            throw new DomainRuleException("recertification.notes_required", $"A {decision.ToString().ToLowerInvariant()} decision needs notes saying what changes.");
        }

        var reviewed = TextSets.Normalize(grants);
        return new Recertification
        {
            Id = Guid.NewGuid(),
            AgentId = agentId,
            Decision = decision,
            DecidedBy = Guard.NotBlank(decidedBy, "decidedBy"),
            DecidedAt = now,
            Notes = Guard.Optional(notes),
            GrantsReviewed = [.. reviewed],
            GrantsAdded = [.. reviewed.Except(previous?.GrantsReviewed ?? [], StringComparer.Ordinal)],
        };
    }

    /// <inheritdoc />
    public object ToAuditSnapshot() => new { Id, AgentId, Decision, DecidedBy, DecidedAt, Notes, GrantsReviewed, GrantsAdded };
}
