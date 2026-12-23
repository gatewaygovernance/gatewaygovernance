using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Observability.Core.Analytics;
using Observability.Core.Directory;
using Observability.Core.Model;
using Observability.Core.Replay;

namespace Observability.Web.Api;

/// <summary>
/// A call's outcome: the value when the API answered with success, else the status and the API's message.
/// </summary>
/// <typeparam name="T">Value type.</typeparam>
/// <param name="Status">HTTP status.</param>
/// <param name="Value">Value, on success.</param>
/// <param name="Problem">The API's message, otherwise.</param>
public sealed record ApiResult<T>(HttpStatusCode Status, T? Value, string? Problem = null)
{
    /// <summary>Whether the call succeeded.</summary>
    public bool Ok => (int)Status is >= 200 and < 300 && Value is not null;
}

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
public sealed class ControlPlaneClient(HttpClient http)
{
    /// <summary>Longest message from the API shown on a page.</summary>
    public const int MaxProblem = 300;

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

    private async Task<ApiResult<T>> GetAsync<T>(string path, CancellationToken cancellationToken) =>
        await SendAsync<T>(new HttpRequestMessage(HttpMethod.Get, path), cancellationToken);

    private async Task<ApiResult<T>> PostAsync<T>(string path, object body, CancellationToken cancellationToken) =>
        await SendAsync<T>(new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body, options: JsonSerializerOptions.Web) }, cancellationToken);

    /// <summary>
    /// Sends a call; a failure to reach the API is a 502 with a message, never an exception on the page.
    /// </summary>
    private async Task<ApiResult<T>> SendAsync<T>(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            using (request)
            using (var response = await http.SendAsync(request, cancellationToken))
            {
                if (response.IsSuccessStatusCode)
                    return new ApiResult<T>(response.StatusCode, await response.Content.ReadFromJsonAsync<T>(JsonSerializerOptions.Web, cancellationToken));
                return new ApiResult<T>(response.StatusCode, default, Problem(await response.Content.ReadAsStringAsync(cancellationToken)));
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new ApiResult<T>(HttpStatusCode.BadGateway, default, "The control-plane API is unavailable.");
        }
    }

    /// <summary>
    /// The API's message: a JSON string, or the body as text, shortened.
    /// </summary>
    private static string? Problem(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        string text;
        try
        {
            text = JsonSerializer.Deserialize<string>(body) ?? body;
        }
        catch (JsonException)
        {
            text = body;
        }

        return text.Length > MaxProblem ? text[..MaxProblem] : text;
    }
}
