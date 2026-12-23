using Gateway.Core.Pipeline;
using Platform.Policy;

namespace Gateway.Core.Forwarding;

/// <summary>
/// Attaches caller credentials to a request bound for a backend MCP server (ADR-0002). The gateway never mints tokens:
/// strategies either forward the validated tokens unchanged or obtain an audience-bound token from the subject's IdP.
/// </summary>
public interface ICredentialForwardingStrategy
{
    /// <summary>
    /// Strategy name as used in the catalog (<c>passthrough-mtls</c>, <c>token-exchange</c>).
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Adds credentials to the outbound request.
    /// </summary>
    /// <param name="request">Outbound request.</param>
    /// <param name="server">Target server.</param>
    /// <param name="capability">Tool, prompt or resource the request is for (its minimum exchange scope applies), or <c>null</c>.</param>
    /// <param name="context">Gateway request context holding the validated tokens.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task completing when credentials are attached.</returns>
    /// <exception cref="Errors.GatewayRejection">When credentials cannot be produced (fail closed).</exception>
    Task ApplyAsync(HttpRequestMessage request, CatalogServerDto server, ICatalogCapabilityDto? capability, GatewayContext context, CancellationToken cancellationToken);
}
