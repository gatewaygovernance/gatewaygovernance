using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Observability.Core.Analytics;
using Observability.Core.Directory;
using Observability.Core.Model;
using Observability.Core.Replay;

namespace Observability.Web.Api;

/// <summary>
/// Adds the signed-in user's access token to every call, so the API authorizes, scopes and audits the user, not the UI.
/// </summary>
/// <param name="accessor">HTTP context accessor.</param>
public sealed class UserTokenHandler(IHttpContextAccessor accessor) : DelegatingHandler
{
    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (accessor.HttpContext is { } context && await context.GetTokenAsync("access_token") is { } token)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await base.SendAsync(request, cancellationToken);
    }
}

/// <summary>
/// The control-plane API as the UI uses it. Every call carries the user's own token (<see cref="UserTokenHandler"/>).
/// </summary>
/// <param name="http">Client with the API's base address.</param>
public sealed class ControlPlaneClient(HttpClient http) : ApiClient(http, "control-plane API", JsonSerializerOptions.Web)
{
    /// <summary>Trace search parameters passed through to the API; nothing else in the page's query is.</summary>
    public static readonly IReadOnlyList<string> SearchFields =
        ["agentId", "persona", "session", "subject", "environment", "model", "promptVersion", "tool", "server", "kind", "decision", "reason", "error", "from", "to", "limit"];

    /// <summary>Visible agents.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Agents.</returns>
    public Task<ApiResult<List<AgentProfile>>> AgentsAsync(CancellationToken cancellationToken) => GetAsync<List<AgentProfile>>("v1/agents", cancellationToken);

    /// <summary>The stack health page: the latest vulnerability scans.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Stack health.</returns>
    public Task<ApiResult<Observability.Core.Health.StackHealth>> StackHealthAsync(CancellationToken cancellationToken) =>
        GetAsync<Observability.Core.Health.StackHealth>("v1/health", cancellationToken);

    /// <summary>An agent's dashboard.</summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Dashboard.</returns>
    public Task<ApiResult<AgentDashboard>> DashboardAsync(Guid agentId, CancellationToken cancellationToken) =>
        GetAsync<AgentDashboard>($"v1/agents/{agentId}/dashboard", cancellationToken);

    /// <summary>Searches traces.</summary>
    /// <param name="query">Search parameters (only <see cref="SearchFields"/> are sent).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Traces.</returns>
    public Task<ApiResult<List<TraceSummary>>> SearchAsync(IReadOnlyDictionary<string, string> query, CancellationToken cancellationToken) =>
        GetAsync<List<TraceSummary>>("v1/traces" + QueryString.Create(SearchFields.Where(query.ContainsKey).Select(f => KeyValuePair.Create(f, (string?)query[f]))), cancellationToken);

    /// <summary>One trace.</summary>
    /// <param name="traceId">Trace.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Trace.</returns>
    public Task<ApiResult<TraceDetail>> TraceAsync(string traceId, CancellationToken cancellationToken) =>
        GetAsync<TraceDetail>($"v1/traces/{Uri.EscapeDataString(traceId)}", cancellationToken);

    /// <summary>A trace's captured content.</summary>
    /// <param name="traceId">Trace.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Content per span.</returns>
    public Task<ApiResult<List<SpanContentView>>> ContentAsync(string traceId, CancellationToken cancellationToken) =>
        GetAsync<List<SpanContentView>>($"v1/traces/{Uri.EscapeDataString(traceId)}/content", cancellationToken);

    /// <summary>Attaches feedback.</summary>
    /// <param name="traceId">Trace.</param>
    /// <param name="feedback">Feedback.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored feedback.</returns>
    public Task<ApiResult<TraceFeedback>> FeedbackAsync(string traceId, FeedbackRequest feedback, CancellationToken cancellationToken) =>
        PostAsync<TraceFeedback>($"v1/traces/{Uri.EscapeDataString(traceId)}/feedback", feedback, cancellationToken);

    /// <summary>The replay targets of an agent.</summary>
    /// <param name="agentId">Agent.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Targets.</returns>
    public Task<ApiResult<List<ReplayTargetView>>> ReplayTargetsAsync(Guid agentId, CancellationToken cancellationToken) =>
        GetAsync<List<ReplayTargetView>>($"v1/agents/{agentId}/replay-targets", cancellationToken);

    /// <summary>A trace's replays.</summary>
    /// <param name="traceId">Trace.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Replays.</returns>
    public Task<ApiResult<List<ReplayRecord>>> ReplaysAsync(string traceId, CancellationToken cancellationToken) =>
        GetAsync<List<ReplayRecord>>($"v1/traces/{Uri.EscapeDataString(traceId)}/replays", cancellationToken);

    /// <summary>Replays a trace on a target.</summary>
    /// <param name="traceId">Trace.</param>
    /// <param name="target">Target name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The replay.</returns>
    public Task<ApiResult<ReplayRecord>> ReplayAsync(string traceId, string target, CancellationToken cancellationToken) =>
        PostAsync<ReplayRecord>($"v1/traces/{Uri.EscapeDataString(traceId)}/replays", new ReplayRequest(target), cancellationToken);

    /// <summary>A replay's comparison view.</summary>
    /// <param name="replayId">Replay.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Comparison.</returns>
    public Task<ApiResult<ReplayComparison>> ComparisonAsync(Guid replayId, CancellationToken cancellationToken) =>
        GetAsync<ReplayComparison>($"v1/replays/{replayId}", cancellationToken);
}
