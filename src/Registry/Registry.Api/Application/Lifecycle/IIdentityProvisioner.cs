namespace Registry.Api.Application.Lifecycle;

/// <summary>
/// The identity to revoke.
/// </summary>
/// <param name="AgentId">Agent.</param>
/// <param name="ExternalKey">Agent external key.</param>
/// <param name="Environment">Environment (<c>dev</c>, <c>staging</c>, <c>prod</c>).</param>
/// <param name="PrincipalId">Identity principal.</param>
/// <param name="IdentityProvider">Identity provider that vouches for it, if fixed.</param>
/// <param name="CredentialKind">What it authenticates with (<c>federated</c>, <c>certificate</c>, <c>secret</c>).</param>
/// <param name="Reason">Why (<c>retirement</c> or <c>sponsor-departure</c>).</param>
public sealed record IdentityRevocationRequest(
    Guid AgentId, string ExternalKey, string Environment, string PrincipalId, string? IdentityProvider, string CredentialKind, string Reason);

/// <summary>
/// What the provisioner did.
/// </summary>
/// <param name="Revoked">Whether the credentials are revoked; <c>false</c> leaves a revocation for the owner to confirm.</param>
/// <param name="Detail">What happened, for the record.</param>
public sealed record IdentityRevocationResult(bool Revoked, string? Detail);

/// <summary>
/// Creates and revokes agent identities in an identity provider (ADR-0012 decision 3). The core depends only on this
/// interface; the built-in adapter is <see cref="ExternalIdentityProvisioner"/>, and vendor adapters (Entra, Okta,
/// Keycloak, AWS IAM) ship as plugins that replace it.
/// </summary>
public interface IIdentityProvisioner
{
    /// <summary>Adapter name, recorded on each revocation.</summary>
    string Name { get; }

    /// <summary>
    /// Revokes an identity's credentials, or reports that it cannot.
    /// </summary>
    /// <param name="request">The identity.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result.</returns>
    Task<IdentityRevocationResult> RevokeAsync(IdentityRevocationRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// The built-in <c>external</c> adapter: identities are created and revoked outside the registry, in any identity
/// provider. It never revokes, so every revocation waits for its owner to revoke and confirm, and is reported until
/// then. The registry refuses the identity at once regardless.
/// </summary>
public sealed class ExternalIdentityProvisioner : IIdentityProvisioner
{
    /// <summary>Adapter name.</summary>
    public const string AdapterName = "external";

    /// <inheritdoc />
    public string Name => AdapterName;

    /// <inheritdoc />
    public Task<IdentityRevocationResult> RevokeAsync(IdentityRevocationRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new IdentityRevocationResult(false, $"Identities are managed outside the registry: revoke {request.CredentialKind} credentials for {request.PrincipalId} and confirm."));
}
