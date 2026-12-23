using Registry.Domain.Common;

namespace Registry.Domain.Agents;

/// <summary>
/// One evaluation result for an agent (EV-I04, EV-O01, ADR-0016 decision 2): which suite ran, the score, and the
/// dataset and its owner. Results are append-only; the latest is shown on the agent and at recertification.
/// </summary>
public sealed class AgentEvaluation : IAuditable
{
    private AgentEvaluation()
    {
    }

    /// <summary>Record id.</summary>
    public Guid Id { get; private set; }

    /// <summary>Agent.</summary>
    public Guid AgentId { get; private set; }

    /// <summary>Evaluation suite.</summary>
    public string Suite { get; private set; } = string.Empty;

    /// <summary>Score, 0-1.</summary>
    public double Score { get; private set; }

    /// <summary>Dataset evaluated against.</summary>
    public string Dataset { get; private set; } = string.Empty;

    /// <summary>Owner of the dataset.</summary>
    public string DatasetOwner { get; private set; } = string.Empty;

    /// <summary>When the evaluation ran.</summary>
    public DateTimeOffset EvaluatedAt { get; private set; }

    /// <summary>Link to the run's evidence.</summary>
    public string? Evidence { get; private set; }

    /// <summary>Who recorded it.</summary>
    public string RecordedBy { get; private set; } = string.Empty;

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Records a result.
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="suite">Suite.</param>
    /// <param name="score">Score, 0-1.</param>
    /// <param name="dataset">Dataset.</param>
    /// <param name="datasetOwner">Dataset owner.</param>
    /// <param name="evaluatedAt">When it ran; not in the future.</param>
    /// <param name="evidence">Evidence link.</param>
    /// <param name="recordedBy">Recording principal.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The record.</returns>
    /// <exception cref="DomainRuleException">When a value is missing or out of range.</exception>
    public static AgentEvaluation Record(
        Guid agentId, string suite, double score, string dataset, string datasetOwner, DateTimeOffset evaluatedAt, string? evidence, string recordedBy, DateTimeOffset now)
    {
        if (score is < 0 or > 1 || double.IsNaN(score)) throw new DomainRuleException("evaluation.score_invalid", "The score must be between 0 and 1.");
        if (evaluatedAt > now.AddMinutes(5)) throw new DomainRuleException("evaluation.in_future", "An evaluation cannot be dated in the future.");
        return new AgentEvaluation
        {
            Id = Guid.NewGuid(),
            AgentId = agentId,
            Suite = Guard.NotBlank(suite, "suite"),
            Score = score,
            Dataset = Guard.NotBlank(dataset, "dataset"),
            DatasetOwner = Guard.NotBlank(datasetOwner, "datasetOwner"),
            EvaluatedAt = evaluatedAt,
            Evidence = Guard.Optional(evidence),
            RecordedBy = Guard.NotBlank(recordedBy, "recordedBy"),
        };
    }

    /// <inheritdoc />
    public object ToAuditSnapshot() => new { Id, AgentId, Suite, Score, Dataset, DatasetOwner, EvaluatedAt, Evidence, RecordedBy };
}

/// <summary>
/// Where an alert of one severity goes for an agent (CP-O04, ADR-0016 decision 3). The sponsor is the fallback.
/// </summary>
/// <param name="Severity"><c>info</c>, <c>warn</c> or <c>critical</c>.</param>
/// <param name="Role">Receiving role or team.</param>
/// <param name="Channel">Delivery channel (pager service, queue, mailbox).</param>
/// <param name="AckSlaMinutes">Minutes within which the alert must be acknowledged.</param>
public sealed record EscalationRoute(string Severity, string Role, string Channel, int AckSlaMinutes)
{
    /// <summary>Accepted severities.</summary>
    public static IReadOnlyList<string> Severities { get; } = ["info", "warn", "critical"];

    /// <summary>
    /// Validates and normalizes routes: known severities, one route per severity, a role and channel, and an SLA of
    /// one minute to one week.
    /// </summary>
    /// <param name="routes">Declared routes.</param>
    /// <returns>Routes sorted by severity.</returns>
    /// <exception cref="DomainRuleException">When a route is invalid or a severity repeats.</exception>
    public static List<EscalationRoute> Normalize(IEnumerable<EscalationRoute>? routes)
    {
        var normalized = (routes ?? []).Select(r =>
        {
            var severity = Guard.NotBlank(r.Severity, "escalation.severity").ToLowerInvariant();
            if (!Severities.Contains(severity)) throw new DomainRuleException("agent.escalation_severity_invalid", $"Escalation severity '{r.Severity}' is not one of {string.Join(", ", Severities)}.");
            return new EscalationRoute(severity, Guard.NotBlank(r.Role, "escalation.role"), Guard.NotBlank(r.Channel, "escalation.channel"), Guard.InRange(r.AckSlaMinutes, 1, 10_080, "escalation.ackSlaMinutes"));
        }).OrderBy(r => r.Severity, StringComparer.Ordinal).ToList();
        if (normalized.GroupBy(r => r.Severity).FirstOrDefault(g => g.Count() > 1) is { } duplicate)
        {
            throw new DomainRuleException("agent.escalation_duplicate", $"Severity '{duplicate.Key}' has more than one escalation route.");
        }

        return normalized;
    }
}
