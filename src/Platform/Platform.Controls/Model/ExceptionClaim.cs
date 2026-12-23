namespace Platform.Controls.Model;

/// <summary>
/// What a controls file claims an exception permits, as checked against the exception's approved record (ADR-0011
/// decision 6).
/// </summary>
/// <param name="Component">Component the file is for.</param>
/// <param name="ControlId">Control the exception lowers.</param>
/// <param name="Target">Target it lowers the control for, or <c>null</c> for the component default.</param>
/// <param name="ExceptionId">Exception id given in the file.</param>
/// <param name="Expires">Expiry given in the file; the approved record must cover it.</param>
public sealed record ExceptionClaim(string Component, string ControlId, ControlTarget? Target, string ExceptionId, DateOnly Expires);

/// <summary>
/// Confirms exception claims against approved exception records, when a component has a source of approvals (the AI
/// Registry). Without one, exceptions are checked only for format and expiry. A claim the verifier does not confirm
/// is treated as absent, so the control runs at its stricter mode.
/// </summary>
public interface IControlExceptionVerifier
{
    /// <summary>Whether this source is in use (e.g. the gateway only asks the registry when policy comes from it).</summary>
    bool IsEnabled => true;

    /// <summary>
    /// Confirms claims.
    /// </summary>
    /// <param name="claims">Claims to check.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The claims that are approved; any claim missing from the result is unconfirmed.</returns>
    Task<IReadOnlySet<ExceptionClaim>> ConfirmAsync(IReadOnlyList<ExceptionClaim> claims, CancellationToken cancellationToken);
}
