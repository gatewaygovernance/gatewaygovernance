using Registry.Contracts.Models;
using Registry.Contracts.Vendors;

namespace Registry.ConfigApplier;

/// <summary>YAML shape of <c>config/models/*.yaml</c> (ADR-0016 decision 5).</summary>
internal sealed class ModelFileDocument
{
    /// <summary>Models in the file.</summary>
    public List<ModelDocument> Models { get; set; } = [];
}

/// <summary>YAML shape of one model.</summary>
internal sealed class ModelDocument
{
    /// <summary>Catalog key.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Vendor name (resolved to the registered vendor).</summary>
    public string Vendor { get; set; } = string.Empty;

    /// <summary>Provider's model id.</summary>
    public string ModelId { get; set; } = string.Empty;

    /// <summary>Approved versions.</summary>
    public List<string> Versions { get; set; } = [];

    /// <summary>Data classes the model may receive.</summary>
    public List<string> DataClasses { get; set; } = [];

    /// <summary>Provider retention in days.</summary>
    public int? RetentionDays { get; set; }

    /// <summary>Training opt-out.</summary>
    public bool TrainingOptOut { get; set; }

    /// <summary>Opt-out evidence link.</summary>
    public string? OptOutEvidence { get; set; }

    /// <summary>Routing status.</summary>
    public string Status { get; set; } = "approved";
}

/// <summary>
/// Applies <c>config/models/*.yaml</c>: each model is upserted by key, with its vendor resolved by name. Models are
/// applied after servers and before contracts.
/// </summary>
/// <param name="client">Registry client.</param>
/// <param name="options">Applier options.</param>
internal sealed class ModelConfigApplier(RegistryClient client, ApplierOptions options)
{
    /// <summary>
    /// Applies every model file.
    /// </summary>
    /// <param name="files">Parsed files by name.</param>
    /// <param name="log">Progress output.</param>
    /// <returns>A task that completes when every model is applied.</returns>
    /// <exception cref="InvalidOperationException">When a key repeats or a vendor is not registered.</exception>
    public async Task ApplyAsync(IReadOnlyList<(string Name, ModelFileDocument Document)> files, TextWriter log)
    {
        var models = files.SelectMany(f => f.Document.Models).ToList();
        foreach (var duplicate in models.GroupBy(m => m.Key).Where(g => g.Count() > 1))
        {
            throw new InvalidOperationException($"Model '{duplicate.Key}' is defined more than once.");
        }

        List<VendorResponse> vendors = options.DryRun || models.Count == 0 ? [] : await client.SendAsync<List<VendorResponse>>(HttpMethod.Get, "/v1/vendors");
        foreach (var model in models)
        {
            if (options.DryRun)
            {
                log.WriteLine($"[plan] apply model '{model.Key}' ({model.Vendor} {model.ModelId}, {model.Status})");
                continue;
            }

            var vendor = vendors.FirstOrDefault(v => string.Equals(v.Name, model.Vendor, StringComparison.OrdinalIgnoreCase))
                         ?? throw new InvalidOperationException($"Vendor '{model.Vendor}' of model '{model.Key}' is not registered.");
            await client.SendAsync<ModelResponse>(HttpMethod.Put, $"/v1/models/{model.Key}", new ModelRequest(
                vendor.Id, model.ModelId, model.Versions, model.DataClasses, model.RetentionDays, model.TrainingOptOut, model.OptOutEvidence, model.Status));
            log.WriteLine($"applied model '{model.Key}'");
        }
    }
}
