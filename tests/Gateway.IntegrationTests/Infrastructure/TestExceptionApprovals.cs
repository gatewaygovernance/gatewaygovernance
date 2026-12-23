using Platform.Controls.Model;

namespace Gateway.IntegrationTests.Infrastructure;

/// <summary>
/// Stands in for the registry's exception approvals: a claim is confirmed when its exception id starts with
/// <see cref="ApprovedPrefix"/>, so each test chooses an approved or unapproved exception by name.
/// </summary>
public sealed class TestExceptionApprovals : IControlExceptionVerifier
{
    /// <summary>Exception ids with this prefix are approved.</summary>
    public const string ApprovedPrefix = "EXC-APPROVED";

    /// <inheritdoc />
    public Task<IReadOnlySet<ExceptionClaim>> ConfirmAsync(IReadOnlyList<ExceptionClaim> claims, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<ExceptionClaim>>(claims.Where(c => c.ExceptionId.StartsWith(ApprovedPrefix, StringComparison.Ordinal)).ToHashSet());
}
