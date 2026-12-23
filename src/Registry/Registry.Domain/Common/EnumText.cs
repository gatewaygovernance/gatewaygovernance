namespace Registry.Domain.Common;

/// <summary>
/// Parses enum values written in configuration and import files, accepting kebab-case, snake_case and PascalCase
/// (e.g. <c>engineering-pipeline</c>, <c>engineering_pipeline</c>, <c>EngineeringPipeline</c>).
/// </summary>
public static class EnumText
{
    /// <summary>
    /// Parses a textual enum value.
    /// </summary>
    /// <typeparam name="TEnum">Target enum type.</typeparam>
    /// <param name="value">Text to parse.</param>
    /// <param name="field">Field name used in the violation message.</param>
    /// <returns>The parsed enum value.</returns>
    /// <exception cref="DomainRuleException">When the text does not name a member of <typeparamref name="TEnum"/>.</exception>
    public static TEnum Parse<TEnum>(string? value, string field)
        where TEnum : struct, Enum
    {
        var compact = (value ?? string.Empty).Replace("-", string.Empty).Replace("_", string.Empty);
        if (compact.Length > 0 && !char.IsDigit(compact[0]) && Enum.TryParse<TEnum>(compact, ignoreCase: true, out var parsed))
        {
            return parsed;
        }

        throw new DomainRuleException(
            $"validation.{field}_invalid",
            $"'{value}' is not a valid {field}. Expected one of: {string.Join(", ", Enum.GetNames<TEnum>())}.");
    }
}
