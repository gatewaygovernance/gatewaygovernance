using Registry.Domain.Agents;

namespace Registry.Domain.Compliance;

/// <summary>
/// Expiry and recertification periods for one agent class (ADR-0012 decision 7).
/// </summary>
/// <param name="ExpiresAfterDays">Days from activation or renewal until the agent expires; <c>null</c> when it never expires.</param>
/// <param name="RecertifyEveryDays">Days between recertifications.</param>
public sealed record ClassLifecycle(int? ExpiresAfterDays = null, int? RecertifyEveryDays = null);

/// <summary>
/// Lifecycle timings (ADR-0012 decision 7). In a profile every value is optional; <see cref="Compose"/> takes the
/// shortest value any profile sets and falls back to <see cref="Default"/> for the rest.
/// </summary>
/// <param name="Enterprise">Enterprise agents.</param>
/// <param name="Application">Application agents.</param>
/// <param name="SponsorDepartureGraceBusinessDays">Business days to reassign a departed sponsor before the agent is suspended.</param>
/// <param name="PersonaReviewGraceDays">Days past a persona's review date before it stops being usable.</param>
public sealed record LifecycleRules(
    ClassLifecycle? Enterprise = null,
    ClassLifecycle? Application = null,
    int? SponsorDepartureGraceBusinessDays = null,
    int? PersonaReviewGraceDays = null)
{
    /// <summary>Longest period any value may set, so a typo cannot disable a control for decades.</summary>
    private const int MaxDays = 3650;

    /// <summary>Platform defaults, used when no profile sets a value.</summary>
    public static LifecycleRules Default { get; } = new(new ClassLifecycle(90, 90), new ClassLifecycle(null, 365), 5, 30);

    /// <summary>Business days a departed sponsor's agents wait for reassignment.</summary>
    public int DepartureGrace => SponsorDepartureGraceBusinessDays ?? Default.SponsorDepartureGraceBusinessDays!.Value;

    /// <summary>Days an unreviewed persona stays usable past its review date.</summary>
    public int PersonaGrace => PersonaReviewGraceDays ?? Default.PersonaReviewGraceDays!.Value;

    /// <summary>
    /// Returns the timings for an agent class.
    /// </summary>
    /// <param name="agentClass">Agent class.</param>
    /// <returns>The class timings.</returns>
    public ClassLifecycle For(AgentClass agentClass) =>
        (agentClass == AgentClass.Enterprise ? Enterprise : Application) ?? new ClassLifecycle();

    /// <summary>
    /// Composes profile values strictest-wins (the shortest period) over the platform defaults.
    /// </summary>
    /// <param name="profiles">Each profile's lifecycle section.</param>
    /// <returns>Fully populated rules.</returns>
    public static LifecycleRules Compose(IEnumerable<LifecycleRules> profiles)
    {
        var all = profiles.ToList();
        return new LifecycleRules(
            ComposeClass(all.Select(r => r.Enterprise).OfType<ClassLifecycle>().ToList(), Default.Enterprise!),
            ComposeClass(all.Select(r => r.Application).OfType<ClassLifecycle>().ToList(), Default.Application!),
            Shortest(all.Select(r => r.SponsorDepartureGraceBusinessDays)) ?? Default.SponsorDepartureGraceBusinessDays,
            Shortest(all.Select(r => r.PersonaReviewGraceDays)) ?? Default.PersonaReviewGraceDays);
    }

    /// <summary>
    /// Validates one profile's lifecycle section: every set value is between 1 and 3650 days.
    /// </summary>
    /// <param name="rules">The section, or <c>null</c>.</param>
    /// <param name="errors">Receives problems.</param>
    public static void Validate(LifecycleRules? rules, List<string> errors)
    {
        if (rules is null) return;
        Check(rules.Enterprise?.ExpiresAfterDays, "lifecycle.enterprise.expiresAfterDays", errors);
        Check(rules.Enterprise?.RecertifyEveryDays, "lifecycle.enterprise.recertifyEveryDays", errors);
        Check(rules.Application?.ExpiresAfterDays, "lifecycle.application.expiresAfterDays", errors);
        Check(rules.Application?.RecertifyEveryDays, "lifecycle.application.recertifyEveryDays", errors);
        Check(rules.SponsorDepartureGraceBusinessDays, "lifecycle.sponsorDepartureGraceBusinessDays", errors);
        Check(rules.PersonaReviewGraceDays, "lifecycle.personaReviewGraceDays", errors);
    }

    /// <summary>
    /// Composes one class: the shortest value any profile sets per field, else the default.
    /// </summary>
    private static ClassLifecycle ComposeClass(IReadOnlyList<ClassLifecycle> profiles, ClassLifecycle fallback) => new(
        Shortest(profiles.Select(c => c.ExpiresAfterDays)) ?? fallback.ExpiresAfterDays,
        Shortest(profiles.Select(c => c.RecertifyEveryDays)) ?? fallback.RecertifyEveryDays);

    /// <summary>
    /// Returns the smallest set value, or <c>null</c> when none is set.
    /// </summary>
    private static int? Shortest(IEnumerable<int?> values) => values.OfType<int>().Cast<int?>().Min();

    /// <summary>
    /// Adds an error when a set value is out of range.
    /// </summary>
    private static void Check(int? value, string name, List<string> errors)
    {
        if (value is { } days && days is < 1 or > MaxDays) errors.Add($"{name} is {days}; it must be between 1 and {MaxDays}.");
    }
}
