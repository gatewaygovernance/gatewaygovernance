using System.Collections.Concurrent;
using Gateway.Core.Policy;

namespace Gateway.Policy.Caching;

/// <summary>
/// In-process <see cref="IToolListChangeSignal"/>. An agent's version is its own change count plus the global change
/// count; waiters hold the task of the current generation, which completes on the next change.
/// </summary>
public sealed class ToolListChangeSignal : IToolListChangeSignal
{
    private readonly ConcurrentDictionary<Guid, Generation> _agents = new();
    private readonly object _gate = new();
    private Generation _global = new(0);

    /// <inheritdoc />
    public long Version(Guid agentId)
    {
        lock (_gate)
        {
            return _global.Version + Agent(agentId).Version;
        }
    }

    /// <inheritdoc />
    public async Task<long> WaitForChangeAsync(Guid agentId, long seen, CancellationToken cancellationToken)
    {
        while (true)
        {
            Task wait;
            lock (_gate)
            {
                var version = _global.Version + Agent(agentId).Version;
                if (version > seen) return version;
                wait = Task.WhenAny(_global.Changed.Task, Agent(agentId).Changed.Task);
            }

            await wait.WaitAsync(cancellationToken);
        }
    }

    /// <inheritdoc />
    public void Notify(Guid? agentId)
    {
        Generation completed;
        lock (_gate)
        {
            if (agentId is { } id)
            {
                completed = Agent(id);
                _agents[id] = new Generation(completed.Version + 1);
            }
            else
            {
                completed = _global;
                _global = new Generation(completed.Version + 1);
            }
        }

        completed.Changed.TrySetResult();
    }

    /// <summary>
    /// The agent's current generation (created on first use).
    /// </summary>
    private Generation Agent(Guid agentId) => _agents.GetOrAdd(agentId, _ => new Generation(0));

    /// <summary>
    /// One generation: its version and the task completed when it ends.
    /// </summary>
    private sealed class Generation(long version)
    {
        /// <summary>Version of this generation.</summary>
        public long Version { get; } = version;

        /// <summary>Completed when the next change starts a new generation.</summary>
        public TaskCompletionSource Changed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
