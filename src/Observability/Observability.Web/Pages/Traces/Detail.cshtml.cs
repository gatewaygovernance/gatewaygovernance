using Microsoft.AspNetCore.Mvc;
using Observability.Core.Model;
using Observability.Core.Replay;
using Observability.Web.Api;

namespace Observability.Web.Pages.Traces;

/// <summary>
/// One trace: its spans as a tree, scores, feedback, replays, and the feedback and replay forms (OB-F04, OB-F12,
/// OB-F13, OB-F15).
/// </summary>
/// <param name="api">The control-plane API.</param>
public sealed class DetailModel(ControlPlaneClient api) : UiPage(api)
{
    /// <summary>Deepest indentation shown.</summary>
    public const int MaxDepth = 8;

    /// <summary>The trace.</summary>
    public TraceDetail? Trace { get; private set; }

    /// <summary>Spans in tree order with their depth.</summary>
    public IReadOnlyList<(SpanRecord Span, int Depth)> Tree { get; private set; } = [];

    /// <summary>Replays of the trace.</summary>
    public IReadOnlyList<ReplayRecord> Replays { get; private set; } = [];

    /// <summary>Targets the trace can replay on.</summary>
    public IReadOnlyList<ReplayTargetView> Targets { get; private set; } = [];

    /// <summary>What was just saved, if anything.</summary>
    public string? Saved { get; private set; }

    /// <summary>
    /// Loads the trace.
    /// </summary>
    /// <param name="traceId">Trace.</param>
    /// <param name="saved">What a redirect after a post saved.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page.</returns>
    public async Task<IActionResult> OnGetAsync(string traceId, string? saved, CancellationToken cancellationToken)
    {
        Saved = saved == "feedback" ? "Feedback saved." : null;
        return await LoadAsync(traceId, cancellationToken) ?? Page();
    }

    /// <summary>
    /// Attaches feedback, then shows the trace again.
    /// </summary>
    /// <param name="traceId">Trace.</param>
    /// <param name="kind"><c>rating</c>, <c>flag</c> or <c>comment</c>.</param>
    /// <param name="rating">Rating 1 to 5.</param>
    /// <param name="comment">Comment.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A redirect, or the page with the API's message.</returns>
    public async Task<IActionResult> OnPostFeedbackAsync(string traceId, string kind, int? rating, string? comment, CancellationToken cancellationToken)
    {
        var result = await Api.FeedbackAsync(traceId, new FeedbackRequest(kind, rating, string.IsNullOrWhiteSpace(comment) ? null : comment), cancellationToken);
        if (result.Ok) return Redirect($"/traces/{Uri.EscapeDataString(traceId)}?saved=feedback");
        return await LoadAsync(traceId, cancellationToken) ?? Failed(result);
    }

    /// <summary>
    /// Replays the trace on a target and opens the comparison view.
    /// </summary>
    /// <param name="traceId">Trace.</param>
    /// <param name="target">Target name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A redirect to the comparison, or the page with the API's message.</returns>
    public async Task<IActionResult> OnPostReplayAsync(string traceId, string target, CancellationToken cancellationToken)
    {
        var result = await Api.ReplayAsync(traceId, target, cancellationToken);
        if (result.Ok) return Redirect($"/replays/{result.Value!.Id}");
        return await LoadAsync(traceId, cancellationToken) ?? Failed(result);
    }

    /// <summary>
    /// Loads the trace, its replays and its replay targets.
    /// </summary>
    /// <returns><c>null</c> when loaded, else the response for the failure.</returns>
    private async Task<IActionResult?> LoadAsync(string traceId, CancellationToken cancellationToken)
    {
        var trace = await Api.TraceAsync(traceId, cancellationToken);
        if (!trace.Ok) return Failed(trace);
        Trace = trace.Value!;
        Tree = Order(Trace.Spans);
        Replays = (await Api.ReplaysAsync(traceId, cancellationToken)).Value ?? [];
        if (CanReplay && Trace.Trace.AgentId is { } agentId) Targets = (await Api.ReplayTargetsAsync(agentId, cancellationToken)).Value ?? [];
        return null;
    }

    /// <summary>
    /// Spans depth first, children by start time; spans whose parent is missing are roots.
    /// </summary>
    private static List<(SpanRecord, int)> Order(IReadOnlyList<SpanRecord> spans)
    {
        var ids = spans.Select(s => s.SpanId).ToHashSet(StringComparer.Ordinal);
        var children = spans.Where(s => s.ParentSpanId is not null && ids.Contains(s.ParentSpanId)).ToLookup(s => s.ParentSpanId!, StringComparer.Ordinal);
        var ordered = new List<(SpanRecord, int)>();
        void Visit(SpanRecord span, int depth)
        {
            ordered.Add((span, Math.Min(depth, MaxDepth)));
            foreach (var child in children[span.SpanId].OrderBy(c => c.StartTime)) Visit(child, depth + 1);
        }

        foreach (var root in spans.Where(s => s.ParentSpanId is null || !ids.Contains(s.ParentSpanId)).OrderBy(s => s.StartTime)) Visit(root, 0);
        return ordered;
    }
}
