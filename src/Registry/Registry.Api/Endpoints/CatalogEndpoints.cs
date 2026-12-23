using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Registry.Api.Application.Catalog;
using Registry.Api.Errors;
using Registry.Api.Hosting;
using Registry.Api.Mapping;
using Registry.Api.Security;
using Registry.Contracts.Catalog;
using Registry.Api.Controls;
using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Infrastructure.Persistence;
using DomainCatalog = Registry.Domain.Catalog;

namespace Registry.Api.Endpoints;

/// <summary>
/// MCP server catalog (<c>/v1/catalog/servers</c>, MG-F01, MG-01). Registrations are configuration-owned: in production
/// only the GitOps pipeline may write them. Activation, forwarding exceptions and retirement are approver/admin actions.
/// </summary>
public static class CatalogEndpoints
{
    /// <summary>
    /// Maps the catalog endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapCatalogEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/catalog/servers").WithTags("Catalog");
        group.MapGet("/", ListAsync);
        group.MapGet("/{key}", GetAsync);
        group.MapPut("/{key}", RegisterAsync).RequireAuthorization(RegistryPolicies.ConfigWrite);
        group.MapPost("/{key}/forwarding-exception", GrantExceptionAsync).RequireAuthorization(RegistryPolicies.Approve);
        group.MapPost("/{key}/activate", ActivateAsync).RequireAuthorization(RegistryPolicies.Approve);
        group.MapPost("/{key}/retire", RetireAsync).RequireAuthorization(RegistryPolicies.Administer);
    }

    /// <summary>
    /// Lists servers, optionally filtered by status, data class, sensitive category, SDK, SDK version or scaffold version
    /// (searchable catalog, MS-O04).
    /// </summary>
    private static async Task<IResult> ListAsync(
        RegistryDbContext db,
        ComplianceContext compliance,
        ServerStatus? status,
        string? dataClass,
        string? category,
        string? sdk,
        string? sdkVersion,
        string? scaffoldVersion,
        CancellationToken cancellationToken)
    {
        var servers = await db.McpServers.AsNoTracking().OrderBy(s => s.Key).ToListAsync(cancellationToken);
        var filtered = servers
            .Where(s => status is null || s.Status == EnumMapper.Map<DomainCatalog.ServerStatus>(status))
            .Where(s => sdk is null || s.Stack?.SdkName == sdk)
            .Where(s => sdkVersion is null || s.Stack?.SdkVersion == sdkVersion)
            .Where(s => scaffoldVersion is null || s.Stack?.ScaffoldVersion == scaffoldVersion)
            .Where(s => dataClass is null || s.Capabilities.Any(c => c.DataClasses.Contains(dataClass)))
            .Where(s => category is null || s.Capabilities.Any(c => DomainCatalog.CapabilityRules.SensitiveCategories(c, compliance).Contains(category)));
        return TypedResults.Ok(filtered.Select(s => s.ToResponse(compliance)).ToList());
    }

    /// <summary>
    /// Returns one server.
    /// </summary>
    private static async Task<IResult> GetAsync(string key, RegistryDbContext db, ComplianceContext compliance, CancellationToken cancellationToken) =>
        await FindAsync(db, key, cancellationToken) is { } server
            ? TypedResults.Ok(server.ToResponse(compliance))
            : ApiProblems.NotFound("server", key);

    /// <summary>
    /// Registers a new server (201) or re-registers an existing one (200) after screening tool metadata.
    /// </summary>
    private static async Task<IResult> RegisterAsync(
        string key,
        McpServerRequest request,
        RegistryDbContext db,
        ToolDescriptionScreen screen,
        ToolMetadataControl toolMetadata,
        ManifestSignatureVerifier signatures,
        ComplianceContext compliance,
        IOptions<RegistryOptions> options,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        screen.Screen(request);
        toolMetadata.Check(key, request);
        if (request.InjectedCredential is { } credential && !await db.Persons.AnyAsync(p => p.Id == credential.OwnerId, cancellationToken))
        {
            throw new DomainRuleException("catalog.credential_owner_unknown", $"The injected credential's owner '{credential.OwnerId}' is not registered.");
        }

        var definition = request.ToDefinition();
        var policy = options.Value.CatalogPolicy;

        if (await FindAsync(db, key, cancellationToken) is { } existing)
        {
            existing.Update(definition, compliance, policy, clock.GetUtcNow());
            existing.RecordSignature(await signatures.VerifyAsync(existing), clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            return TypedResults.Ok(existing.ToResponse(compliance));
        }

        var server = DomainCatalog.McpServer.Register(key, definition, compliance, policy, clock.GetUtcNow());
        server.RecordSignature(await signatures.VerifyAsync(server), clock.GetUtcNow());
        db.McpServers.Add(server);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/v1/catalog/servers/{server.Key}", server.ToResponse(compliance));
    }

    /// <summary>
    /// Grants a time-boxed forwarding exception, recording the caller as approver.
    /// </summary>
    private static async Task<IResult> GrantExceptionAsync(
        string key,
        ForwardingExceptionRequest request,
        ClaimsPrincipal user,
        RegistryDbContext db,
        ComplianceContext compliance,
        IOptions<RegistryOptions> options,
        TimeProvider clock,
        CancellationToken cancellationToken) =>
        await MutateAsync(db, key, compliance, cancellationToken, server =>
            server.GrantForwardingException(user.RequiredActorId(), request.Reason, request.ExpiresAt, options.Value.CatalogPolicy, clock.GetUtcNow()));

    /// <summary>
    /// Activates a server once its guards pass.
    /// </summary>
    private static Task<IResult> ActivateAsync(
        string key, RegistryDbContext db, ComplianceContext compliance, StackConformanceControl stack, TimeProvider clock, CancellationToken cancellationToken) =>
        MutateAsync(db, key, compliance, cancellationToken, server =>
        {
            DomainRuleException.ThrowIfAny(stack.Violations(server, clock.GetUtcNow(), recordAudit: true));
            server.Activate(compliance, clock.GetUtcNow());
        });

    /// <summary>
    /// Retires a server.
    /// </summary>
    private static Task<IResult> RetireAsync(string key, RegistryDbContext db, ComplianceContext compliance, TimeProvider clock, CancellationToken cancellationToken) =>
        MutateAsync(db, key, compliance, cancellationToken, server => server.Retire(clock.GetUtcNow()));

    /// <summary>
    /// Loads a server, applies a mutation, saves, and returns the updated server (or 404).
    /// </summary>
    private static async Task<IResult> MutateAsync(
        RegistryDbContext db,
        string key,
        ComplianceContext compliance,
        CancellationToken cancellationToken,
        Action<DomainCatalog.McpServer> mutate)
    {
        if (await FindAsync(db, key, cancellationToken) is not { } server) return ApiProblems.NotFound("server", key);

        mutate(server);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(server.ToResponse(compliance));
    }

    /// <summary>
    /// Loads a tracked server by key.
    /// </summary>
    private static Task<DomainCatalog.McpServer?> FindAsync(RegistryDbContext db, string key, CancellationToken cancellationToken) =>
        db.McpServers.FirstOrDefaultAsync(s => s.Key == key, cancellationToken);
}
