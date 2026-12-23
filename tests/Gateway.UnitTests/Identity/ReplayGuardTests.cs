using Gateway.Core.Errors;
using Gateway.TestSupport;
using Platform.Identity;
using Platform.Identity.Replay;

namespace Gateway.UnitTests.Identity;

/// <summary>
/// Replay protection (3.9): single-use tokens are accepted once; actor-bound tokens only for the agent that first used them.
/// </summary>
public sealed class ReplayGuardTests
{
    private readonly ManualClock _clock = new();
    private readonly TokenReplayGuard _guard;

    /// <summary>
    /// Creates the guard over an in-memory store.
    /// </summary>
    public ReplayGuardTests() => _guard = new TokenReplayGuard(new InMemoryTokenReplayStore(_clock), _clock);

    /// <summary>The same agent may reuse an actor-bound token; another agent may not.</summary>
    [Fact]
    public async Task BindToActor_RejectsOtherAgents()
    {
        var subject = Subject("assertion-1", ReplayProtection.BindToActor);

        await _guard.EnforceAsync(Actor("agent-a"), subject, CancellationToken.None);
        await _guard.EnforceAsync(Actor("agent-a"), subject, CancellationToken.None);
        var replay = await Assert.ThrowsAsync<IdentityRejection>(() => _guard.EnforceAsync(Actor("agent-b"), subject, CancellationToken.None));

        Assert.Equal(GatewayReasons.TokenReplayed, replay.Reason);
    }

    /// <summary>A single-use token is refused on second presentation, even by the same agent.</summary>
    [Fact]
    public async Task SingleUse_RejectsSecondUse()
    {
        var subject = Subject("assertion-2", ReplayProtection.SingleUse);

        await _guard.EnforceAsync(Actor("agent-a"), subject, CancellationToken.None);

        await Assert.ThrowsAsync<IdentityRejection>(() => _guard.EnforceAsync(Actor("agent-a"), subject, CancellationToken.None));
    }

    /// <summary>Claims are forgotten after the token expires (plus margin), bounding store growth.</summary>
    [Fact]
    public async Task Claims_ExpireWithToken()
    {
        var subject = Subject("assertion-3", ReplayProtection.BindToActor);
        await _guard.EnforceAsync(Actor("agent-a"), subject, CancellationToken.None);

        _clock.Advance(TimeSpan.FromMinutes(20));

        await _guard.EnforceAsync(Actor("agent-b"), subject, CancellationToken.None);
    }

    /// <summary>
    /// A validated actor identity without replay protection.
    /// </summary>
    private static ValidatedIdentity Actor(string principal) =>
        new("agents", TokenRole.Actor, principal, "https://agents.test", new Dictionary<string, object>(), DateTimeOffset.UtcNow.AddMinutes(10), null);

    /// <summary>
    /// A validated subject identity with the given token id and protection, expiring in ten minutes.
    /// </summary>
    private ValidatedIdentity Subject(string tokenId, ReplayProtection replay) =>
        new("saas", TokenRole.Subject, "member-7", "https://saas.test", new Dictionary<string, object>(), _clock.GetUtcNow().AddMinutes(10), null, tokenId, replay);
}
