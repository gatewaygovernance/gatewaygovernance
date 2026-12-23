namespace Platform.Policy;

/// <summary>Request to introspect a presented key.</summary>
/// <param name="Key">The presented key.</param>
public sealed record CredentialIntrospectionRequest(string Key);

/// <summary>Introspection result (RFC 7662 style: an inactive key carries nothing else).</summary>
/// <param name="Active">Whether the key may be used now.</param>
/// <param name="AgentId">Agent.</param>
/// <param name="AgentKey">Agent external key.</param>
/// <param name="PrincipalId">Bound identity principal.</param>
/// <param name="Environment">Environment.</param>
/// <param name="ExpiresAt">Expiry.</param>
public sealed record CredentialIntrospection(bool Active, Guid? AgentId = null, string? AgentKey = null, string? PrincipalId = null, string? Environment = null, DateTimeOffset? ExpiresAt = null)
{
    /// <summary>The result for any key that may not be used.</summary>
    public static CredentialIntrospection Inactive { get; } = new(false);
}
