using System.ComponentModel;
using System.Text.RegularExpressions;
using ClaimsStatusConnector.Upstream;
using McpServer.Sdk.Governance;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ClaimsStatusConnector.Tools;

/// <summary>
/// The connector's tools. Each one declares its governance; the SDK authenticates, authorizes, projects, audits and
/// traces every call, so a tool contains only the domain logic.
/// </summary>
/// <param name="claims">The claims system's service API.</param>
[McpServerToolType]
public sealed partial class ClaimTools(ClaimsApi claims)
{
    /// <summary>
    /// Returns the adjudication status of one claim.
    /// </summary>
    /// <param name="claimId">Claim number.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The claim's status, projected per persona by the SDK.</returns>
    [McpServerTool(Name = "claim_status", UseStructuredContent = true, ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Returns the adjudication status and amounts of one pharmacy claim.")]
    [ToolGovernance(["claims", "demographics"], "claims.read", writes: false, idempotent: true, callsPerMinute: 60, Example = """{"claimId":"CLM00012345"}""")]
    public async Task<ClaimStatus> GetStatusAsync([Description("Claim number: 8 to 20 capital letters or digits.")] string claimId, CancellationToken cancellationToken)
    {
        if (!ClaimNumber().IsMatch(claimId)) throw new McpException("claimId must be 8 to 20 capital letters or digits.");
        var claim = await claims.GetAsync(claimId, cancellationToken);
        return new ClaimStatus(claim.ClaimId, claim.Status, claim.AmountBilled, claim.AmountPaid, claim.AdjudicatorNote, claim.MemberName?.Value);
    }

    /// <summary>The claim number format.</summary>
    [GeneratedRegex("^[A-Z0-9]{8,20}$")]
    private static partial Regex ClaimNumber();
}

/// <summary>
/// What <c>claim_status</c> returns. Properties marked <see cref="VisibleToAttribute"/> reach only the personas or
/// audience named; the SDK removes them for everyone else before the result leaves the connector (MS-04). Properties
/// marked <see cref="IdentifierAttribute"/> leave only for a caller holding the re-identification scope (GR-07).
/// </summary>
/// <param name="ClaimId">Claim number.</param>
/// <param name="Status">Adjudication status.</param>
/// <param name="AmountBilled">Amount billed.</param>
/// <param name="AmountPaid">Amount paid; staff only.</param>
/// <param name="AdjudicatorNote">Adjudicator's note; pharmacy staff only.</param>
/// <param name="MemberName">The member's name; only when re-identified.</param>
public sealed record ClaimStatus(
    string ClaimId,
    string Status,
    decimal AmountBilled,
    [property: VisibleTo(Audience = "internal")] decimal? AmountPaid,
    [property: VisibleTo("pharmacy_user")] string? AdjudicatorNote,
    [property: Identifier("demographics")] string? MemberName = null);
