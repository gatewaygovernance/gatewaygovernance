namespace Registry.Api.Mapping;

/// <summary>
/// Converts between domain enums and their identically named contract enums.
/// </summary>
public static class EnumMapper
{
    /// <summary>
    /// Maps an enum value to the member with the same name in <typeparamref name="TTarget"/>.
    /// </summary>
    /// <typeparam name="TTarget">Target enum type.</typeparam>
    /// <param name="value">Source enum value.</param>
    /// <returns>The equivalent target value.</returns>
    public static TTarget Map<TTarget>(Enum value)
        where TTarget : struct, Enum =>
        Enum.Parse<TTarget>(value.ToString());
}
