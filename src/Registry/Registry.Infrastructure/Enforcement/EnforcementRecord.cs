using Registry.Domain.Common;

namespace Registry.Infrastructure.Enforcement;

/// <summary>
/// Registry mirror of a gateway enforcement action (agent-enforcement-levels: "mirrored into registry with audit"). Written from the
/// <c>enforcement-changed</c> topic; one row per published change, idempotent by message id.
/// </summary>
public sealed class EnforcementRecord : IAuditable
{
    /// <summary>Required by EF Core for materialization.</summary>
    private EnforcementRecord()
    {
    }

    /// <summary>Primary key (the integration message id, for idempotency).</summary>
    public Guid Id { get; private set; }

    /// <summary>Agent, or <c>null</c> for the global deny-all switch.</summary>
    public Guid? AgentId { get; private set; }

    /// <summary>Level name (normal, throttled, suspended, denied).</summary>
    public string Level { get; private set; } = string.Empty;

    /// <summary>Justification.</summary>
    public string Reason { get; private set; } = string.Empty;

    /// <summary>Administrator or automatic rule that set it.</summary>
    public string SetBy { get; private set; } = string.Empty;

    /// <summary>When it was set at the gateway.</summary>
    public DateTimeOffset SetAt { get; private set; }

    /// <summary>Automatic expiry.</summary>
    public DateTimeOffset? ExpiresAt { get; private set; }

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Creates a record from a received change.
    /// </summary>
    /// <param name="messageId">Integration message id.</param>
    /// <param name="agentId">Agent or <c>null</c>.</param>
    /// <param name="level">Level name.</param>
    /// <param name="reason">Justification.</param>
    /// <param name="setBy">Actor.</param>
    /// <param name="setAt">Time set.</param>
    /// <param name="expiresAt">Expiry.</param>
    /// <returns>The record.</returns>
    public static EnforcementRecord From(Guid messageId, Guid? agentId, string level, string reason, string setBy, DateTimeOffset setAt, DateTimeOffset? expiresAt) => new()
    {
        Id = messageId,
        AgentId = agentId,
        Level = Guard.NotBlank(level, "level").ToLowerInvariant(),
        Reason = reason,
        SetBy = Guard.NotBlank(setBy, "setBy"),
        SetAt = setAt,
        ExpiresAt = expiresAt,
    };

    /// <inheritdoc />
    public object ToAuditSnapshot() => new { Id, AgentId, Level, Reason, SetBy, SetAt, ExpiresAt };
}
