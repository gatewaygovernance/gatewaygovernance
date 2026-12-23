namespace Platform.Controls.Model;

/// <summary>
/// How a control acts (ADR-0011), ordered from least to most strict so modes compare with <c>&lt;</c>.
/// </summary>
public enum ControlMode
{
    /// <summary>The control is not evaluated.</summary>
    Off = 0,

    /// <summary>The control is evaluated; a would-be denial is recorded but not enforced.</summary>
    Audit = 1,

    /// <summary>The control denies, blocks or rejects.</summary>
    Enforce = 2,
}

/// <summary>
/// Text form of <see cref="ControlMode"/> as written in controls files and reports.
/// </summary>
public static class ControlModes
{
    /// <summary>
    /// Parses a mode name (<c>enforce</c>, <c>audit</c>, <c>off</c>; case-insensitive).
    /// </summary>
    /// <param name="text">Mode name.</param>
    /// <param name="mode">The parsed mode.</param>
    /// <returns><c>true</c> when the name is a mode.</returns>
    public static bool TryParse(string? text, out ControlMode mode)
    {
        mode = ControlMode.Enforce;
        return text is not null
               && !int.TryParse(text, out _)
               && Enum.TryParse(text, ignoreCase: true, out mode)
               && Enum.IsDefined(mode);
    }

    /// <summary>
    /// Returns the name written in files and reports.
    /// </summary>
    /// <param name="mode">Mode.</param>
    /// <returns>The lower-case name.</returns>
    public static string Name(ControlMode mode) => mode.ToString().ToLowerInvariant();
}
