using Microsoft.Extensions.Configuration;

namespace LlmGateway.Pipeline.Routing;

/// <summary>
/// The validated provider bindings, indexed by model and version. Bindings of the same model version are failover
/// targets in file order (ADR-0017 decision 5). Invalid bindings refuse startup.
/// </summary>
public sealed class BindingCatalog
{
    /// <summary>Configuration section holding the bindings list.</summary>
    public const string SectionName = "Bindings";

    private readonly IReadOnlyDictionary<string, IReadOnlyList<ProviderBinding>> _byModel;

    /// <summary>
    /// Validates and indexes the bindings.
    /// </summary>
    /// <param name="bindings">Bindings, in file order.</param>
    /// <param name="adapters">Adapters the gateway has.</param>
    /// <param name="allowInsecure">Whether <c>http</c> endpoints are accepted.</param>
    /// <exception cref="InvalidOperationException">When any binding is invalid or duplicated.</exception>
    public BindingCatalog(IReadOnlyList<ProviderBinding> bindings, IReadOnlySet<string> adapters, bool allowInsecure)
    {
        var problems = bindings.SelectMany((b, i) => b.Problems($"{SectionName}:{i}", adapters, allowInsecure)).ToList();
        problems.AddRange(bindings
            .GroupBy(b => (b.Model, b.Version, Region: b.Region ?? string.Empty))
            .Where(g => g.Count() > 1)
            .Select(g => $"{SectionName}: model '{g.Key.Model}' version '{g.Key.Version}' is bound more than once in region '{g.Key.Region}'."));
        if (problems.Count > 0) throw new InvalidOperationException("Invalid provider bindings: " + string.Join(" ", problems));

        All = bindings;
        _byModel = bindings.GroupBy(b => b.Model, StringComparer.Ordinal).ToDictionary(g => g.Key, g => (IReadOnlyList<ProviderBinding>)g.ToList(), StringComparer.Ordinal);
    }

    /// <summary>Every binding.</summary>
    public IReadOnlyList<ProviderBinding> All { get; }

    /// <summary>
    /// Reads the bindings from configuration.
    /// </summary>
    /// <param name="configuration">Application configuration.</param>
    /// <returns>The bindings in file order.</returns>
    public static IReadOnlyList<ProviderBinding> Read(IConfiguration configuration) =>
        configuration.GetSection(SectionName).Get<List<ProviderBinding>>() ?? [];

    /// <summary>
    /// Returns the bindings of a model, in failover order.
    /// </summary>
    /// <param name="model">Catalog key.</param>
    /// <returns>Bindings; empty when the model is unbound.</returns>
    public IReadOnlyList<ProviderBinding> For(string model) => _byModel.GetValueOrDefault(model) ?? [];
}
