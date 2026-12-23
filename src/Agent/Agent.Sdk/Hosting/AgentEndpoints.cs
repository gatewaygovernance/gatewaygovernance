using System.Text.Json;
using System.Text.RegularExpressions;
using Agent.Sdk.Handoff;
using Agent.Sdk.Identity;
using Agent.Sdk.Loop;
using Agent.Sdk.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Agent.Sdk.Hosting;

/// <summary>
/// The agent's API. Every call carries the person's token; staff calls need a staff persona and the handoff's
/// receiving role, and never come from the person the handoff is for.
/// <list type="table">
/// <item><term><c>POST /v1/conversations/{id}/turns</c></term><description>One turn; <c>Accept: text/event-stream</c> streams the answer (AR-N03).</description></item>
/// <item><term><c>GET /v1/conversations/{id}</c></term><description>Where the conversation stands, and any notice.</description></item>
/// <item><term><c>POST /v1/conversations/{id}/handoff</c></term><description>The user asks for a person.</description></item>
/// <item><term><c>DELETE /v1/me/context</c></term><description>Deletes everything held for the caller (AR-05).</description></item>
/// <item><term><c>POST /v1/handoffs/{id}/acknowledgement</c></term><description>Staff acknowledge a handoff (AR-F14).</description></item>
/// <item><term><c>POST /v1/handoffs/{id}/resumption</c></term><description>Staff return the task to the agent (AR-F15).</description></item>
/// </list>
/// The evaluation harness drives the same turn endpoint under its own identity, so it exercises the production path
/// (AR-I03).
/// </summary>
public static partial class AgentEndpoints
{
    /// <summary>Longest accepted user message, in characters.</summary>
    public const int MaxMessageLength = 16_000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Maps the endpoints.
    /// </summary>
    /// <param name="endpoints">Endpoint builder.</param>
    /// <returns>The builder for chaining.</returns>
    public static IEndpointRouteBuilder MapAgentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/v1");
        api.MapPost("/conversations/{id}/turns", TurnAsync);
        api.MapGet("/conversations/{id}", ConversationAsync);
        api.MapPost("/conversations/{id}/handoff", RequestHandoffAsync);
        api.MapDelete("/me/context", DeleteContextAsync);
        api.MapPost("/handoffs/{id}/acknowledgement", (HttpContext http, string id) => StaffAsync(http, (handoffs, staff) => handoffs.AcknowledgeAsync(id, staff)));
        api.MapPost("/handoffs/{id}/resumption", (HttpContext http, string id) => StaffAsync(http, (handoffs, staff) => handoffs.ResumeAsync(id, staff)));
        return endpoints;
    }

    /// <summary>
    /// Runs a turn, whole or streamed.
    /// </summary>
    private static async Task TurnAsync(HttpContext http, string id)
    {
        if (await CallerAsync(http) is not { } caller) return;
        if (!ValidId(id)) { await RejectAsync(http, 400, "conversation_id_invalid", "The conversation id is not valid."); return; }

        TurnRequest? request;
        try
        {
            request = await http.Request.ReadFromJsonAsync<TurnRequest>(Json, http.RequestAborted);
        }
        catch (JsonException)
        {
            request = null;
        }

        if (request?.Message is not { Length: > 0 and <= MaxMessageLength } message) { await RejectAsync(http, 400, "message_invalid", $"message must be 1 to {MaxMessageLength} characters."); return; }

        var runner = http.RequestServices.GetRequiredService<AgentTurnRunner>();
        if (!http.Request.Headers.Accept.ToString().Contains("text/event-stream", StringComparison.Ordinal))
        {
            await http.Response.WriteAsJsonAsync(await runner.RunAsync(caller, id, message, null, http.RequestAborted), Json, http.RequestAborted);
            return;
        }

        http.Response.ContentType = "text/event-stream";
        async Task Send(string type, object payload)
        {
            await http.Response.WriteAsync($"event: {type}\ndata: {JsonSerializer.Serialize(payload, Json)}\n\n", http.RequestAborted);
            await http.Response.Body.FlushAsync(http.RequestAborted);
        }

        var result = await runner.RunAsync(caller, id, message, text => Send("text", new { text }), http.RequestAborted);
        await Send("result", result);
    }

    /// <summary>
    /// Returns where a conversation stands (never its messages).
    /// </summary>
    private static async Task ConversationAsync(HttpContext http, string id)
    {
        if (await CallerAsync(http) is not { } caller) return;
        if (!ValidId(id)) { await RejectAsync(http, 400, "conversation_id_invalid", "The conversation id is not valid."); return; }

        var conversation = await http.RequestServices.GetRequiredService<ConversationStore>().GetAsync(caller, id);
        await http.Response.WriteAsJsonAsync(new { conversation.Id, State = conversation.State.ToString().ToLowerInvariant(), conversation.Notice, conversation.HandoffId }, Json, http.RequestAborted);
    }

    /// <summary>
    /// Hands the conversation to a person at the user's request.
    /// </summary>
    private static async Task RequestHandoffAsync(HttpContext http, string id)
    {
        if (await CallerAsync(http) is not { } caller) return;
        if (!ValidId(id)) { await RejectAsync(http, 400, "conversation_id_invalid", "The conversation id is not valid."); return; }

        await http.Response.WriteAsJsonAsync(await http.RequestServices.GetRequiredService<AgentTurnRunner>().RequestHandoffAsync(caller, id), Json, http.RequestAborted);
    }

    /// <summary>
    /// Deletes everything held for the caller: their conversations, and their name on any handoff record.
    /// </summary>
    private static async Task DeleteContextAsync(HttpContext http)
    {
        if (await CallerAsync(http) is not { } caller) return;
        var deleted = await http.RequestServices.GetRequiredService<ConversationStore>().DeleteAsync(caller);
        var handoffs = await http.RequestServices.GetRequiredService<HandoffService>().ForgetAsync(caller.SubjectKey);
        await http.Response.WriteAsJsonAsync(new { deleted, handoffs }, Json, http.RequestAborted);
    }

    /// <summary>
    /// Runs a staff action on a handoff, recorded with the staff member's identity. The caller needs a staff persona and
    /// the handoff's receiving role, and must not be the person the handoff is for.
    /// </summary>
    private static async Task StaffAsync(HttpContext http, Func<HandoffService, AgentCaller, Task<HandoffActionOutcome>> action)
    {
        if (await CallerAsync(http) is not { } caller) return;
        if (!http.RequestServices.GetRequiredService<IOptions<HandoffOptions>>().Value.IsStaff(caller.Persona))
        {
            await RejectAsync(http, 403, "staff_required", "Only staff may act on a handoff.");
            return;
        }

        switch (await action(http.RequestServices.GetRequiredService<HandoffService>(), caller))
        {
            case HandoffActionOutcome.Done:
                http.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            case HandoffActionOutcome.OwnHandoff:
                await RejectAsync(http, 403, "handoff_own", "No one may act on a handoff raised for themselves.");
                return;
            case HandoffActionOutcome.RoleMissing:
                await RejectAsync(http, 403, "handoff_role_required", "Only the handoff's receiving role may act on it.");
                return;
            default:
                await RejectAsync(http, 404, "handoff_unknown", "No waiting handoff has this id.");
                return;
        }
    }

    /// <summary>
    /// Authenticates the caller, or writes the refusal and returns <c>null</c>.
    /// </summary>
    private static async Task<AgentCaller?> CallerAsync(HttpContext http)
    {
        try
        {
            return await http.RequestServices.GetRequiredService<CallerAuthenticator>().AuthenticateAsync(http);
        }
        catch (CallerRejectedException rejection)
        {
            if (rejection.Status == 401) http.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
            await RejectAsync(http, rejection.Status, rejection.Reason, rejection.Message);
            return null;
        }
    }

    /// <summary>
    /// Writes a structured refusal.
    /// </summary>
    private static Task RejectAsync(HttpContext http, int status, string reason, string message)
    {
        http.Response.StatusCode = status;
        return http.Response.WriteAsJsonAsync(new { error = new { code = reason, message } }, Json, http.RequestAborted);
    }

    /// <summary>
    /// Returns whether a conversation id is well formed.
    /// </summary>
    private static bool ValidId(string id) => ConversationId().IsMatch(id);

    /// <summary>The conversation id format.</summary>
    [GeneratedRegex("^[A-Za-z0-9-]{1,64}$")]
    private static partial Regex ConversationId();

    /// <summary>
    /// A turn request.
    /// </summary>
    /// <param name="Message">The person's message.</param>
    private sealed record TurnRequest(string? Message);
}
