using Registry.Infrastructure.Auditing;

namespace Registry.Api.Security;

/// <summary>
/// Audit actor for HTTP requests: the authenticated caller, or <c>system</c> outside a request (startup tasks).
/// </summary>
/// <param name="httpContextAccessor">Accessor for the current request.</param>
public sealed class HttpAuditActor(IHttpContextAccessor httpContextAccessor) : IAuditActor
{
    /// <inheritdoc />
    public string ActorId => httpContextAccessor.HttpContext?.User.ActorId() ?? SystemAuditActor.SystemActorId;
}
