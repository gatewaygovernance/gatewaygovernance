using System.Net.Http.Headers;
using Gateway.Core;
using Gateway.Core.Controls;
using Gateway.Core.Errors;
using Gateway.Core.Forwarding;
using Gateway.Core.Pipeline;
using Microsoft.Extensions.Options;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Controls.Reporting;
using Platform.Policy;

namespace Gateway.Identity.Forwarding;

/// <summary>
/// <c>passthrough-mtls</c> (ADR-0002 fallback): forwards the validated actor and subject tokens byte-for-byte (MG-03).
/// The tokens carry the gateway's audience, so a server that could replay them to the gateway must be one that accepts
/// them only from the gateway: the strategy refuses every call unless backend-mtls (backend mutual TLS) is enforced and the
/// server is reached over HTTPS, and reports the refusal in the startup controls report.
/// </summary>
/// <param name="options">Gateway options (subject header name).</param>
/// <param name="controls">The gateway's controls (backend-mtls).</param>
public sealed class PassthroughForwardingStrategy(IOptions<GatewayOptions> options, IControls controls) : ICredentialForwardingStrategy, IControlsWarningSource
{
    /// <summary>Catalog name of this strategy.</summary>
    public const string StrategyName = CredentialForwardingNames.PassthroughMtls;

    /// <inheritdoc />
    public string Name => StrategyName;

    /// <inheritdoc />
    public Task ApplyAsync(HttpRequestMessage request, CatalogServerDto server, ICatalogCapabilityDto? capability, GatewayContext context, CancellationToken cancellationToken)
    {
        if (!MutualTlsEnforced || request.RequestUri?.Scheme != Uri.UriSchemeHttps)
        {
            throw GatewayRejection.Unavailable(
                GatewayReasons.CredentialExchangeFailed,
                $"Server '{server.Key}' uses {StrategyName}, which is refused unless backend-mtls (backend mutual TLS) is enforced over HTTPS.");
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.ActorToken);
        request.Headers.TryAddWithoutValidation(options.Value.SubjectTokenHeader, context.SubjectToken);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public IEnumerable<string> Warnings(DateTimeOffset now) => MutualTlsEnforced
        ? []
        : [$"backend-mtls (backend mutual TLS) is not enforced: calls to servers registered for {StrategyName} are refused."];

    /// <summary>Whether the backend client presents the gateway's certificate.</summary>
    private bool MutualTlsEnforced => controls.ModeFor(GatewayControls.BackendMutualTls) == ControlMode.Enforce;
}
