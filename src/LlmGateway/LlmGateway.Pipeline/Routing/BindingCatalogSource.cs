using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace LlmGateway.Pipeline.Routing;

/// <summary>
/// The provider bindings in force (LG-F03: routing changes need no restart). Invalid bindings refuse startup; after
/// that, each configuration reload (<c>ConfigReloadInterval</c>) validates the new bindings and swaps them in whole. A
/// reload that does not validate keeps the bindings in force and is logged as an error, so a bad commit cannot take
/// routing down. A reload that finds no bindings at all while some are in force is treated the same way: it is far more
/// likely a file caught mid-write than an intent to stop all model traffic, which is the deny-all switch's job (EP-01).
/// </summary>
public sealed class BindingCatalogSource : IDisposable
{
    private readonly IDisposable? _subscription;
    private BindingCatalog _current;

    /// <summary>
    /// Loads the bindings and follows configuration reloads.
    /// </summary>
    /// <param name="configuration">Application configuration.</param>
    /// <param name="adapters">Adapters the gateway has.</param>
    /// <param name="allowInsecure">Whether <c>http</c> endpoints are accepted.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="InvalidOperationException">When the bindings at startup are invalid.</exception>
    public BindingCatalogSource(IConfiguration configuration, IReadOnlySet<string> adapters, bool allowInsecure, ILogger<BindingCatalogSource> logger)
    {
        _current = new BindingCatalog(BindingCatalog.Read(configuration), adapters, allowInsecure);
        _subscription = ChangeToken.OnChange(configuration.GetReloadToken, () =>
        {
            try
            {
                var reloaded = new BindingCatalog(BindingCatalog.Read(configuration), adapters, allowInsecure);
                if (reloaded.All.Count == 0 && Current.All.Count > 0)
                {
                    logger.LogWarning("Reloaded provider bindings are empty; the previous {Count} binding(s) stay in force.", Current.All.Count);
                    return;
                }

                Volatile.Write(ref _current, reloaded);
                logger.LogInformation("Provider bindings reloaded: {Count} binding(s) in force.", Current.All.Count);
            }
            catch (InvalidOperationException ex)
            {
                logger.LogError(ex, "Reloaded provider bindings are invalid; the previous {Count} binding(s) stay in force.", Current.All.Count);
            }
        });
    }

    /// <summary>
    /// A source that never changes.
    /// </summary>
    /// <param name="catalog">Bindings.</param>
    private BindingCatalogSource(BindingCatalog catalog) => _current = catalog;

    /// <summary>The bindings in force.</summary>
    public BindingCatalog Current => Volatile.Read(ref _current);

    /// <summary>
    /// A source with fixed bindings (tests and tools).
    /// </summary>
    /// <param name="catalog">Bindings.</param>
    /// <returns>The source.</returns>
    public static BindingCatalogSource Fixed(BindingCatalog catalog) => new(catalog);

    /// <inheritdoc />
    public void Dispose() => _subscription?.Dispose();
}
