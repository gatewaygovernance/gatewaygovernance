using System.Text.RegularExpressions;
using Registry.Domain.Common;

namespace Registry.Domain.Catalog;

/// <summary>
/// A third-party credential the gateway holds and injects at call time for a server that cannot accept a federated or
/// workload identity token (ID-07 default pattern). The agent never sees it; only its reference is registered here, the
/// value lives in the platform secret store. Each one is a recorded deviation from ID-02 with an owner and a rotation
/// schedule (SC-02).
/// </summary>
/// <param name="SecretRef">Name of the secret in the gateway's mounted secret store (lower-case slug, never a value).</param>
/// <param name="HeaderName">HTTP header the credential is sent in (e.g. <c>Authorization</c>, <c>X-Api-Key</c>).</param>
/// <param name="Scheme">Optional scheme prefix (e.g. <c>Bearer</c>); <c>null</c> sends the raw value.</param>
/// <param name="OwnerId">Person accountable for the credential and its rotation.</param>
/// <param name="RotationDays">Rotation schedule in days (1-365).</param>
/// <param name="DeviationReference">Reference to the approved ID-02 deviation (e.g. a decision-log or ticket id).</param>
public sealed partial record InjectedCredential(
    string SecretRef,
    string HeaderName,
    string? Scheme,
    Guid OwnerId,
    int RotationDays,
    string DeviationReference)
{
    /// <summary>Headers a credential may never be injected into (transport, MCP protocol and gateway identity headers).</summary>
    private static readonly HashSet<string> ReservedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Content-Length", "Content-Type", "Transfer-Encoding", "Connection", "Accept",
        "Mcp-Session-Id", "Mcp-Protocol-Version", "Mcp-Method", "Mcp-Name", "X-Subject-Token", "X-Approval-Token", "X-Agent-Principal",
    };

    /// <summary>
    /// Validates the credential settings for a server's forwarding strategy.
    /// </summary>
    /// <param name="credential">Registered credential, if any.</param>
    /// <param name="forwarding">The server's forwarding strategy.</param>
    /// <returns>The normalized credential, or <c>null</c> when the strategy needs none.</returns>
    /// <exception cref="DomainRuleException">When the credential is missing, misplaced or invalid.</exception>
    public static InjectedCredential? Validate(InjectedCredential? credential, CredentialForwarding forwarding)
    {
        if (forwarding != CredentialForwarding.GatewayInjected)
        {
            return credential is null
                ? null
                : throw new DomainRuleException("catalog.credential_unexpected", "An injected credential is only allowed with gateway-injected forwarding.");
        }

        if (credential is null)
        {
            throw new DomainRuleException("catalog.credential_missing", "Gateway-injected forwarding requires an injected credential (ID-07).");
        }

        var secretRef = Guard.NotBlank(credential.SecretRef, "secretRef");
        if (!SecretRefPattern().IsMatch(secretRef))
        {
            throw new DomainRuleException("catalog.secret_ref_invalid", $"Secret reference '{secretRef}' must match {SecretRefPattern()}.");
        }

        var header = Guard.NotBlank(credential.HeaderName, "headerName");
        if (!HeaderPattern().IsMatch(header) || ReservedHeaders.Contains(header))
        {
            throw new DomainRuleException("catalog.credential_header_invalid", $"'{header}' cannot carry an injected credential.");
        }

        var scheme = Guard.Optional(credential.Scheme);
        if (scheme is not null && !HeaderPattern().IsMatch(scheme))
        {
            throw new DomainRuleException("catalog.credential_scheme_invalid", $"'{scheme}' is not a valid authentication scheme.");
        }

        return new InjectedCredential(
            secretRef,
            header,
            scheme,
            Guard.NotEmpty(credential.OwnerId, "credential.ownerId"),
            Guard.InRange(credential.RotationDays, 1, 365, "rotationDays"),
            Guard.NotBlank(credential.DeviationReference, "deviationReference"));
    }

    /// <summary>Secret references: lower-case slug that maps to one file in the mounted store (no paths).</summary>
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,126}$")]
    private static partial Regex SecretRefPattern();

    /// <summary>RFC 9110 token characters (header field names and authentication schemes).</summary>
    [GeneratedRegex(@"^[!#$%&'*+\-.^_`|~0-9A-Za-z]+$")]
    private static partial Regex HeaderPattern();
}
