namespace Registry.Domain.Common;

/// <summary>
/// Shared argument checks used by entity constructors and mutators so validation rules and codes stay consistent.
/// </summary>
public static class Guard
{
    /// <summary>
    /// Ensures a required text value is present and returns it trimmed.
    /// </summary>
    /// <param name="value">The value to check.</param>
    /// <param name="field">Field name used in the violation code and message.</param>
    /// <returns>The trimmed value.</returns>
    /// <exception cref="DomainRuleException">When the value is null, empty or whitespace.</exception>
    public static string NotBlank(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new DomainRuleException($"validation.{field}_required", $"'{field}' is required.");
        }

        return value.Trim();
    }

    /// <summary>
    /// Trims an optional text value, normalizing blank input to <c>null</c>.
    /// </summary>
    /// <param name="value">The optional value.</param>
    /// <returns>The trimmed value, or <c>null</c> when blank.</returns>
    public static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// Ensures an integer lies within an inclusive range.
    /// </summary>
    /// <param name="value">The value to check.</param>
    /// <param name="min">Inclusive lower bound.</param>
    /// <param name="max">Inclusive upper bound.</param>
    /// <param name="field">Field name used in the violation code and message.</param>
    /// <returns>The value when valid.</returns>
    /// <exception cref="DomainRuleException">When the value is outside the range.</exception>
    public static int InRange(int value, int min, int max, string field)
    {
        if (value < min || value > max)
        {
            throw new DomainRuleException($"validation.{field}_out_of_range", $"'{field}' must be between {min} and {max}.");
        }

        return value;
    }

    /// <summary>
    /// Ensures a reference identifier is not the empty GUID.
    /// </summary>
    /// <param name="value">The identifier to check.</param>
    /// <param name="field">Field name used in the violation code and message.</param>
    /// <returns>The identifier when valid.</returns>
    /// <exception cref="DomainRuleException">When the identifier is <see cref="Guid.Empty"/>.</exception>
    public static Guid NotEmpty(Guid value, string field)
    {
        if (value == Guid.Empty)
        {
            throw new DomainRuleException($"validation.{field}_required", $"'{field}' is required.");
        }

        return value;
    }
}
