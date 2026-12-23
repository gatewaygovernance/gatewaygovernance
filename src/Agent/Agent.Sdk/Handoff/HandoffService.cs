using System.Diagnostics;
using System.Net.Http.Json;
using Agent.Sdk.Identity;
using Agent.Sdk.State;
using Agent.Sdk.Telemetry;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Observability.Logging;

namespace Agent.Sdk.Handoff;

/// <summary>
/// Where a handoff stands.
/// </summary>
public enum HandoffState
{
    /// <summary>Delivered, waiting for a person or system to acknowledge.</summary>
    Open,

    /// <summary>A person or system acknowledged it.</summary>
    Acknowledged,

    /// <summary>Not acknowledged in time; the fallback ran and it still waits for a person.</summary>
    FellBack,

    /// <summary>Closed by its fallback.</summary>
    Closed,

    /// <summary>A person returned the task to the agent.</summary>
    Resumed,
}

/// <summary>
/// One handoff.
/// </summary>
/// <param name="Id">Handoff id (also the reference the user is given).</param>
/// <param name="ConversationId">Conversation.</param>
/// <param name="SubjectKey">The person's key (sealed at rest).</param>
/// <param name="Persona">The person's persona.</param>
/// <param name="Trigger">Why (<see cref="HandoffTriggers"/>).</param>
/// <param name="Role">Receiving role.</param>
/// <param name="Channel">Channel it was delivered to.</param>
/// <param name="Fallback">What happens at the SLA, as the route said when it was raised.</param>
/// <param name="TranscriptAllowed">Whether the route allowed the transcript.</param>
/// <param name="RaisedAt">When it was raised.</param>
/// <param name="AckDeadline">When the fallback runs if no one acknowledges.</param>
/// <param name="TraceParent">W3C trace context of the turn that raised it; the return continues it (OB-F14).</param>
/// <param name="State">Where it stands.</param>
/// <param name="ActedBy">The staff member who acknowledged or returned it (AU-01).</param>
public sealed record HandoffRecord(
    string Id, string ConversationId, string SubjectKey, string Persona, string Trigger, string Role, string Channel, HandoffFallback Fallback, bool TranscriptAllowed,
    DateTimeOffset RaisedAt, DateTimeOffset AckDeadline, string? TraceParent, HandoffState State = HandoffState.Open, string? ActedBy = null);

/// <summary>
/// The human-handoff primitive (AR-F04, AR-F11 to AR-F15). A handoff:
/// <list type="bullet">
/// <item>stops the agent: the conversation stays with a person until a person returns it;</item>
/// <item>is delivered to the persona's receiving role and channel as a work item, never as advisory text alone;</item>
/// <item>carries the summary (redacted unless the route allows the transcript), the person's reference, the trigger,
/// the trace id and the open task state, so the person does not re-ask;</item>
/// <item>falls back at its SLA (hold with a notice, or safe closure with next steps), so no user is dropped silently.</item>
/// </list>
/// </summary>
public sealed class HandoffService
{
    private const string OpenIndexSuffix = "handoffs:open";

    private readonly HandoffOptions _options;
    private readonly IHandoffRoutes _routes;
    private readonly AgentOptions _agent;
    private readonly SealedBlobs _blobs;
    private readonly ConversationStore _conversations;
    private readonly ContextAudit _audit;
    private readonly IHttpClientFactory _httpClients;
    private readonly IAgentCredential _credential;
    private readonly LogRedactor _redactor;
    private readonly TimeProvider _clock;
    private readonly ILogger<HandoffService> _logger;

