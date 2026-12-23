namespace Platform.Controls.Hosting;

/// <summary>
/// Where a component finds its controls file and the profiles it is checked against (section <c>Controls</c>).
/// </summary>
public sealed class ControlsOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Controls";

    /// <summary>
    /// Path of the controls file, or of a directory holding <c>{component}.yaml</c>. Unset means no file: every
    /// control runs at its declared default (<c>enforce</c> for security controls).
    /// </summary>
    public string? File { get; set; }

    /// <summary>Directory of compliance profile files whose <c>requiredControls</c> apply.</summary>
    public string? ProfilesDirectory { get; set; }

    /// <summary>Profiles active in addition to those the controls file lists (e.g. a component's own active profiles).</summary>
    public List<string> Profiles { get; set; } = [];

    /// <summary>Longest exception allowed, in days (ADR-0011 decision 6); profiles may lower it.</summary>
    public int MaxExceptionDays { get; set; } = 90;

    /// <summary>How often exceptions are re-confirmed with the approval source, so a revoked exception stops applying.</summary>
    public TimeSpan ExceptionRecheckInterval { get; set; } = TimeSpan.FromMinutes(15);
}
