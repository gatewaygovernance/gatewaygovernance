namespace Platform.Identity.Providers.Validation;

/// <summary>
/// Refuses a token issued for longer than its issuer may grant (ID-05): federated and interactive credentials live at
/// most an hour by default, and an issuer whose mechanism grants longer (managed identity tokens) is configured with a
/// longer maximum and a documented residual window, bounded by next-call deny (EP-01). Expiry itself is always required.
/// </summary>
public static class TokenLifetime
{
    /// <summary>
    /// Checks a validated token's lifetime against its issuer's maximum.
    /// </summary>
    /// <param name="issued">When it was issued (<c>iat</c>, else <c>nbf</c>, else now for a token that states neither).</param>
    /// <param name="expires">When it expires.</param>
    /// <param name="options">The issuer's settings.</param>
    /// <exception cref="IdentityRejection">When the lifetime exceeds the maximum by more than the allowed clock skew.</exception>
    public static void Check(DateTimeOffset issued, DateTimeOffset expires, IdentityProviderOptions options)
    {
        if (expires - issued > options.MaxTokenLifetime + options.ClockSkew)
        {
            throw IdentityRejection.Unauthorized(IdentityReasons.TokenInvalid, $"The token's lifetime exceeds the {options.MaxTokenLifetime} identity provider '{options.Id}' may grant.");
        }
    }
}
