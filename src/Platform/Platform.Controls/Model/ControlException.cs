namespace Platform.Controls.Model;

/// <summary>
/// An approved deviation that allows a mode below the control's default (ADR-0011 decision 6).
/// </summary>
/// <param name="Id">Exception record id (e.g. <c>EXC-2026-014</c>).</param>
/// <param name="Expires">Last day (UTC) the exception applies.</param>
public sealed record ControlException(string Id, DateOnly Expires)
{
    /// <summary>The first instant the exception no longer applies: the start of the day after <see cref="Expires"/>.</summary>
    public DateTimeOffset EndsAt => new(Expires.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    /// <summary>
    /// Returns whether the exception applies at a time.
    /// </summary>
    /// <param name="now">Evaluation time.</param>
    /// <returns><c>true</c> before <see cref="EndsAt"/>.</returns>
    public bool AppliesAt(DateTimeOffset now) => now < EndsAt;
}
