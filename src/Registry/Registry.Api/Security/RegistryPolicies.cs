namespace Registry.Api.Security;

/// <summary>
/// Authorization policy names applied to endpoint groups. Every policy except <see cref="Read"/> and
/// <see cref="Gateway"/> also requires people to have authenticated with MFA (admin-mfa).
/// </summary>
public static class RegistryPolicies
{
    /// <summary>Any registry role.</summary>
    public const string Read = "registry.read";

    /// <summary>Editor or admin.</summary>
    public const string Write = "registry.write";

    /// <summary>Approver only (admins cannot approve, preserving separation of duties).</summary>
    public const string Approve = "registry.approve";

    /// <summary>Admin only.</summary>
    public const string Administer = "registry.admin";

    /// <summary>Compliance reviewers only.</summary>
    public const string Review = "registry.review";

    /// <summary>Writers of configuration-owned entities (catalog, contracts): the pipeline, or editors when allowed.</summary>
    public const string ConfigWrite = "registry.config-write";

    /// <summary>Gateway service principals only.</summary>
    public const string Gateway = "registry.gateway";

    /// <summary>Agent workload identities reading their own terms only.</summary>
    public const string AgentSelf = "registry.agent-self";

    /// <summary>Reading the gateway invocation audit: administrators and compliance reviewers.</summary>
    public const string AuditRead = "registry.audit-read";

    /// <summary>Confirm the data and action axes of a risk assessment (security reviewers, with MFA).</summary>
    public const string SecurityReview = "registry.security-review";

    /// <summary>Change identity states and confirm credential revocations (identity administrators, with MFA).</summary>
    public const string IdentityAdmin = "registry.identity-admin";

    /// <summary>Reassign sponsors (sponsor assigners, with MFA).</summary>
    public const string SponsorAssign = "registry.sponsor-assign";

    /// <summary>Record that a person left: the pipeline (HR or directory adapters) or identity administrators with MFA.</summary>
    public const string PeopleSync = "registry.people-sync";

    /// <summary>Create and edit person records: writers and people synchronisation; only the latter may set a sign-in identity or status.</summary>
    public const string PeopleWrite = "registry.people-write";

    /// <summary>Report directory audit events (directory webhook or pipeline).</summary>
    public const string DirectoryEvents = "registry.directory-events";
}
