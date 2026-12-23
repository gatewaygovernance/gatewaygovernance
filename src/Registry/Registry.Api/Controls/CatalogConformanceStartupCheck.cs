using Registry.Api.Application.Catalog;
using Registry.Infrastructure.Catalog;

namespace Registry.Api.Controls;

/// <summary>
/// Loads the approved-stack policy and the trusted manifest keys at startup, so a missing or invalid file stops the
/// registry instead of silently admitting every server.
/// </summary>
/// <param name="services">Root service provider.</param>
public sealed class CatalogConformanceStartupCheck(IServiceProvider services) : IHostedService
{
    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        services.GetRequiredService<ApprovedStackSource>();
        services.GetRequiredService<ManifestSignatureVerifier>();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
