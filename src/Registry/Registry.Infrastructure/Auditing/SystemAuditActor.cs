namespace Registry.Infrastructure.Auditing;

/// <summary>
/// Actor used for startup tasks, migrations and background jobs, and the default when no request context exists.
/// </summary>
public sealed class SystemAuditActor : IAuditActor
{
    /// <summary>The fixed actor id for system-initiated changes.</summary>
    public const string SystemActorId = "system";

    /// <inheritdoc />
    public string ActorId => SystemActorId;
}
