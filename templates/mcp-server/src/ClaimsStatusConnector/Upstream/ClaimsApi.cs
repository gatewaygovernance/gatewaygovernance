using System.Net.Http.Json;
using Platform.Security.Data;

namespace ClaimsStatusConnector.Upstream;

/// <summary>
/// The claims system's service API (MS-I02: domain systems are reached through their APIs, never their databases).
/// Registered with <c>AddUpstream</c>, so it has the standard resilience policies and its time is reported separately.
/// </summary>
/// <param name="http">HTTP client.</param>
public sealed class ClaimsApi(HttpClient http)
{
    /// <summary>
    /// Reads one claim.
    /// </summary>
    /// <param name="claimId">Claim number.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The claim.</returns>
    /// <exception cref="HttpRequestException">When the claims system fails.</exception>
    public async Task<ClaimRecord> GetAsync(string claimId, CancellationToken cancellationToken) =>
        await http.GetFromJsonAsync<ClaimRecord>($"claims/{Uri.EscapeDataString(claimId)}", cancellationToken)
        ?? throw new HttpRequestException("The claims system returned no claim.");
}

/// <summary>
/// A claim as the claims system returns it. The member's name is never returned by a tool; as a
/// <see cref="Sensitive{T}"/> it cannot reach a log line or an exception message either (MS-12).
/// </summary>
/// <param name="ClaimId">Claim number.</param>
/// <param name="Status">Adjudication status.</param>
/// <param name="AmountBilled">Amount billed.</param>
/// <param name="AmountPaid">Amount paid.</param>
/// <param name="AdjudicatorNote">Adjudicator's note.</param>
/// <param name="MemberName">The member's name.</param>
public sealed record ClaimRecord(string ClaimId, string Status, decimal AmountBilled, decimal? AmountPaid, string? AdjudicatorNote, Sensitive<string>? MemberName);
