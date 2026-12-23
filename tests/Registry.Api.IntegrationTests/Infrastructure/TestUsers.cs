using System.Net.Http.Headers;
using Registry.Api.Security;

namespace Registry.Api.IntegrationTests.Infrastructure;

/// <summary>
/// A test caller: subject id plus roles.
/// </summary>
/// <param name="Subject">Token subject.</param>
/// <param name="Roles">Roles held.</param>
public sealed record TestUser(string Subject, params string[] Roles)
{
    /// <summary>Authentication methods (<c>amr</c>) on the token; <c>null</c> means password plus MFA.</summary>
    public string[]? AuthenticationMethods { get; init; }

    /// <summary>
    /// Adds the headers <see cref="TestAuthHandler"/> turns into this user's claims.
    /// </summary>
    /// <param name="headers">Request headers of a client.</param>
    public void Authenticate(HttpRequestHeaders headers)
    {
        headers.Add(TestAuthHandler.UserHeader, Subject);
        headers.Add(TestAuthHandler.RolesHeader, string.Join(',', Roles));
        if (AuthenticationMethods is not null) headers.Add(TestAuthHandler.AmrHeader, string.Join(',', AuthenticationMethods));
    }
}

/// <summary>
/// Standard test personas with distinct identities so separation-of-duties rules can be exercised.
/// </summary>
public static class TestUsers
{
    /// <summary>Read-only user.</summary>
    public static TestUser Reader { get; } = new("reader-1", RegistryRoles.Reader);

    /// <summary>Editor (registrations, assessments, imports).</summary>
    public static TestUser Editor { get; } = new("editor-1", RegistryRoles.Editor);

    /// <summary>Approver who is also the privacy officer.</summary>
    public static TestUser PrivacyApprover { get; } = new("approver-privacy", RegistryRoles.Approver, "PrivacyOfficer");

    /// <summary>Approver who is also the security officer.</summary>
    public static TestUser SecurityApprover { get; } = new("approver-security", RegistryRoles.Approver, "SecurityOfficer");

    /// <summary>Plain approver.</summary>
    public static TestUser Approver { get; } = new("approver-1", RegistryRoles.Approver);

    /// <summary>Administrator.</summary>
    public static TestUser Admin { get; } = new("admin-1", RegistryRoles.Admin);

    /// <summary>GitOps pipeline principal (sole writer of catalog registrations and contracts).</summary>
    public static TestUser Pipeline { get; } = new("pipeline-1", RegistryRoles.Pipeline);

    /// <summary>Compliance reviewer.</summary>
    public static TestUser ComplianceReviewer { get; } = new("compliance-1", RegistryRoles.ComplianceReviewer);

    /// <summary>Editor who signed in with a password only (no MFA).</summary>
    public static TestUser EditorWithoutMfa { get; } = new("editor-no-mfa", RegistryRoles.Editor) { AuthenticationMethods = ["pwd"] };

    /// <summary>Gateway service principal.</summary>
    public static TestUser Gateway { get; } = new("mcp-gateway", RegistryRoles.Gateway);

    /// <summary>Security reviewer (confirms risk assessment data and action axes).</summary>
    public static TestUser SecurityReviewer { get; } = new("security-reviewer-1", RegistryRoles.SecurityReviewer);

    /// <summary>Identity administrator (identity states, credential revocation confirmations).</summary>
    public static TestUser IdentityAdmin { get; } = new("identity-admin-1", RegistryRoles.IdentityAdmin);

    /// <summary>Sponsor assigner.</summary>
    public static TestUser SponsorAssigner { get; } = new("sponsor-assigner-1", RegistryRoles.SponsorAssigner);

    /// <summary>
    /// Approvers seeded with a person record carrying their subject, because approver separation of duties refuses a
    /// caller without one.
    /// </summary>
    public static IReadOnlyList<TestUser> WithPersonRecords { get; } = [Approver, PrivacyApprover, SecurityApprover];
}
