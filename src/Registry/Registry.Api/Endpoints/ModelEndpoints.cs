using Microsoft.EntityFrameworkCore;
using Platform.Policy;
using Registry.Api.Application.Lifecycle;
using Registry.Api.Errors;
using Registry.Api.Security;
using Registry.Contracts.Models;
using Registry.Domain.Agents;
using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Domain.Contracts;
using Registry.Domain.Models;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Endpoints;

/// <summary>
/// The model catalog (<c>/v1/models</c>, ADR-0016 decision 5) and the routing allowlist for the LLM gateway. Models
/// are owned configuration, written through the pipeline (pipeline-only-config).
/// </summary>
public static class ModelEndpoints
{
    /// <summary>
    /// Maps the catalog endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapModelEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/models").WithTags("Models");
        group.MapGet("/", ListAsync);
        group.MapGet("/{key}", GetAsync);
        group.MapPut("/{key}", PutAsync).RequireAuthorization(RegistryPolicies.ConfigWrite);
    }

    /// <summary>
    /// Maps the allowlist on the gateway group.
    /// </summary>
    /// <param name="gateway">The <c>/v1/gateway</c> group.</param>
    public static void MapModelAllowlist(this RouteGroupBuilder gateway) =>
        gateway.MapGet("/models/allowlist/{principalId}", AllowlistAsync);

    /// <summary>
    /// Lists models.
    /// </summary>
    private static async Task<IResult> ListAsync(RegistryDbContext db, CancellationToken cancellationToken) =>
        TypedResults.Ok((await db.Models.AsNoTracking().OrderBy(m => m.Key).ToListAsync(cancellationToken)).Select(ToResponse).ToList());

    /// <summary>
    /// Returns one model.
    /// </summary>
    private static async Task<IResult> GetAsync(string key, RegistryDbContext db, CancellationToken cancellationToken) =>
        await db.Models.AsNoTracking().FirstOrDefaultAsync(m => m.Key == key, cancellationToken) is { } model ? TypedResults.Ok(ToResponse(model)) : ApiProblems.NotFound("model", key);

    /// <summary>
    /// Creates or replaces a model; its vendor must hold the agreements its data classes require.
    /// </summary>
    private static async Task<IResult> PutAsync(string key, ModelRequest request, RegistryDbContext db, ComplianceContext compliance, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (await db.Vendors.FirstOrDefaultAsync(v => v.Id == request.VendorId, cancellationToken) is not { } vendor)
        {
            throw new DomainRuleException("model.vendor_not_found", $"Vendor '{request.VendorId}' does not exist.");
        }

        var definition = new AiModelDefinition(
            request.VendorId, request.ModelId, request.Versions ?? [], request.DataClasses ?? [], request.RetentionDays, request.TrainingOptOut, request.OptOutEvidence,
            EnumText.Parse<ModelStatus>(request.Status, "status"));
        var now = clock.GetUtcNow();
        if (await db.Models.FirstOrDefaultAsync(m => m.Key == key, cancellationToken) is { } existing)
        {
            existing.Update(definition, vendor, compliance, now);
            await db.SaveChangesAsync(cancellationToken);
            return TypedResults.Ok(ToResponse(existing));
        }

        var model = AiModel.Create(key, definition, vendor, compliance, now);
        db.Models.Add(model);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/v1/models/{model.Key}", ToResponse(model));
    }

    /// <summary>
    /// The models an identity may route to: approved, declared by its agent, covering every data class the agent's
    /// enforceable grants reach, and with the vendor's agreements still in force. A non-active agent or identity gets
    /// none.
    /// </summary>
    private static async Task<IResult> AllowlistAsync(
        string principalId, RegistryDbContext db, AgentGrantsQuery grants, ComplianceContext compliance, TimeProvider clock, CancellationToken cancellationToken)
    {
        var agent = await db.Agents.AsNoTracking().SingleByPrincipalAsync(principalId, cancellationToken);
        if (agent is null) return ApiProblems.NotFound("agent principal", principalId);
        var identity = agent.Environments.First(e => e.IdentityPrincipalId == principalId);
        if (agent.LifecycleState != LifecycleState.Active || identity.State != IdentityState.Active) return TypedResults.Ok(new ModelAllowlist(principalId, []));

        var now = clock.GetUtcNow();
        var reached = (await db.AccessContracts.AsNoTracking().Where(c => c.AgentId == agent.Id && c.Status == ContractStatus.Approved).ToListAsync(cancellationToken))
            .Where(c => c.IsEnforceableAt(now))
            .MaxBy(c => c.Version)?.Grants.SelectMany(g => g.DataClasses).ToHashSet(StringComparer.Ordinal) ?? [];
        var declared = agent.ModelsUsed.Select(m => (m.VendorId, m.ModelId)).ToHashSet();
        var vendorIds = declared.Select(d => d.VendorId).ToList();
        var vendors = await db.Vendors.AsNoTracking().Where(v => vendorIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, cancellationToken);
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        var allowed = (await db.Models.AsNoTracking().Where(m => m.Status == ModelStatus.Approved).ToListAsync(cancellationToken))
            .Where(m => declared.Contains((m.VendorId, m.ModelId)) && reached.IsSubsetOf(m.DataClasses))
            .Where(m => vendors.TryGetValue(m.VendorId, out var vendor) && m.AgreementGaps(vendor, compliance, today).Count == 0)
            .OrderBy(m => m.Key)
            .Select(m => new AllowedModel(m.Key, m.ModelId, m.Versions, m.RetentionDays, m.DataClasses))
            .ToList();
        return TypedResults.Ok(new ModelAllowlist(principalId, allowed));
    }

    /// <summary>
    /// Maps a model to its response.
    /// </summary>
    private static ModelResponse ToResponse(AiModel m) => new(
        m.Key, m.VendorId, m.ModelId, m.Versions, m.DataClasses, m.RetentionDays, m.TrainingOptOut, m.OptOutEvidence, m.Status.ToString().ToLowerInvariant(), m.UpdatedAt);
}
