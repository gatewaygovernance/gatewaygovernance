using System.Security.Claims;

namespace Registry.Api.Security;

/// <summary>
/// App roles issued by the identity provider (Entra app roles / Keycloak realm roles) in the <c>roles</c> claim.
/// </summary>
public static class RegistryRoles
{
    /// <summary>Read-only access to registry data.</summary>
    public const string Reader = "Registry.Reader";

    /// <summary>Create and edit registrations, assessments and imports.</summary>
    public const string Editor = "Registry.Editor";

    /// <summary>Approve assessments, attest identities and change lifecycle state.</summary>
    public const string Approver = "Registry.Approver";

    /// <summary>Administrative actions: retirement, audit access.</summary>
    public const string Admin = "Registry.Admin";

    /// <summary>Compliance review of access contracts (RG-F03).</summary>
    public const string ComplianceReviewer = "Registry.ComplianceReviewer";

    /// <summary>The GitOps pipeline principal: the only writer of configuration-owned entities in production (pipeline-only-config).</summary>
    public const string Pipeline = "Registry.Pipeline";

    /// <summary>Gateway service principals reading effective policies and the catalog.</summary>
    public const string Gateway = "Registry.Gateway";

    /// <summary>Agent workload identities reading their own contract terms (ADR-0021); never another agent's.</summary>
    public const string Agent = "Registry.Agent";

    /// <summary>Confirms the data and action axes of five-axis risk assessments (ADR-0012 decision 5).</summary>
    public const string SecurityReviewer = "Registry.SecurityReviewer";

    /// <summary>Manages agent identities: suspends, resumes and disables them, and confirms credential revocations (ADR-0012 decision 9).</summary>
    public const string IdentityAdmin = "Registry.IdentityAdmin";

    /// <summary>Reassigns agent sponsors, e.g. after a sponsor leaves (ADR-0012 decision 9).</summary>
    public const string SponsorAssigner = "Registry.SponsorAssigner";

    /// <summary>Owns detection content (WP7); reads the registry.</summary>
    public const string DetectionOwner = "Registry.DetectionOwner";

    /// <summary>The directory's audit-log forwarder, which may only report directory events (HI-03).</summary>
    public const string DirectoryWebhook = "Registry.DirectoryWebhook";

    /// <summary>Roles held by people; their holders must prove MFA for changes (admin-mfa).</summary>
    public static IReadOnlyList<string> PersonRoles { get; } = [Reader, Editor, Approver, Admin, ComplianceReviewer, SecurityReviewer, IdentityAdmin, SponsorAssigner, DetectionOwner];

    /// <summary>Roles held by workload identities (pipeline, gateways).</summary>
    public static IReadOnlyList<string> ServiceRoles { get; } = [Pipeline, Gateway];

    /// <summary>
    /// Returns whether the principal is a service principal: it holds a service role and no role meant for people.
    /// </summary>
    /// <param name="user">Authenticated principal.</param>
    /// <returns><c>true</c> for a pure service principal.</returns>
    public static bool IsServiceOnly(ClaimsPrincipal user) =>
        ServiceRoles.Any(user.IsInRole) && !PersonRoles.Any(user.IsInRole);
}
