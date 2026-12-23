using System.Collections.Concurrent;
using Observability.Core.Directory;
using Platform.Alerts;
using Platform.Policy;

namespace Observability.Tests.Infrastructure;

/// <summary>
/// An in-memory registry: agents and people by subject.
/// </summary>
public sealed class FakeDirectory : IAgentDirectory
{
    private readonly ConcurrentDictionary<Guid, AgentProfile> _agents = new();
    private readonly ConcurrentDictionary<string, Guid> _people = new();

    /// <summary>
    /// Registers an agent.
    /// </summary>
    public AgentProfile Add(string key, Guid? sponsor = null, bool regulated = false, int tier = 2, string theme = "Claims", decimal? budget = null, Guid? id = null)
    {
        var agent = new AgentProfile(id ?? Guid.NewGuid(), key, key, sponsor ?? Guid.NewGuid(), [], tier, regulated, Guid.NewGuid(), theme,
            [new PolicyEscalationRouteDto("warn", "claims-oncall", "pager", 30), new PolicyEscalationRouteDto("critical", "platform-oncall", "pager", 5)], budget, budget is null ? null : "USD");
        _agents[agent.Id] = agent;
        return agent;
    }

    /// <summary>
    /// Registers a person.
    /// </summary>
    public Guid Person(string subject) => _people.GetOrAdd(subject, _ => Guid.NewGuid());

    /// <inheritdoc />
    public Task<IReadOnlyList<AgentProfile>> AgentsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AgentProfile>>(_agents.Values.ToList());

    /// <inheritdoc />
    public Task<AgentProfile?> FindAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(_agents.GetValueOrDefault(id));

    /// <inheritdoc />
    public Task<IReadOnlySet<Guid>> PersonsAsync(string subject, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<Guid>>(_people.TryGetValue(subject, out var id) ? new HashSet<Guid> { id } : new HashSet<Guid>());
}

/// <summary>
/// Captures published alerts.
/// </summary>
public sealed class CapturingAlerts : ISponsorAlertPublisher
{
    /// <summary>Published alerts.</summary>
    public ConcurrentQueue<SponsorAlert> Published { get; } = new();

    /// <inheritdoc />
    public Task PublishAsync(SponsorAlert alert, CancellationToken cancellationToken)
    {
        Published.Enqueue(alert);
        return Task.CompletedTask;
    }
}
