namespace Registry.Contracts.Agents;

/// <summary>Request to issue a gateway key.</summary>
/// <param name="LifetimeDays">Lifetime, 1-90 days; 30 when omitted.</param>
public sealed record CredentialIssueRequest(int? LifetimeDays);

/// <summary>Request to revoke a gateway key.</summary>
/// <param name="Reason">Why.</param>
public sealed record CredentialRevocationRequest(string Reason);

/// <summary>A gateway key, without its secret.</summary>
/// <param name="Id">Record id.</param>
/// <param name="AgentId">Agent.</param>
/// <param name="PrincipalId">Bound identity principal.</param>
/// <param name="Last4">Last four characters of the key.</param>
/// <param name="IssuedBy">Issuer.</param>
/// <param name="IssuedAt">Issue time.</param>
/// <param name="ExpiresAt">Expiry.</param>
/// <param name="RevokedAt">Revocation time.</param>
/// <param name="RevocationReason">Revocation reason.</param>
/// <param name="Usable">Whether the key itself is unrevoked and unexpired.</param>
public sealed record GatewayCredentialDto(
    Guid Id, Guid AgentId, string PrincipalId, string Last4, string IssuedBy, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, DateTimeOffset? RevokedAt, string? RevocationReason, bool Usable);

/// <summary>One-call onboarding (ID-F01): register the agent and issue a gateway key for one of its identities.</summary>
/// <param name="Agent">Registration; the agent is created in Draft and still needs approval, attestation and activation.</param>
/// <param name="Environment">Identity environment to issue the key for (<c>prod</c> when omitted).</param>
/// <param name="CredentialLifetimeDays">Key lifetime, 1-90 days; 30 when omitted.</param>
public sealed record OnboardRequest(AgentRequest Agent, string? Environment = null, int? CredentialLifetimeDays = null);

/// <summary>The result of onboarding.</summary>
/// <param name="Agent">The agent.</param>
/// <param name="Created">Whether this call registered it; <c>false</c> when the external key was already registered.</param>
/// <param name="Credential">The key issued by this call, or <c>null</c> when the identity already holds a usable key.</param>
public sealed record OnboardResponse(AgentResponse Agent, bool Created, IssuedCredentialResponse? Credential);

/// <summary>A newly issued key: the only time the secret is returned.</summary>
/// <param name="Credential">The key's record.</param>
/// <param name="Key">The key. Store it in a secret store; it cannot be retrieved again.</param>
public sealed record IssuedCredentialResponse(GatewayCredentialDto Credential, string Key);
