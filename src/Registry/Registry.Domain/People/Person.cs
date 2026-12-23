using Registry.Domain.Common;

namespace Registry.Domain.People;

/// <summary>
/// A human who holds a role on an agent (sponsor, operator, reviewer). Email is the natural key used by bulk import.
/// </summary>
public sealed class Person : IAuditable
{
    /// <summary>Required by EF Core for materialization.</summary>
    private Person()
    {
    }

    /// <summary>
    /// Creates a new person.
    /// </summary>
    /// <param name="displayName">Display name.</param>
    /// <param name="email">Email address; stored lower-case.</param>
    /// <param name="identityProviderId">Identity provider the person signs in with, if known.</param>
    /// <param name="identityProviderSubject">Subject identifier at that provider, if known.</param>
    /// <param name="active">Whether the person may hold agent roles.</param>
    public Person(string displayName, string email, string? identityProviderId, string? identityProviderSubject, bool active = true)
    {
        Id = Guid.NewGuid();
        Update(displayName, email, identityProviderId, identityProviderSubject, active);
    }

    /// <summary>Primary key.</summary>
    public Guid Id { get; private set; }

    /// <summary>Display name.</summary>
    public string DisplayName { get; private set; } = string.Empty;

    /// <summary>Lower-case email address; unique.</summary>
    public string Email { get; private set; } = string.Empty;

    /// <summary>Identity provider identifier, e.g. <c>entra-corporate</c>.</summary>
    public string? IdentityProviderId { get; private set; }

    /// <summary>Subject identifier at the identity provider.</summary>
    public string? IdentityProviderSubject { get; private set; }

    /// <summary>Whether the person may currently hold agent roles.</summary>
    public bool Active { get; private set; }

    /// <summary>When the person was recorded as having left (SP-03), if they have.</summary>
    public DateTimeOffset? DeactivatedAt { get; private set; }

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Replaces the person's details.
    /// </summary>
    /// <param name="displayName">Display name.</param>
    /// <param name="email">Email address; stored lower-case.</param>
    /// <param name="identityProviderId">Identity provider identifier.</param>
    /// <param name="identityProviderSubject">Subject at the identity provider.</param>
    /// <param name="active">Whether the person is active.</param>
    /// <returns><c>true</c> when any value changed.</returns>
    public bool Update(string displayName, string email, string? identityProviderId, string? identityProviderSubject, bool active)
    {
        var name = Guard.NotBlank(displayName, "displayName");
        var normalizedEmail = Guard.NotBlank(email, "email").ToLowerInvariant();
        var idp = Guard.Optional(identityProviderId);
        var subject = Guard.Optional(identityProviderSubject);

        var changed = name != DisplayName || normalizedEmail != Email || idp != IdentityProviderId
                      || subject != IdentityProviderSubject || active != Active;

        DisplayName = name;
        Email = normalizedEmail;
        IdentityProviderId = idp;
        IdentityProviderSubject = subject;
        Active = active;
        return changed;
    }

    /// <summary>
    /// Returns whether new details would bind the person to another sign-in identity or change whether they are
    /// active. Separation of duties and departure rest on both, so only people synchronisation may change them.
    /// </summary>
    /// <param name="identityProviderId">New identity provider identifier.</param>
    /// <param name="identityProviderSubject">New subject at the identity provider.</param>
    /// <param name="active">New active flag.</param>
    /// <returns><c>true</c> when the binding or the active flag would change.</returns>
    public bool ChangesIdentityOrStatus(string? identityProviderId, string? identityProviderSubject, bool active) =>
        Guard.Optional(identityProviderId) != IdentityProviderId || Guard.Optional(identityProviderSubject) != IdentityProviderSubject || active != Active;

    /// <summary>
    /// Records that the person has left (SP-03). They can no longer hold agent roles.
    /// </summary>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when this is the first record of the departure.</returns>
    public bool Deactivate(DateTimeOffset now)
    {
        if (DeactivatedAt is not null) return false;
        Active = false;
        DeactivatedAt = now;
        return true;
    }

    /// <inheritdoc />
    public object ToAuditSnapshot() => new { Id, DisplayName, Email, IdentityProviderId, IdentityProviderSubject, Active, DeactivatedAt };
}
