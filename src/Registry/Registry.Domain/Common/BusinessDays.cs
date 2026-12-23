namespace Registry.Domain.Common;

/// <summary>
/// Business-day arithmetic (Monday to Friday, UTC). Public holidays are not modelled, so a deadline can fall early but
/// never late, which is the safe direction for a security timer.
/// </summary>
public static class BusinessDays
{
    /// <summary>
    /// Returns the time <paramref name="days"/> business days after <paramref name="start"/>, at the same time of day.
    /// </summary>
    /// <param name="start">Start time.</param>
    /// <param name="days">Business days to add (non-negative).</param>
    /// <returns>The deadline.</returns>
    public static DateTimeOffset Add(DateTimeOffset start, int days)
    {
        var result = start;
        var remaining = Guard.InRange(days, 0, int.MaxValue, "days");
        while (remaining > 0)
        {
            result = result.AddDays(1);
            if (result.UtcDateTime.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) remaining--;
        }

        return result;
    }
}
