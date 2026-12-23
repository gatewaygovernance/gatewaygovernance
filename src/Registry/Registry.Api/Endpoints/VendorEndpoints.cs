using Microsoft.EntityFrameworkCore;
using Registry.Api.Errors;
using Registry.Api.Mapping;
using Registry.Api.Security;
using Registry.Contracts.Vendors;
using Registry.Domain.Compliance;
using Registry.Domain.Vendors;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Endpoints;

/// <summary>
/// Endpoints for vendors and their agreements (<c>/v1/vendors</c>): the vendor-agreement inventory that regulated data
/// categories depend on (BAA under HIPAA, AOC under PCI DSS, and so on).
/// </summary>
public static class VendorEndpoints
{
    /// <summary>
    /// Maps the vendor endpoints.
    /// </summary>
    /// <param name="v1">The <c>/v1</c> group.</param>
    public static void MapVendorEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/vendors").WithTags("Vendors");
        group.MapGet("/", ListAsync);
        group.MapGet("/{id:guid}", GetAsync);
        group.MapPost("/", CreateAsync).RequireAuthorization(RegistryPolicies.Write);
        group.MapPut("/{id:guid}", RenameAsync).RequireAuthorization(RegistryPolicies.Write);
        group.MapPut("/{id:guid}/agreements", UpsertAgreementAsync).RequireAuthorization(RegistryPolicies.Write);
    }

    /// <summary>
    /// Lists all vendors with their agreements.
    /// </summary>
    private static async Task<IResult> ListAsync(RegistryDbContext db, CancellationToken cancellationToken)
    {
        var vendors = await db.Vendors.AsNoTracking().OrderBy(v => v.Name).ToListAsync(cancellationToken);
        return TypedResults.Ok(vendors.Select(v => v.ToResponse()).ToList());
    }

    /// <summary>
    /// Returns one vendor.
    /// </summary>
    private static async Task<IResult> GetAsync(Guid id, RegistryDbContext db, CancellationToken cancellationToken) =>
        await FindAsync(db, id, cancellationToken) is { } vendor
            ? TypedResults.Ok(vendor.ToResponse())
            : ApiProblems.NotFound("vendor", id);

    /// <summary>
    /// Creates a vendor.
    /// </summary>
    private static async Task<IResult> CreateAsync(
        VendorRequest request,
        RegistryDbContext db,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var vendor = new Vendor(request.Name, clock.GetUtcNow());
        db.Vendors.Add(vendor);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Created($"/v1/vendors/{vendor.Id}", vendor.ToResponse());
    }

    /// <summary>
    /// Renames a vendor.
    /// </summary>
    private static async Task<IResult> RenameAsync(
        Guid id,
        VendorRequest request,
        RegistryDbContext db,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (await FindAsync(db, id, cancellationToken) is not { } vendor) return ApiProblems.NotFound("vendor", id);

        vendor.Rename(request.Name, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(vendor.ToResponse());
    }

    /// <summary>
    /// Adds an agreement, or updates the one with the same type and effective date.
    /// </summary>
    private static async Task<IResult> UpsertAgreementAsync(
        Guid id,
        VendorAgreementDto request,
        RegistryDbContext db,
        ComplianceContext compliance,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (await FindAsync(db, id, cancellationToken) is not { } vendor) return ApiProblems.NotFound("vendor", id);

        vendor.UpsertAgreement(request.ToTerms(), compliance, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(vendor.ToResponse());
    }

    /// <summary>
    /// Loads a tracked vendor with its agreements.
    /// </summary>
    private static Task<Vendor?> FindAsync(RegistryDbContext db, Guid id, CancellationToken cancellationToken) =>
        db.Vendors.FirstOrDefaultAsync(v => v.Id == id, cancellationToken);
}
