namespace Platform.Controls.Model;

/// <summary>
/// A configured mode for a control or one of its targets, with what justifies it when it is below the default.
/// </summary>
/// <param name="Mode">Configured mode.</param>
/// <param name="Source">Where it came from (see <see cref="ModeSources"/>).</param>
/// <param name="Exception">The approved exception, when the mode is lowered under one.</param>
/// <param name="NotApplicable">Why the control does not apply, when the mode is <c>off</c> permanently.</param>
public sealed record ModeSetting(ControlMode Mode, string Source, ControlException? Exception = null, string? NotApplicable = null)
{
    /// <summary>
    /// Returns the mode in force: the configured mode while its exception applies, otherwise the fallback. An expired
    /// exception therefore returns the control to the stricter fallback without a deploy.
    /// </summary>
    /// <param name="now">Evaluation time.</param>
    /// <param name="fallback">Mode when the exception has expired.</param>
    /// <returns>The mode in force.</returns>
    public ControlMode At(DateTimeOffset now, ControlMode fallback) =>
        Exception is null || Exception.AppliesAt(now) ? Mode : fallback;
}

/// <summary>
/// Where a mode came from, as shown in reports.
/// </summary>
public static class ModeSources
{
    /// <summary>The control's declared default.</summary>
    public const string Default = "default";

    /// <summary>The component's controls file.</summary>
    public const string File = "file";

    /// <summary>A deprecated setting (see <see cref="ControlDefinition.Legacy"/>).</summary>
    public const string Legacy = "legacy";
}
