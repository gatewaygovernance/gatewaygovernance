using Observability.Core.Model;
using Observability.Core.Packs;
using Observability.Core.Replay;

namespace Observability.Core.Storage;

/// <summary>
/// The control plane's store. Writes are durable when the call returns and idempotent per trace and span id, so an
/// exporter's retry never duplicates a span (ADR-0023 decision 3).
/// </summary>
public interface IObservabilityStore
{
    /// <summary>
    /// Creates the schema when missing.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    Task InitializeAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Stores spans and updates their traces' attribution in one transaction.
    /// </summary>
    /// <param name="spans">Spans.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task completing once committed.</returns>
    Task WriteAsync(IReadOnlyList<SpanRecord> spans, CancellationToken cancellationToken);

    /// <summary>
    /// One trace, without content.
    /// </summary>
    /// <param name="traceId">Trace id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The trace, or <c>null</c>.</returns>
    Task<TraceDetail?> TraceAsync(string traceId, CancellationToken cancellationToken);

    /// <summary>
    /// A trace's captured content that has not expired.
    /// </summary>
    /// <param name="traceId">Trace id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Content per span.</returns>
    Task<IReadOnlyList<SpanContentView>> ContentAsync(string traceId, CancellationToken cancellationToken);

    /// <summary>
    /// Searches traces, newest first.
    /// </summary>
    /// <param name="filter">Filter.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Traces.</returns>
    Task<IReadOnlyList<TraceSummary>> SearchAsync(TraceFilter filter, CancellationToken cancellationToken);

    /// <summary>
    /// Raw counts for an agent's signals.
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="from">Window start.</param>
    /// <param name="to">Window end.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Counts.</returns>
    Task<SignalCounts> SignalsAsync(Guid agentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    /// <summary>
    /// An agent's drift profile over a window.
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="from">Window start.</param>
    /// <param name="to">Window end.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Profile.</returns>
    Task<WindowProfile> ProfileAsync(Guid agentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    /// <summary>
    /// An agent's spend.
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="now">Current time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Spend this month and over the last seven days, with attribution.</returns>
    Task<CostData> CostAsync(Guid agentId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Totals per agent over a window.
    /// </summary>
    /// <param name="from">Window start.</param>
    /// <param name="to">Window end.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Totals.</returns>
    Task<IReadOnlyList<AgentTotals>> TotalsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    /// <summary>
    /// Records feedback.
    /// </summary>
    /// <param name="feedback">Feedback.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    Task AddFeedbackAsync(TraceFeedback feedback, CancellationToken cancellationToken);

    /// <summary>
    /// Feedback on an agent's traces, newest first.
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="kind">Kind, or <c>null</c> for all.</param>
    /// <param name="since">Earliest feedback.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Feedback.</returns>
    Task<IReadOnlyList<TraceFeedback>> FeedbackAsync(Guid agentId, string? kind, DateTimeOffset since, CancellationToken cancellationToken);

    /// <summary>
    /// An agent's pack.
    /// </summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The pack, or <c>null</c>.</returns>
    Task<DashboardPack?> PackAsync(Guid agentId, CancellationToken cancellationToken);

    /// <summary>
    /// Every provisioned pack.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Packs.</returns>
    Task<IReadOnlyList<DashboardPack>> PacksAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Stores a pack.
    /// </summary>
    /// <param name="pack">Pack.</param>
    /// <param name="onlyIfMissing">Keep an existing pack (provisioning is idempotent).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> when written.</returns>
    Task<bool> SavePackAsync(DashboardPack pack, bool onlyIfMissing, CancellationToken cancellationToken);

    /// <summary>
    /// Traces with captured content and no online score yet.
    /// </summary>
    /// <param name="since">Earliest trace start.</param>
    /// <param name="limit">Most traces.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Candidates.</returns>
    Task<IReadOnlyList<CapturedTrace>> UnscoredAsync(DateTimeOffset since, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Records online scores.
    /// </summary>
    /// <param name="scores">Scores.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    Task AddScoresAsync(IReadOnlyList<OnlineScore> scores, CancellationToken cancellationToken);

    /// <summary>
    /// Records a replay (OB-F15).
    /// </summary>
    /// <param name="replay">Replay.</param>
    /// <param name="answer">The replayed answer, masked.</param>
    /// <param name="answerExpiresAt">When the answer is cleared, as captured content is.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    Task AddReplayAsync(ReplayRecord replay, string? answer, DateTimeOffset answerExpiresAt, CancellationToken cancellationToken);

    /// <summary>
    /// One replay.
    /// </summary>
    /// <param name="replayId">Replay id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The replay, or <c>null</c>.</returns>
    Task<ReplayRecord?> ReplayAsync(Guid replayId, CancellationToken cancellationToken);

    /// <summary>
    /// A trace's replays, newest first.
    /// </summary>
    /// <param name="traceId">Original trace.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Replays.</returns>
    Task<IReadOnlyList<ReplayRecord>> ReplaysAsync(string traceId, CancellationToken cancellationToken);

    /// <summary>
    /// A replay's masked answer, while it has not expired.
    /// </summary>
    /// <param name="replayId">Replay id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The answer, or <c>null</c>.</returns>
    Task<string?> ReplayAnswerAsync(Guid replayId, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes expired spans and traces and clears expired content.
    /// </summary>
    /// <param name="now">Current time.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What was removed.</returns>
    Task<PurgeResult> PurgeAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Stored size per agent.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Sizes.</returns>
    Task<IReadOnlyList<AgentStorage>> StorageAsync(CancellationToken cancellationToken);
}
