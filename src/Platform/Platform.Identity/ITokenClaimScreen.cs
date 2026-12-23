namespace Platform.Identity;

/// <summary>
/// Screens the claims of a validated token for data that must never travel in a token (token-claim-screening): once sensitive data is
/// in a claim, every place the token reaches (logs, caches, downstream servers) becomes a place that data is processed.
/// </summary>
public interface ITokenClaimScreen
{
    /// <summary>
    /// Returns the names of the claims that carry sensitive data.
    /// </summary>
    /// <param name="identity">Validated identity.</param>
    /// <returns>Offending claim names (never their values); empty when the token is clean.</returns>
    IReadOnlyList<string> Screen(ValidatedIdentity identity);
}
