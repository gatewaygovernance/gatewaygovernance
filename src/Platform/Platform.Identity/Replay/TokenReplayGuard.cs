using Platform.Security.Hashing;

namespace Platform.Identity.Replay;

/// <summary>
/// Enforces each validated token's replay protection (plan item 3.9): a single-use token is accepted once; a token bound
/// to an agent is refused when any other agent presents it (a stolen SAML assertion cannot be reused elsewhere).
/// Claims are remembered until the token expires plus a margin for clock skew.
/// </summary>
/// <param name="store">Shared replay store.</param>
/// <param name="clock">Time source.</param>
public sealed class TokenReplayGuard(ITokenReplayStore store, TimeProvider clock)
{
    /// <summary>Extra retention beyond token expiry, covering the maximum allowed clock skew.</summary>
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Applies replay protection to both tokens of a request.
    /// </summary>
    /// <param name="actor">Validated actor.</param>
    /// <param name="subject">Validated subject.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task completing when both tokens pass.</returns>
    /// <exception cref="IdentityRejection">401 <c>token_replayed</c>.</exception>
    public async Task EnforceAsync(ValidatedIdentity actor, ValidatedIdentity subject, CancellationToken cancellationToken)
    {
        await EnforceOneAsync(actor, actor, cancellationToken);
        await EnforceOneAsync(subject, actor, cancellationToken);
    }

    /// <summary>
    /// Accepts a token exactly once, whatever its provider's replay setting (an approval token).
    /// </summary>
    /// <param name="token">Validated token.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task completing when the token was not seen before.</returns>
    /// <exception cref="IdentityRejection">401 <c>token_invalid</c> without a token id, or <c>token_replayed</c>.</exception>
    public Task ConsumeAsync(ValidatedIdentity token, CancellationToken cancellationToken) =>
        token.TokenId is null
            ? throw IdentityRejection.Unauthorized(IdentityReasons.TokenInvalid, "The token has no id, so it cannot be used once only.")
            : EnforceOneAsync(token with { Replay = ReplayProtection.SingleUse }, token, cancellationToken);

    /// <summary>
    /// Applies one token's replay protection.
    /// </summary>
    private async Task EnforceOneAsync(ValidatedIdentity token, ValidatedIdentity actor, CancellationToken cancellationToken)
    {
        if (token.Replay == ReplayProtection.None) return;

        var key = $"gw:replay:{token.ProviderId}:{Sha256Hex.Of(token.TokenId!)}";
        var owner = token.Replay == ReplayProtection.SingleUse ? Guid.NewGuid().ToString("N") : Sha256Hex.OfParts(actor.ProviderId, actor.Subject);
        var ttl = token.Expiry - clock.GetUtcNow() + Margin;
        var previous = await store.ClaimAsync(key, owner, ttl > TimeSpan.Zero ? ttl : Margin, cancellationToken);
        if (previous is not null && (token.Replay == ReplayProtection.SingleUse || previous != owner))
        {
            throw IdentityRejection.Unauthorized(IdentityReasons.TokenReplayed, $"The {token.Role.ToString().ToLowerInvariant()} token has already been used.");
        }
    }
}
