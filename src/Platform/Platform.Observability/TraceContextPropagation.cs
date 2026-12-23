using System.Diagnostics;
using System.Net.Http.Headers;

namespace Platform.Observability;

/// <summary>
/// Continues the current W3C trace context on an outbound request (EP-I01), whatever HTTP handler sends it, so one
/// trace id spans the agent, the gateways and the systems behind them.
/// </summary>
public static class TraceContextPropagation
{
    /// <summary>
    /// Adds <c>traceparent</c> (and <c>tracestate</c>) for <see cref="Activity.Current"/>, unless already present.
    /// </summary>
    /// <param name="request">Outbound request.</param>
    public static void Inject(HttpRequestMessage request)
    {
        if (Activity.Current is not { } activity) return;
        DistributedContextPropagator.Current.Inject(activity, request.Headers, static (carrier, name, value) =>
        {
            if (carrier is HttpRequestHeaders headers && !headers.Contains(name)) headers.TryAddWithoutValidation(name, value);
        });
    }
}
