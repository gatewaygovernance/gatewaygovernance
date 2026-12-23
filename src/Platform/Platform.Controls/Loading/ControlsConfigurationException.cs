namespace Platform.Controls.Loading;

/// <summary>
/// The controls configuration is invalid; the component must not start (ADR-0011 decision 8).
/// </summary>
/// <param name="errors">Every problem found.</param>
public sealed class ControlsConfigurationException(IReadOnlyList<string> errors)
    : Exception("Invalid controls configuration:" + Environment.NewLine + string.Join(Environment.NewLine, errors.Select(e => "  - " + e)))
{
    /// <summary>Every problem found.</summary>
    public IReadOnlyList<string> Errors => errors;
}
