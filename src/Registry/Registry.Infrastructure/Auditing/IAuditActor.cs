namespace Registry.Infrastructure.Auditing;

/// <summary>
/// Supplies the identity recorded as the actor on audit events for the current unit of work.
/// </summary>
public interface IAuditActor
{
    /// <summary>
    /// Stable identifier of the caller (token object id / subject), or <c>system</c> for background work.
    /// </summary>
    string ActorId { get; }
}
