using System.Collections.Concurrent;

namespace Platform.State.Enforcement;

/// <summary>
/// Single-process enforcement store for development and tests.
/// </summary>
/// <param name="clock">Time source.</param>
public sealed class InMemoryEnforcementStore(TimeProvider clock) : IEnforcementStore
{
    private readonly ConcurrentDictionary<Guid, EnforcementAction> _agents = new();
    private EnforcementAction? _global;

    /// <inheritdoc />
    public Task<EnforcementAction?> GetEffectiveAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (_global is { } global && global.IsInForce(now)) return Task.FromResult<EnforcementAction?>(global);
        return Task.FromResult(_agents.TryGetValue(agentId, out var own) && own.IsInForce(now) ? own : null);
    }

    /// <inheritdoc />
    public Task SetAsync(EnforcementAction action, CancellationToken cancellationToken)
    {
        var clear = action.Level == EnforcementLevel.Normal;
        if (action.AgentId is not { } agentId)
        {
            _global = clear ? null : action;
        }
        else if (clear)
        {
            _agents.TryRemove(agentId, out _);
        }
        else
        {
            _agents[agentId] = action;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<EnforcementAction>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EnforcementAction>>([.. _agents.Values, .. _global is null ? [] : new[] { _global }]);
}
