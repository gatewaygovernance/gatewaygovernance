using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Registry.Api.Application.Catalog;
using Registry.Api.Errors;
using Registry.Api.Mapping;
using Registry.Api.Security;
using Registry.Contracts.AccessContracts;
using Registry.Domain.Agents;
using Registry.Domain.Common;
using Registry.Domain.Compliance;
using Registry.Domain.Contracts;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Endpoints;

/// <summary>
/// Authoring and history of access contracts (<c>/v1/agents/{agentId}/contracts</c>, <c>/v1/contracts/{id}</c>).
/// Workflow transitions live in <see cref="ContractWorkflowEndpoints"/>.
/// </summary>
public static class ContractEndpoints
{
    /// <summary>
    /// Maps the contract authoring endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapContractEndpoints(this RouteGroupBuilder v1)
    {
        var byAgent = v1.MapGroup("/agents/{agentId:guid}/contracts").WithTags("Contracts");
        byAgent.MapGet("/", ListAsync);
        byAgent.MapPost("/", CreateDraftAsync).RequireAuthorization(RegistryPolicies.ConfigWrite);

        var byId = v1.MapGroup("/contracts").WithTags("Contracts");
        byId.MapGet("/pending", PendingAsync);
        byId.MapGet("/{id:guid}", GetAsync);
        byId.MapPut("/{id:guid}", UpdateDraftAsync).RequireAuthorization(RegistryPolicies.ConfigWrite);
        byId.MapGet("/{id:guid}/diff", DiffAsync);
    }

    /// <summary>
    /// Lists every version of an agent's contract, newest first (immutable history).
    /// </summary>
    private static async Task<IResult> ListAsync(Guid agentId, RegistryDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        var contracts = await db.AccessContracts.AsNoTracking()
            .Where(c => c.AgentId == agentId)
            .OrderByDescending(c => c.Version)
            .ToListAsync(cancellationToken);
        var now = clock.GetUtcNow();
        return TypedResults.Ok(contracts.Select(c => c.ToResponse(now)).ToList());
    }

    /// <summary>
    /// Lists the contract versions of every agent that wait for a compliance review or an approval, longest wait first.
    /// </summary>
    private static async Task<IResult> PendingAsync(RegistryDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        var contracts = await db.AccessContracts.AsNoTracking()
            .Where(c => c.Status == Registry.Domain.Contracts.ContractStatus.PendingReview || c.Status == Registry.Domain.Contracts.ContractStatus.Reviewed)
            .OrderBy(c => c.UpdatedAt)
            .ToListAsync(cancellationToken);
        var now = clock.GetUtcNow();
        return TypedResults.Ok(contracts.Select(c => c.ToResponse(now)).ToList());
    }

    /// <summary>
    /// Returns one contract version.
    /// </summary>
    private static async Task<IResult> GetAsync(Guid id, RegistryDbContext db, TimeProvider clock, CancellationToken cancellationToken) =>
        await db.AccessContracts.FindAsync([id], cancellationToken) is { } contract
            ? TypedResults.Ok(contract.ToResponse(clock.GetUtcNow()))
            : ApiProblems.NotFound("contract", id);

    /// <summary>
    /// Creates the next draft version for an agent.
    /// </summary>
    private static async Task<IResult> CreateDraftAsync(
        Guid agentId,
        ContractTermsRequest request,
        ClaimsPrincipal user,
        RegistryDbContext db,
        CatalogLookup catalog,
        ComplianceContext compliance,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId, cancellationToken);
        if (agent is null) return ApiProblems.NotFound("agent", agentId);
        if (agent.LifecycleState == LifecycleState.Retired)
        {
            throw new DomainRuleException("lifecycle.retired", "Contracts cannot be created for a retired agent.");
        }

        var terms = request.ToTerms();
        var nextVersion = (await db.AccessContracts.Where(c => c.AgentId == agentId).MaxAsync(c => (int?)c.Version, cancellationToken) ?? 0) + 1;
        var references = await catalog.ForGrantsAsync(terms.Grants, cancellationToken);
        var contract = AccessContract.Draft(agentId, nextVersion, terms, compliance, references, agent.SensitiveDataCategories, user.RequiredActorId(), clock.GetUtcNow());

        db.AccessContracts.Add(contract);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/v1/contracts/{contract.Id}", contract.ToResponse(clock.GetUtcNow()));
    }

    /// <summary>
    /// Replaces the terms of a draft version.
    /// </summary>
    private static async Task<IResult> UpdateDraftAsync(
        Guid id,
        ContractTermsRequest request,
        ClaimsPrincipal user,
        RegistryDbContext db,
        CatalogLookup catalog,
        ComplianceContext compliance,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (await db.AccessContracts.FindAsync([id], cancellationToken) is not { } contract) return ApiProblems.NotFound("contract", id);

        var categories = await db.Agents.AsNoTracking().Where(a => a.Id == contract.AgentId).Select(a => a.SensitiveDataCategories).FirstAsync(cancellationToken);
        var terms = request.ToTerms();
        var references = await catalog.ForGrantsAsync(terms.Grants, cancellationToken);
        contract.UpdateDraft(terms, compliance, references, categories, user.RequiredActorId(), clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(contract.ToResponse(clock.GetUtcNow()));
    }

    /// <summary>
    /// Compares a version with another version of the same agent's contract.
    /// </summary>
    private static async Task<IResult> DiffAsync(Guid id, Guid against, RegistryDbContext db, CancellationToken cancellationToken)
    {
        var pair = await db.AccessContracts.AsNoTracking().Where(c => c.Id == id || c.Id == against).ToListAsync(cancellationToken);
        if (pair.Count != 2 || pair[0].AgentId != pair[1].AgentId) return ApiProblems.NotFound("contract pair", $"{id}/{against}");

        var ordered = pair.OrderBy(c => c.Version).ToList();
        return TypedResults.Ok(ContractMapper.Diff(ordered[0], ordered[1]));
    }
}
