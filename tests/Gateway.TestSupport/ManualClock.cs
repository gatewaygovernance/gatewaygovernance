namespace Gateway.TestSupport;

/// <summary>
/// A controllable clock for time-dependent behavior (metadata age, cache TTLs). Starts at the real current time.
/// </summary>
public sealed class ManualClock : TimeProvider
{
    private long _offsetTicks;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => base.GetUtcNow().AddTicks(Interlocked.Read(ref _offsetTicks));

    /// <summary>
    /// Moves the clock forward.
    /// </summary>
    /// <param name="by">Amount.</param>
    public void Advance(TimeSpan by) => Interlocked.Add(ref _offsetTicks, by.Ticks);
}