    /// <summary>
    /// Creates the service.
    /// </summary>
    /// <param name="options">Handoff settings.</param>
    /// <param name="routes">Handoff routes (the contract's).</param>
    /// <param name="agent">Agent options.</param>
    /// <param name="blobs">Sealed storage.</param>
    /// <param name="conversations">Conversation state.</param>
    /// <param name="audit">Audit.</param>
    /// <param name="httpClients">HTTP client factory.</param>
    /// <param name="credential">The agent's credential.</param>
    /// <param name="clock">Time source.</param>
    /// <param name="logger">Logger.</param>
    public HandoffService(
        IOptions<HandoffOptions> options, IHandoffRoutes routes, IOptions<AgentOptions> agent, SealedBlobs blobs, ConversationStore conversations, ContextAudit audit,
        IHttpClientFactory httpClients, IAgentCredential credential, TimeProvider clock, ILogger<HandoffService> logger)
    {
        _options = options.Value;
        _routes = routes;
        _agent = agent.Value;
        _blobs = blobs;
        _conversations = conversations;
        _audit = audit;
        _httpClients = httpClients;
        _credential = credential;
        _redactor = LogRedactor.Default;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Named HTTP client for channels.</summary>
    public const string ClientName = "handoff-channel";

    /// <summary>
    /// Hands a conversation to a person. The conversation is marked handed off before delivery, so the agent stops
    /// whatever the channel does; a delivery failure runs the fallback at once.
    /// </summary>
    /// <param name="subjectKey">The person's key.</param>
    /// <param name="conversation">Conversation (with the turn so far).</param>
    /// <param name="trigger">Why.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The conversation as stored, handed off or held.</returns>
    /// <exception cref="HandoffRoutesUnavailableException">When the routes cannot be read.</exception>
    /// <exception cref="InvalidOperationException">When the persona has no route (callers check first).</exception>
    public async Task<Conversation> RaiseAsync(string subjectKey, Conversation conversation, string trigger, CancellationToken cancellationToken)
    {
        var route = await _routes.ForAsync(conversation.Persona, cancellationToken) ?? throw new InvalidOperationException($"Persona '{conversation.Persona}' has no handoff route.");
        using var span = AgentTelemetry.Source.StartActivity($"handoff {trigger}");
        span?.SetTag(AgentTelemetry.Tags.HandoffTrigger, trigger);
        span?.SetTag(AgentTelemetry.Tags.Persona, conversation.Persona);
        span?.SetTag(AgentTelemetry.Tags.ConversationId, conversation.Id);
        var now = _clock.GetUtcNow();
        var handoff = new HandoffRecord(
            $"h-{Guid.NewGuid():N}", conversation.Id, subjectKey, conversation.Persona, trigger, route.Role, route.Channel, route.Fallback, route.TranscriptAllowed,
            now, now.AddMinutes(route.AckMinutes),
            Activity.Current is { } activity ? $"00-{activity.TraceId}-{activity.SpanId}-01" : null);
        var handedOff = conversation with { State = ConversationState.HandedOff, HandoffId = handoff.Id, Notice = _options.HandedOffNotice };
        await _conversations.StoreAsync(subjectKey, handedOff);
        await SaveAsync(handoff);
        span?.SetTag(AgentTelemetry.Tags.HandoffId, handoff.Id);
        _audit.RecordHandoff($"raised:{trigger}", handoff.Id, handoff.Persona);

        if (await DeliverAsync(handoff, handedOff, cancellationToken)) return handedOff;
        return await FallBackAsync(handoff) ?? handedOff;
    }

    /// <summary>
    /// Records a person's or system's acknowledgement. The caller must hold the handoff's receiving role and must not
    /// be the person the handoff is for.
    /// </summary>
    /// <param name="id">Handoff id.</param>
    /// <param name="staff">Who acknowledged (a staff persona, checked by the caller).</param>
    /// <returns>What became of the action.</returns>
    public async Task<HandoffActionOutcome> AcknowledgeAsync(string id, AgentCaller staff)
    {
        if (await GetAsync(id) is not { State: HandoffState.Open or HandoffState.FellBack } handoff) return HandoffActionOutcome.Unknown;
        if (Refusal(handoff, staff, "acknowledge") is { } refused) return refused;
        await SaveAsync(handoff with { State = HandoffState.Acknowledged, ActedBy = staff.SubjectKey });
        await _blobs.Blobs.RemoveFromIndexAsync(OpenIndex, Key(id));
        _audit.RecordHandoff("acknowledged", id, handoff.Persona, staff.SubjectKey);
        return HandoffActionOutcome.Done;
    }

    /// <summary>
    /// Returns the task to the agent: only on this explicit action by a person holding the handoff's receiving role,
    /// never the person the handoff is for, recorded with their identity, on the handoff's trace (AR-F15).
    /// </summary>
    /// <param name="id">Handoff id.</param>
    /// <param name="staff">Who returned it (a staff persona, checked by the caller).</param>
    /// <returns>What became of the action.</returns>
    public async Task<HandoffActionOutcome> ResumeAsync(string id, AgentCaller staff)
    {
        if (await GetAsync(id) is not { State: not (HandoffState.Resumed or HandoffState.Closed) } handoff) return HandoffActionOutcome.Unknown;
        if (Refusal(handoff, staff, "resume") is { } refused) return refused;
        using var activity = handoff.TraceParent is { } parent && ActivityContext.TryParse(parent, null, out var context)
            ? AgentTelemetry.Source.StartActivity("resume_agent", ActivityKind.Internal, context)
            : AgentTelemetry.Source.StartActivity("resume_agent");
        activity?.SetTag(AgentTelemetry.Tags.HandoffId, id);
        activity?.SetTag(AgentTelemetry.Tags.HandoffActor, staff.SubjectKey);

        if (await _conversations.LoadAsync(handoff.SubjectKey, handoff.ConversationId) is { } conversation)
        {
            await _conversations.StoreAsync(handoff.SubjectKey, conversation with { State = ConversationState.Active, HandoffId = null, Notice = null });
        }

        await SaveAsync(handoff with { State = HandoffState.Resumed, ActedBy = staff.SubjectKey });
        await _blobs.Blobs.RemoveFromIndexAsync(OpenIndex, Key(id));
        _audit.RecordHandoff("resumed", id, handoff.Persona, staff.SubjectKey);
        return HandoffActionOutcome.Done;
    }

    /// <summary>
    /// Refuses, and audits, a staff action by the handoff's own subject or by a caller without its receiving role (a
    /// value of a scope or role claim of their token).
    /// </summary>
    private HandoffActionOutcome? Refusal(HandoffRecord handoff, AgentCaller staff, string action)
    {
        HandoffActionOutcome? outcome = string.Equals(handoff.SubjectKey, staff.SubjectKey, StringComparison.Ordinal) ? HandoffActionOutcome.OwnHandoff
            : staff.Subject.Scopes?.Contains(handoff.Role) != true ? HandoffActionOutcome.RoleMissing
            : null;
        if (outcome is { } refused) _audit.RecordHandoff($"refused:{action}:{refused.ToString().ToLowerInvariant()}", handoff.Id, handoff.Persona, staff.SubjectKey);
        return outcome;
    }

    /// <summary>
    /// Runs the fallback of every open handoff past its SLA (AR-F14).
    /// </summary>
    /// <returns>How many fell back.</returns>
    public async Task<int> SweepAsync()
    {
        var count = 0;
        foreach (var key in await _blobs.Blobs.MembersAsync(OpenIndex))
        {
            if (await _blobs.GetAsync<HandoffRecord>(key) is not { State: HandoffState.Open } handoff || handoff.AckDeadline > _clock.GetUtcNow()) continue;
            if (await FallBackAsync(handoff) is not null) count++;
        }

        return count;
    }

    /// <summary>
    /// Anonymizes every handoff record of a person, on their deletion request (AR-05). The record keeps what audit
    /// needs (id, persona, trigger, role, times, the staff member who acted) but no longer names the person or the
    /// conversation; one still waiting is closed, since the conversation it would return to is gone.
    /// </summary>
    /// <param name="subjectKey">The person's key.</param>
    /// <returns>How many handoff records were anonymized.</returns>
    public async Task<int> ForgetAsync(string subjectKey)
    {
        var count = 0;
        foreach (var key in (await _blobs.Blobs.MembersAsync(OpenIndex)).Concat(await _blobs.Blobs.MembersAsync(ClosedIndex)).Distinct(StringComparer.Ordinal))
        {
            if (await _blobs.GetAsync<HandoffRecord>(key) is not { } handoff || !string.Equals(handoff.SubjectKey, subjectKey, StringComparison.Ordinal)) continue;
            var terminal = handoff.State is HandoffState.Closed or HandoffState.Resumed;
            await SaveAsync(handoff with { SubjectKey = string.Empty, ConversationId = string.Empty, State = terminal ? handoff.State : HandoffState.Closed });
            await _blobs.Blobs.RemoveFromIndexAsync(OpenIndex, key);
            _audit.RecordHandoff("forgotten", handoff.Id, handoff.Persona);
            count++;
        }

        return count;
    }

    /// <summary>
    /// Reads a handoff.
    /// </summary>
    /// <param name="id">Handoff id.</param>
    /// <returns>The handoff, or <c>null</c>.</returns>
    public Task<HandoffRecord?> GetAsync(string id) => _blobs.GetAsync<HandoffRecord>(Key(id));

    /// <summary>
    /// Runs a handoff's fallback: the conversation is held with a notice, or closed with next steps.
    /// </summary>
    private async Task<Conversation?> FallBackAsync(HandoffRecord handoff)
    {
        var close = handoff.Fallback == HandoffFallback.Close;
        await SaveAsync(handoff with { State = close ? HandoffState.Closed : HandoffState.FellBack });
        await _blobs.Blobs.RemoveFromIndexAsync(OpenIndex, Key(handoff.Id));
        _audit.RecordHandoff(close ? "fallback:close" : "fallback:hold", handoff.Id, handoff.Persona);
        if (await _conversations.LoadAsync(handoff.SubjectKey, handoff.ConversationId) is not { } conversation) return null;

        var updated = conversation with
        {
            State = close ? ConversationState.Closed : ConversationState.Held,
            Notice = close ? string.Format(System.Globalization.CultureInfo.InvariantCulture, _options.ClosureNotice, handoff.Id) : _options.HoldNotice,
        };
        await _conversations.StoreAsync(handoff.SubjectKey, updated);
        return updated;
    }

    /// <summary>
    /// Delivers the payload to the route's channel with the agent's token.
    /// </summary>
    private async Task<bool> DeliverAsync(HandoffRecord handoff, Conversation conversation, CancellationToken cancellationToken)
    {
        if (!_options.Channels.TryGetValue(handoff.Channel, out var channel))
        {
            _logger.LogError("Handoff {HandoffId} names channel {Channel}, which this deployment does not define; the fallback runs.", handoff.Id, handoff.Channel);
            return false;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, channel.Endpoint) { Content = JsonContent.Create(Payload(handoff, conversation)) };
            request.Headers.Authorization = new("Bearer", await _credential.GetTokenAsync(channel.Scope, cancellationToken));
            using var response = await _httpClients.CreateClient(ClientName).SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode) return true;
            _logger.LogWarning("Handoff {HandoffId} was refused by channel {Channel} ({Status}).", handoff.Id, handoff.Channel, (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or AgentIdentityUnavailableException)
        {
            _logger.LogWarning("Handoff {HandoffId} could not be delivered to channel {Channel}: {Error}.", handoff.Id, handoff.Channel, ex.GetType().Name);
        }

        return false;
    }

    /// <summary>
    /// Builds the payload (AR-F13): enough for a person to continue without re-asking.
    /// </summary>
    private HandoffPayload Payload(HandoffRecord handoff, Conversation conversation)
    {
        var turns = conversation.Messages.Where(m => m.Role is "user" or "assistant" && !string.IsNullOrWhiteSpace(m.Content)).ToList();
        string Text(string text) => handoff.TranscriptAllowed ? text : _redactor.Redact(text)!;
        var summary = string.Join("\n", turns.TakeLast(4).Select(m => $"{m.Role}: {Text(m.Content!)}"));
        return new HandoffPayload(
            handoff.Id, _agent.Key, handoff.Role, handoff.Persona, handoff.SubjectKey, handoff.Trigger, Activity.Current?.TraceId.ToString(),
            summary, handoff.TranscriptAllowed ? [.. turns.Select(m => new HandoffTurn(m.Role, m.Content!))] : null,
            conversation.Messages.LastOrDefault(m => m.Role == "user")?.Content is { } open ? Text(open) : null, handoff.AckDeadline);
    }

    /// <summary>
    /// Saves a handoff and keeps it in the open index while it waits.
    /// </summary>
    private Task SaveAsync(HandoffRecord handoff) =>
        _blobs.SetAsync(Key(handoff.Id), handoff, handoff.State == HandoffState.Open ? OpenIndex : ClosedIndex, _agent.Conversation.Ttl);

    /// <summary>The storage key of a handoff.</summary>
    private string Key(string id) => $"agent:{_agent.Key}:handoff:{_blobs.Pseudonym(id)}";

    /// <summary>The index of waiting handoffs.</summary>
    private string OpenIndex => $"agent:{_agent.Key}:{OpenIndexSuffix}";

    /// <summary>The index of finished handoffs (so they expire with the rest).</summary>
    private string ClosedIndex => $"agent:{_agent.Key}:handoffs:done";
}

/// <summary>
/// What a channel receives (AR-F13).
/// </summary>
/// <param name="Id">Handoff id (the user's reference).</param>
/// <param name="Agent">Agent key.</param>
/// <param name="Role">Receiving role.</param>
/// <param name="Persona">The person's persona.</param>
/// <param name="Subject">The person's reference (identity provider and principal).</param>
/// <param name="Trigger">Trigger reason code.</param>
/// <param name="TraceId">Trace id of the turn, resolving to its spans.</param>
/// <param name="Summary">The latest exchanges, redacted unless the route allows the transcript.</param>
/// <param name="Transcript">The full transcript, only where the route allows it.</param>
/// <param name="OpenTask">The user's open request.</param>
/// <param name="AcknowledgeBy">When the fallback runs if no one acknowledges.</param>
public sealed record HandoffPayload(
    string Id, string Agent, string Role, string Persona, string Subject, string Trigger, string? TraceId,
    string Summary, IReadOnlyList<HandoffTurn>? Transcript, string? OpenTask, DateTimeOffset AcknowledgeBy);

/// <summary>
/// One transcript entry.
/// </summary>
/// <param name="Role">Who spoke.</param>
/// <param name="Text">What was said.</param>
public sealed record HandoffTurn(string Role, string Text);
