using System.Diagnostics;

namespace LlmGateway.Host;

/// <summary>
/// Inbound W3C <c>baggage</c> is free-form data from the caller. The gateway uses none of it and must not pass it on to a
/// provider or a dependency, so it is dropped as each call arrives; the trace itself continues.
/// </summary>
public static class InboundBaggage
{
    /// <summary>
    /// Removes the baggage the host extracted for the current request, from the activity and from OpenTelemetry's context.
    /// </summary>
    public static void Drop()
    {
        if (Activity.Current is { } activity)
        {
            foreach (var (key, _) in activity.Baggage.ToList()) activity.SetBaggage(key, null);
        }

        OpenTelemetry.Baggage.Current = default;
    }
}
