using System.Diagnostics;
using McpServer.Sdk.Audit;
using McpServer.Sdk.Errors;
using McpServer.Sdk.Governance;
using McpServer.Sdk.Projection;
using McpServer.Sdk.Telemetry;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Platform.Audit;
using Platform.Observability;

namespace McpServer.Sdk.Pipeline;

/// <summary>
/// What a finished call delivered.
/// </summary>
/// <param name="Removed">Properties removed by projection and de-identification.</param>
/// <param name="Delivered">Data classes that left the connector.</param>
public sealed record Delivery(ProjectionCounts Removed, IReadOnlyList<string> Delivered);

/// <summary>
/// Runs one authorized tool call, prompt or resource read the same way: only when the guard authorized exactly this
/// request, inside its span, with the golden-signal metrics, and audited once with what it delivered (MS-07, MS-O03,
/// MS-I05).
/// </summary>
public static class GovernedExecution
{
    /// <summary>
    /// Returns the call the guard authorized for this request, when it is for the capability the handler serves.
    /// </summary>
    /// <param name="services">Request services.</param>
    /// <param name="serves">Whether the authorized capability is the one requested.</param>
    /// <returns>The call.</returns>
    /// <exception cref="McpProtocolException">When the guard authorized nothing, or something else.</exception>
    public static McpCall Authorized(IServiceProvider services, Func<IGovernedCapability, bool> serves)
    {
        var call = McpCall.Of(services.GetRequiredService<IHttpContextAccessor>().HttpContext);
        return call is not null && serves(call.Capability) ? call : throw new McpProtocolException("The call was not authorized.", McpErrorCode.InvalidRequest);
    }

    /// <summary>
    /// Runs an authorized call.
    /// </summary>
    /// <typeparam name="TResult">Result type.</typeparam>
    /// <param name="services">Request services.</param>
    /// <param name="call">The authorized call.</param>
    /// <param name="run">The capability's handler.</param>
    /// <param name="finish">Applies projection and returns what was delivered, or <c>null</c> when the result is an error.</param>
    /// <returns>The result.</returns>
    public static async Task<TResult> RunAsync<TResult>(IServiceProvider services, McpCall call, Func<Task<TResult>> run, Func<TResult, Delivery?> finish)
    {
        var audit = services.GetRequiredService<InvocationAudit>();
        var server = services.GetRequiredService<IOptions<ConnectorOptions>>().Value;
        var capability = call.Capability;
        using var activity = McpServerTelemetry.Source.StartActivity(capability.Kind == Platform.Policy.CapabilityKinds.Tool ? $"execute_tool {capability.Name}" : $"{capability.Method} {capability.Name}");
        Tag(activity, call, server, services.GetRequiredService<SubjectPseudonymizer>());
        McpServerTelemetry.Active.Add(1);
        var started = Stopwatch.GetTimestamp();
        var decision = AuditDecisions.Error;
        string? reason = null;
        Delivery? delivery = null;
        try
        {
            var result = await run();
            delivery = finish(result);
            if (delivery is not null) decision = AuditDecisions.Allow;
            return result;
        }
        finally
        {
            var elapsed = Stopwatch.GetElapsedTime(started);
            if (decision != AuditDecisions.Allow) reason = call.UpstreamFailed ? McpServerReasons.UpstreamUnavailable : McpServerReasons.ToolFailed;
            var removed = delivery?.Removed ?? default;
            McpServerTelemetry.Active.Add(-1);
            Finish(activity, decision, reason, call, removed);
            var name = new KeyValuePair<string, object?>(McpServerTelemetry.Tags.Tool, capability.Name);
            McpServerTelemetry.Duration.Record(elapsed.TotalMilliseconds, name);
            McpServerTelemetry.UpstreamDuration.Record(call.Upstream.TotalMilliseconds, name);
            McpServerTelemetry.Calls.Add(
                1,
                name,
                new(McpServerTelemetry.Tags.Method, capability.Method),
                new(McpServerTelemetry.Tags.Decision, decision),
                new(McpServerTelemetry.Tags.OutcomeClass, reason is null ? McpServerReasonClasses.Ok : McpServerReasonClasses.ClassOf(reason)));
            audit.Record(call, decision, reason, elapsed, removed, delivery?.Delivered ?? []);
        }
    }

    /// <summary>
    /// Sets the control-plane attributes known before the capability runs.
    /// </summary>
    private static void Tag(Activity? activity, McpCall call, ConnectorOptions server, SubjectPseudonymizer pseudonyms)
    {
        if (activity is null) return;
        var capability = call.Capability;
        activity.SetTag(McpServerTelemetry.Tags.Method, capability.Method);
        switch (capability)
        {
            case ToolDescriptor:
                activity.SetTag(McpServerTelemetry.Tags.Operation, "execute_tool");
                activity.SetTag(McpServerTelemetry.Tags.Tool, capability.Name);
                break;
            case PromptDescriptor:
                activity.SetTag(McpServerTelemetry.Tags.Prompt, capability.Name);
                break;
            default:
                activity.SetTag(McpServerTelemetry.Tags.Resource, capability.Name);
                break;
        }

        activity.SetTag(McpServerTelemetry.Tags.ServerKey, server.Key);
        activity.SetTag(McpServerTelemetry.Tags.ServerVersion, server.Version);
        activity.SetTag(McpServerTelemetry.Tags.AgentId, call.Policy.AgentId.ToString());
        activity.SetTag(McpServerTelemetry.Tags.Persona, call.Caller.Persona);
        activity.SetTag(McpServerTelemetry.Tags.SubjectPseudonym, pseudonyms.Pseudonym(call.Caller.Subject.ProviderId, call.Caller.Subject.Subject));
        activity.SetTag(McpServerTelemetry.Tags.DataClasses, string.Join(',', capability.DataClasses));
        activity.SetTag(McpServerTelemetry.Tags.Sensitive, call.Catalog.SensitiveCategories.Count > 0);
        activity.SetTag(McpServerTelemetry.Tags.Reidentified, call.Reidentify);
    }

    /// <summary>
    /// Sets the outcome attributes.
    /// </summary>
    private static void Finish(Activity? activity, string decision, string? reason, McpCall call, ProjectionCounts removed)
    {
        if (activity is null) return;
        activity.SetTag(McpServerTelemetry.Tags.Decision, decision);
        activity.SetTag(McpServerTelemetry.Tags.Reason, reason);
        activity.SetTag(McpServerTelemetry.Tags.OutcomeClass, reason is null ? McpServerReasonClasses.Ok : McpServerReasonClasses.ClassOf(reason));
        activity.SetTag(McpServerTelemetry.Tags.UpstreamMs, call.Upstream.TotalMilliseconds);
        activity.SetTag(McpServerTelemetry.Tags.ProjectedFields, removed.Projected);
        activity.SetTag(McpServerTelemetry.Tags.DeidentifiedFields, removed.Deidentified);
        if (reason is not null) activity.SetStatus(ActivityStatusCode.Error, reason);
    }
}
