using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Gateway.Core;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Gateway.Core.Policy;
using Gateway.Core.Protocol;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Gateway.Transport.Handlers;

/// <summary>
/// <c>subscriptions/listen</c> (MCP 2026-07-28): a long-lived SSE response carrying the change notifications the agent
/// opted into. The gateway honors <c>toolsListChanged</c>, <c>promptsListChanged</c> and <c>resourcesListChanged</c>:
/// when the agent's contract, lifecycle or the catalog changes, the agent is told to re-list (and is then served the
/// new, possibly empty, view). Per-resource update subscriptions (<c>resourceSubscriptions</c>) are not acknowledged:
/// the gateway serves resource lists from the pinned catalog and does not relay backends' change streams.
/// <para>
/// A stream never outlives the credentials that opened it: it ends at the earlier expiry of the agent and subject
/// tokens, after <see cref="GatewayOptions.MaxSubscriptionDuration"/>, or at shutdown, each with the graceful completion
/// result. Streams are capped per agent and replica, and keep-alive comments hold idle connections open.
/// </para>
/// </summary>
/// <param name="signal">Tool-list change signal.</param>
/// <param name="lifetime">Host lifetime (graceful end at shutdown).</param>
/// <param name="options">Gateway options.</param>
/// <param name="clock">Time source.</param>
public sealed class SubscriptionsListenHandler(IToolListChangeSignal signal, IHostApplicationLifetime lifetime, IOptions<GatewayOptions> options, TimeProvider clock) : IMcpMethodHandler
{
    /// <summary>Method name.</summary>
    public const string MethodName = "subscriptions/listen";

    /// <summary>Notification filters the gateway honors, with the notification each one delivers.</summary>
    private static readonly (string Filter, string Notification)[] ListChanges =
    [
        ("toolsListChanged", "notifications/tools/list_changed"),
        ("promptsListChanged", "notifications/prompts/list_changed"),
        ("resourcesListChanged", "notifications/resources/list_changed"),
    ];

    private readonly ConcurrentDictionary<Guid, int> _open = new();

    /// <inheritdoc />
    public string Method => MethodName;

    /// <inheritdoc />
    public ProtocolEras Eras => ProtocolEras.Modern;

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> HandleAsync(GatewayContext context)
    {
        if (context.Request.IsNotification) return null;

        var agentId = context.RequiredPolicy.AgentId;
        if (!TryOpen(agentId))
        {
            throw new GatewayRejection(429, GatewayErrorCodes.RateLimited, GatewayReasons.SubscriptionLimit, "Too many open subscription streams for this agent.");
        }

        try
        {
            return await StreamAsync(context, agentId);
        }
        finally
        {
            _open.AddOrUpdate(agentId, 0, (_, count) => count - 1);
        }
    }

    /// <summary>
    /// Writes the acknowledgment, notifications and keep-alives until the stream must end.
    /// </summary>
    private async Task<JsonRpcResponse?> StreamAsync(GatewayContext context, Guid agentId)
    {
        var settings = options.Value;
        var http = context.Http;
        var id = context.Request.Id!;
        var requested = context.Request.Params?["notifications"] as JsonObject;
        var notifications = ListChanges
            .Where(c => requested?[c.Filter] is JsonValue flag && flag.TryGetValue<bool>(out var wanted) && wanted)
            .ToList();
        var honored = new JsonObject();
        foreach (var (filter, _) in notifications) honored[filter] = true;

        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        await WriteMessageAsync(http, Notification("notifications/subscriptions/acknowledged", id, new JsonObject { ["notifications"] = honored }));

        var now = clock.GetUtcNow();
        var deadline = Min(now + settings.MaxSubscriptionDuration, context.RequiredActor.Expiry, context.Subject?.Expiry ?? DateTimeOffset.MaxValue);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
        var seen = signal.Version(agentId);
        try
        {
            while (clock.GetUtcNow() < deadline && !stop.IsCancellationRequested)
            {
                seen = await NextAsync(http, id, agentId, seen, notifications.Select(n => n.Notification).ToList(), TimeSpanMin(settings.SubscriptionKeepAlive, deadline - clock.GetUtcNow()), stop.Token);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException && http.RequestAborted.IsCancellationRequested)
        {
            // The agent closed the stream, which is how subscriptions normally end.
        }

        if (http.RequestAborted.IsCancellationRequested) return null;

        var completion = JsonRpcResponse.Success(id, new JsonObject
        {
            ["resultType"] = "complete",
            [MetaKeys.Meta] = new JsonObject { [MetaKeys.SubscriptionId] = id.DeepClone() },
        });
        await WriteMessageAsync(http, completion.ToJson());
        return completion;
    }

    /// <summary>
    /// Waits up to one keep-alive interval: writes the honored list-changed notifications when the agent's view changed,
    /// otherwise a keep-alive comment. Returns without writing when the stream is stopping.
    /// </summary>
    /// <returns>The last change version written.</returns>
    private async Task<long> NextAsync(HttpContext http, JsonNode id, Guid agentId, long seen, IReadOnlyList<string> notifications, TimeSpan wait, CancellationToken stop)
    {
        using var timer = new CancellationTokenSource(wait, clock);
        using var tick = CancellationTokenSource.CreateLinkedTokenSource(stop, timer.Token);
        try
        {
            if (notifications.Count == 0)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, clock, tick.Token);
                return seen;
            }

            var version = await signal.WaitForChangeAsync(agentId, seen, tick.Token);
            foreach (var notification in notifications) await WriteMessageAsync(http, Notification(notification, id, new JsonObject()));
            return version;
        }
        catch (OperationCanceledException) when (timer.IsCancellationRequested && !stop.IsCancellationRequested)
        {
            await http.Response.WriteAsync(":\n\n", http.RequestAborted);
            await http.Response.Body.FlushAsync(http.RequestAborted);
            return seen;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && !http.RequestAborted.IsCancellationRequested)
        {
            return seen;
        }
    }

    /// <summary>
    /// Reserves a stream slot for the agent.
    /// </summary>
    private bool TryOpen(Guid agentId)
    {
        var count = _open.AddOrUpdate(agentId, 1, (_, current) => current + 1);
        if (count <= options.Value.MaxSubscriptionsPerAgent) return true;
        _open.AddOrUpdate(agentId, 0, (_, current) => current - 1);
        return false;
    }

    /// <summary>
    /// Builds a notification tagged with the subscription id.
    /// </summary>
    private static JsonObject Notification(string method, JsonNode subscriptionId, JsonObject parameters)
    {
        parameters[MetaKeys.Meta] = new JsonObject { [MetaKeys.SubscriptionId] = subscriptionId.DeepClone() };
        return new JsonRpcRequest(null, method, parameters).ToJson();
    }

    /// <summary>
    /// Writes one SSE message event and flushes it.
    /// </summary>
    private static async Task WriteMessageAsync(HttpContext http, JsonObject message)
    {
        await http.Response.WriteAsync($"event: message\ndata: {message.ToJsonString()}\n\n", http.RequestAborted);
        await http.Response.Body.FlushAsync(http.RequestAborted);
    }

    /// <summary>
    /// The earliest of several instants.
    /// </summary>
    private static DateTimeOffset Min(params DateTimeOffset[] values) => values.Min();

    /// <summary>
    /// The shorter of two durations, never negative.
    /// </summary>
    private static TimeSpan TimeSpanMin(TimeSpan a, TimeSpan b) => TimeSpan.FromTicks(Math.Max(0, Math.Min(a.Ticks, b.Ticks)));
}
