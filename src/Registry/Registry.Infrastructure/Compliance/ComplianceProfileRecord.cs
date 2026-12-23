using Registry.Domain.Common;

namespace Registry.Infrastructure.Compliance;

/// <summary>
/// Persistent record of a compliance profile version applied to this registry, so auditors can see exactly which
/// rules were in force and when they changed.
/// </summary>
public sealed class ComplianceProfileRecord : IAuditable
{
    /// <summary>Required by EF Core for materialization.</summary>
    private ComplianceProfileRecord()
    {
    }

    /// <summary>
    /// Creates a record for a newly applied profile.
    /// </summary>
    /// <param name="profileId">Profile id.</param>
    public ComplianceProfileRecord(string profileId)
    {
        ProfileId = profileId;
    }

    /// <summary>Profile id (primary key).</summary>
    public string ProfileId { get; private set; } = string.Empty;

    /// <summary>Profile display name.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Profile version.</summary>
    public int Version { get; private set; }

    /// <summary>SHA-256 of <see cref="Content"/>.</summary>
    public string ContentHash { get; private set; } = string.Empty;

    /// <summary>Canonical JSON of the applied profile.</summary>
    public string Content { get; private set; } = string.Empty;

    /// <summary>Whether the profile is currently active.</summary>
    public bool Active { get; private set; }

    /// <summary>Time this version/state was applied.</summary>
    public DateTimeOffset AppliedAt { get; private set; }

    /// <inheritdoc />
    public string AuditId => ProfileId;

    /// <summary>
    /// Records the currently configured profile content and activation state.
    /// </summary>
    /// <param name="name">Profile name.</param>
    /// <param name="version">Profile version.</param>
    /// <param name="content">Canonical JSON content.</param>
    /// <param name="contentHash">Hash of the content.</param>
    /// <param name="active">Whether the profile is active.</param>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when the content or state changed.</returns>
    public bool Apply(string name, int version, string content, string contentHash, bool active, DateTimeOffset now)
    {
        if (ContentHash == contentHash && Active == active) return false;

        Name = name;
        Version = version;
        Content = content;
        ContentHash = contentHash;
        Active = active;
        AppliedAt = now;
        return true;
    }

    /// <summary>
    /// Marks the profile inactive without changing its last applied content.
    /// </summary>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when the profile was active.</returns>
    public bool Deactivate(DateTimeOffset now) => Apply(Name, Version, Content, ContentHash, active: false, now);

    /// <inheritdoc />
    public object ToAuditSnapshot() => new { ProfileId, Name, Version, ContentHash, Active, AppliedAt };
}
