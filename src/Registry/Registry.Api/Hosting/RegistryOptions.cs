using Platform.Security.Authentication;
using Registry.Domain.Catalog;

namespace Registry.Api.Hosting;

/// <summary>
/// Registry service settings bound from the <c>Registry</c> section. Defaults are the secure production values.
/// </summary>
public sealed class RegistryOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Registry";

    /// <summary>Apply EF migrations at startup (development/test only; production uses a migration job).</summary>
    public bool ApplyMigrationsOnStartup { get; set; }

    /// <summary>Deprecated (ADR-0011): <c>false</c> turns pipeline-only-config off. Set pipeline-only-config in the registry's controls file instead.</summary>
    public bool RequirePipelineForConfig { get; set; } = true;

    /// <summary>Allow <c>http://</c> MCP server endpoints (local development only). Default off.</summary>
    public bool AllowInsecureEndpoints { get; set; }

    /// <summary>Longest passthrough forwarding exception an approver may grant.</summary>
    public int MaxForwardingExceptionDays { get; set; } = 90;

    /// <summary>
    /// Deprecated (ADR-0011): <c>false</c> turns admin-mfa off. Set admin-mfa in the registry's controls file instead.
    /// </summary>
    public bool RequireMfa { get; set; } = true;

    /// <summary>Accepted <c>amr</c> values; empty means <see cref="AuthenticationMethods.DefaultMfaMethods"/>.</summary>
    public List<string> MfaMethods { get; set; } = [];

    /// <summary>The MFA methods in effect.</summary>
    public IReadOnlyList<string> EffectiveMfaMethods => MfaMethods.Count > 0 ? MfaMethods : AuthenticationMethods.DefaultMfaMethods;

    /// <summary>
    /// Catalog rules derived from these settings.
    /// </summary>
    public CatalogPolicy CatalogPolicy => new(AllowInsecureEndpoints, MaxForwardingExceptionDays);
}
