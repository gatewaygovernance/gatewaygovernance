using System.Collections.Concurrent;
using Gateway.Core;
using Gateway.Core.Errors;
using Microsoft.Extensions.Options;

namespace Gateway.Routing.Backend;

/// <summary>
/// Per-server circuit breaker (plan items 5.3 and 5.8): after repeated transport failures a server's circuit opens, and
/// its tools fail fast with <c>backend_unavailable</c> instead of tying up requests until timeout, while every other
/// server keeps working. After the open period, calls are let through again; the first success closes the circuit and a
/// failure re-opens it. State is per replica.
/// </summary>
/// <param name="options">Backend options.</param>
/// <param name="clock">Time source.</param>
public sealed class BackendCircuitBreaker(IOptions<BackendOptions> options, TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, Circuit> _circuits = new(StringComparer.Ordinal);

    /// <summary>
    /// Refuses the call when the server's circuit is open.
    /// </summary>
    /// <param name="serverKey">Server key.</param>
    /// <exception cref="GatewayRejection">502 <c>backend_unavailable</c> while open.</exception>
    public void EnsureClosed(string serverKey)
    {
        if (_circuits.TryGetValue(serverKey, out var circuit) && circuit.OpenUntil is { } until && clock.GetUtcNow() < until)
        {
            throw new GatewayRejection(502, GatewayErrorCodes.BackendError, GatewayReasons.BackendUnavailable, $"Server '{serverKey}' is unavailable.");
        }
    }

    /// <summary>
    /// Returns whether a server's circuit is currently open.
    /// </summary>
    /// <param name="serverKey">Server key.</param>
    /// <returns><c>true</c> while open.</returns>
    public bool IsOpen(string serverKey) =>
        _circuits.TryGetValue(serverKey, out var circuit) && circuit.OpenUntil is { } until && clock.GetUtcNow() < until;

    /// <summary>
    /// Records a successful exchange (closes the circuit).
    /// </summary>
    /// <param name="serverKey">Server key.</param>
    public void RecordSuccess(string serverKey) => _circuits.TryRemove(serverKey, out _);

    /// <summary>
    /// Records a transport failure, opening the circuit at the threshold.
    /// </summary>
    /// <param name="serverKey">Server key.</param>
    public void RecordFailure(string serverKey)
    {
        var settings = options.Value;
        _circuits.AddOrUpdate(
            serverKey,
            _ => Next(new Circuit(0, null), settings),
            (_, current) => Next(current, settings));
    }

    /// <summary>
    /// Counts a failure and opens the circuit when the threshold is reached.
    /// </summary>
    private Circuit Next(Circuit current, BackendOptions settings)
    {
        var failures = current.Failures + 1;
        if (failures < settings.CircuitFailureThreshold) return new Circuit(failures, current.OpenUntil);

        if (failures == settings.CircuitFailureThreshold) GatewayTelemetry.CircuitsOpened.Add(1);
        return new Circuit(failures, clock.GetUtcNow() + settings.CircuitOpenDuration);
    }

    /// <summary>
    /// A server's failure count and open deadline.
    /// </summary>
    /// <param name="Failures">Consecutive failures.</param>
    /// <param name="OpenUntil">Open until, or <c>null</c> when closed.</param>
    private sealed record Circuit(int Failures, DateTimeOffset? OpenUntil);
}
