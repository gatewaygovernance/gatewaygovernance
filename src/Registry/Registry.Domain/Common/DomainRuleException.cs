namespace Registry.Domain.Common;

/// <summary>
/// Raised when an operation violates one or more domain rules. The API surfaces it as HTTP 422 with every violation listed.
/// </summary>
public sealed class DomainRuleException : Exception
{
    /// <summary>
    /// Creates an exception carrying several violations.
    /// </summary>
    /// <param name="violations">The rule violations that blocked the operation; must not be empty.</param>
    public DomainRuleException(IReadOnlyList<GuardViolation> violations)
        : base(string.Join("; ", violations.Select(v => $"{v.Code}: {v.Message}")))
    {
        Violations = violations;
    }

    /// <summary>
    /// Creates an exception carrying a single violation.
    /// </summary>
    /// <param name="code">Stable violation code.</param>
    /// <param name="message">Human-readable explanation.</param>
    public DomainRuleException(string code, string message)
        : this([new GuardViolation(code, message)])
    {
    }

    /// <summary>
    /// The violations that caused the operation to be rejected.
    /// </summary>
    public IReadOnlyList<GuardViolation> Violations { get; }

    /// <summary>
    /// Throws a <see cref="DomainRuleException"/> when <paramref name="violations"/> is non-empty.
    /// </summary>
    /// <param name="violations">Violations collected by a guard evaluation.</param>
    public static void ThrowIfAny(IReadOnlyList<GuardViolation> violations)
    {
        if (violations.Count > 0)
        {
            throw new DomainRuleException(violations);
        }
    }
}
