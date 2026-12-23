using Gateway.Core.Errors;
using Gateway.Core.Forwarding;
using Gateway.Core.Pipeline;
using Platform.Policy;

namespace Gateway.Identity.Forwarding;

/// <summary>
/// Selects the forwarding strategy registered for a server in the catalog. An unknown or unavailable strategy is a
/// refusal, never a silent fallback to a weaker one.
/// </summary>
/// <param name="strategies">Registered strategies.</param>
public sealed class CredentialForwarder(IEnumerable<ICredentialForwardingStrategy> strategies)
{
    private readonly IReadOnlyDictionary<string, ICredentialForwardingStrategy> _strategies =
        strategies.ToDictionary(s => s.Name, StringComparer.Ordinal);

    /// <summary>
    /// Attaches credentials for the server's configured strategy.
    /// </summary>
    /// <param name="request">Outbound request.</param>
    /// <param name="server">Target server.</param>
    /// <param name="capability">Capability the request is for, if any.</param>
    /// <param name="context">Gateway request context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task completing when credentials are attached.</returns>
    public Task ApplyAsync(HttpRequestMessage request, CatalogServerDto server, ICatalogCapabilityDto? capability, GatewayContext context, CancellationToken cancellationToken) =>
        _strategies.TryGetValue(server.CredentialForwarding, out var strategy)
            ? strategy.ApplyAsync(request, server, capability, context, cancellationToken)
            : throw GatewayRejection.Unavailable(
                GatewayReasons.CredentialExchangeFailed,
                $"Credential forwarding '{server.CredentialForwarding}' is not available for server '{server.Key}'.");
}
