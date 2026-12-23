namespace Registry.Contracts.People;

/// <summary>Request body to create or update a person.</summary>
/// <param name="DisplayName">Display name.</param>
/// <param name="Email">Unique email address.</param>
/// <param name="IdentityProviderId">Identity provider identifier.</param>
/// <param name="IdentityProviderSubject">Subject at the identity provider.</param>
/// <param name="Active">Whether the person may hold agent roles.</param>
public sealed record PersonRequest(
    string DisplayName,
    string Email,
    string? IdentityProviderId,
    string? IdentityProviderSubject,
    bool Active = true);

/// <summary>A person as returned by the API.</summary>
/// <param name="Id">Person id.</param>
/// <param name="DisplayName">Display name.</param>
/// <param name="Email">Email address.</param>
/// <param name="IdentityProviderId">Identity provider identifier.</param>
/// <param name="IdentityProviderSubject">Subject at the identity provider.</param>
/// <param name="Active">Whether the person is active.</param>
public sealed record PersonResponse(
    Guid Id,
    string DisplayName,
    string Email,
    string? IdentityProviderId,
    string? IdentityProviderSubject,
    bool Active);
