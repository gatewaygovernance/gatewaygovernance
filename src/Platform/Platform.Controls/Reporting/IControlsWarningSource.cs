namespace Platform.Controls.Reporting;

/// <summary>
/// Adds a component's own governance warnings (e.g. expired inspection suppressions) to the effective-controls report
/// and to the pipeline's <c>--validate-controls</c> output, beside the controls file's warnings.
/// </summary>
public interface IControlsWarningSource
{
    /// <summary>
    /// Returns the current warnings.
    /// </summary>
    /// <param name="now">Evaluation time.</param>
    /// <returns>Warnings; empty when there are none.</returns>
    IEnumerable<string> Warnings(DateTimeOffset now);
}
