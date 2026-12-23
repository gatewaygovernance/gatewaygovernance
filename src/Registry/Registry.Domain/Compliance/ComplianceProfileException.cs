namespace Registry.Domain.Compliance;

/// <summary>
/// Raised when a compliance profile is invalid or when active profiles cannot be combined. The service fails to start
/// rather than run with an ambiguous rule set.
/// </summary>
public sealed class ComplianceProfileException : Exception
{
    /// <summary>
    /// Creates the exception with every validation or composition error found.
    /// </summary>
    /// <param name="errors">Human-readable errors; must not be empty.</param>
    public ComplianceProfileException(IReadOnlyList<string> errors)
        : base("Compliance profile configuration is invalid: " + string.Join(" | ", errors))
    {
        Errors = errors;
    }

    /// <summary>
    /// All errors found while validating or composing profiles.
    /// </summary>
    public IReadOnlyList<string> Errors { get; }
}
