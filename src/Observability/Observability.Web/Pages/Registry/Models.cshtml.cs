using Microsoft.AspNetCore.Mvc;
using Observability.Web.Api;
using Registry.Contracts.Models;

namespace Observability.Web.Pages.Registry;

/// <summary>
/// The model catalog: which models are approved, for which data, and what their vendors keep.
/// </summary>
/// <param name="registry">The registry.</param>
/// <param name="clock">Clock.</param>
public sealed class ModelsModel(RegistryClient registry, TimeProvider clock) : RegistryPage(registry, clock)
{
    /// <summary>Models.</summary>
    public IReadOnlyList<ModelResponse>? Models { get; private set; }

    /// <summary>Names of vendors by id.</summary>
    public IReadOnlyDictionary<Guid, string> Vendors { get; private set; } = new Dictionary<Guid, string>();

    /// <summary>
    /// Loads the catalog.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The page.</returns>
    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var vendors = Registry.VendorsAsync(cancellationToken);
        var models = await Registry.ModelsAsync(cancellationToken);
        if (!models.Ok) return Failed(models);

        Models = models.Value;
        Vendors = (await OrProblem(vendors))?.ToDictionary(v => v.Id, v => v.Name) ?? [];
        return Page();
    }
}
