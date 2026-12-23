using System.Net.Http.Headers;
using Gateway.Core.Errors;
using Gateway.Core.Forwarding;
using Gateway.Core.Pipeline;
using Microsoft.Extensions.Options;
using Platform.Security.Hashing;
using Platform.Policy;

namespace Gateway.Identity.Exchange;

/// <summary>
/// <c>token-exchange</c> (ADR-0002 target): the subject's IdP issues a token whose audience is this server only, scoped to
/// the tool's minimum scope. The backend receives that token in <c>Authorization</c> and the validated agent principal in
/// <see cref="TokenExchangeOptions.ActorHeader"/>; neither original token leaves the gateway. Any failure is a refusal,
/// never a fallback to passthrough.
/// </summary>
/// <param name="options">Exchange options.</param>
/// <param name="httpClients">HTTP client factory (named client for token endpoints).</param>
/// <param name="clock">Time source.</param>
/// <param name="cache">In-process exchanged-token cache.</param>
public sealed class TokenExchangeForwardingStrategy(
    IOptions<TokenExchangeOptions> options,
    IHttpClientFactory httpClients,
    TimeProvider clock,
    ExchangedTokenCache cache) : ICredentialForwardingStrategy
{
    /// <summary>Catalog name of this strategy.</summary>
    public const string StrategyName = CredentialForwardingNames.TokenExchange;

    private readonly IReadOnlyDictionary<string, ITokenExchangeClient> _clients = options.Value.Clients.ToDictionary(
        c => c.SubjectProviderId,
        ITokenExchangeClient (c) => c.Type.Equals(TokenExchangeTypes.EntraOnBehalfOf, StringComparison.OrdinalIgnoreCase)
            ? new EntraOnBehalfOfClient(c, httpClients.CreateClient(GatewayIdentityServiceCollectionExtensions.ExchangeClientName), clock)
            : new Rfc8693TokenExchangeClient(c, httpClients.CreateClient(GatewayIdentityServiceCollectionExtensions.ExchangeClientName), clock),
        StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public string Name => StrategyName;

    /// <inheritdoc />
    public async Task ApplyAsync(HttpRequestMessage request, CatalogServerDto server, ICatalogCapabilityDto? capability, GatewayContext context, CancellationToken cancellationToken)
    {
        var subject = context.Subject ?? throw new InvalidOperationException("Token exchange requires a validated subject.");
        var actor = context.RequiredActor;
        var client = _clients.GetValueOrDefault(subject.ProviderId)
                     ?? throw GatewayRejection.Unavailable(
                         GatewayReasons.CredentialExchangeFailed,
                         $"No token exchange is configured for subject provider '{subject.ProviderId}'.");

        var scope = capability?.RequiredScope;
        var exchangeRequest = new TokenExchangeRequest(context.SubjectToken!, context.ActorToken!, server.TokenAudience, scope);
        var key = Sha256Hex.OfParts(exchangeRequest.SubjectToken, exchangeRequest.ActorToken, exchangeRequest.Audience, exchangeRequest.Scope);

        // The exchange is shared by concurrent callers, so it is not tied to this request's cancellation.
        var token = await cache.GetOrExchangeAsync(
            key, context.RequiredPolicy.AgentId, subject.Expiry, () => client.ExchangeAsync(exchangeRequest, CancellationToken.None));

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        request.Headers.TryAddWithoutValidation(options.Value.ActorHeader, actor.Subject);
    }
}
