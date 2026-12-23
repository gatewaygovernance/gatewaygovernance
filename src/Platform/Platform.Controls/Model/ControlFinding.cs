namespace Platform.Controls.Model;

/// <summary>
/// The would-be denial of a control running in <c>audit</c> mode (ADR-0011 decision 2).
/// </summary>
public static class ControlFinding
{
    /// <summary>
    /// Formats a finding.
    /// </summary>
    /// <param name="controlId">Control id.</param>
    /// <param name="reason">Denial reason that was not enforced.</param>
    /// <returns><c>{control}:{reason}</c>.</returns>
    public static string Format(string controlId, string reason) => $"{controlId}:{reason}";
}
