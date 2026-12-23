namespace Platform.Controls.Model;

/// <summary>
/// Settings that check their own values after binding. Errors make the controls file invalid, so a bad value fails
/// validation and startup (or keeps the last good file on reload) instead of failing on a call.
/// </summary>
public interface IValidatedSettings
{
    /// <summary>
    /// Validates the bound values.
    /// </summary>
    /// <returns>Errors; empty when valid.</returns>
    IEnumerable<string> Validate();
}
