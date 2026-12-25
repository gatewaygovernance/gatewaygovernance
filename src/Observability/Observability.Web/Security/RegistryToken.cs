using System.Globalization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Observability.Web.Hosting;

namespace Observability.Web.Security;

/// <summary>
/// Gets the user's registry token at sign-in. An access token is for one API, so the sign-in's refresh token is redeemed
/// once for a token with the registry's audience and then dropped: the session holds two short-lived access tokens and
/// nothing that can renew them.
/// </summary>
public static partial class RegistryToken
{
    /// <summary>Name of the saved registry token.</summary>
    public const string Name = "registry_token";

    /// <summary>
    /// Completes a sign-in: adds the registry token to the session and drops the refresh token. When the identity
    /// provider refuses, the user still signs in, without the registry pages' data.
    /// </summary>
    /// <param name="context">Completed sign-in.</param>
    /// <param name="ui">UI settings.</param>
    /// <returns>A task.</returns>
    public static async Task AddAsync(TicketReceivedContext context, UiOptions ui)
    {
        var oidc = (OpenIdConnectOptions)context.Options;
        var services = context.HttpContext.RequestServices;
        var configuration = await oidc.ConfigurationManager!.GetConfigurationAsync(context.HttpContext.RequestAborted);
        await ExchangeAsync(
            context.Properties!, new Uri(configuration.TokenEndpoint), oidc.ClientSecret, oidc.Backchannel, ui, services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(RegistryToken)), context.HttpContext.RequestAborted);
    }

    /// <summary>
    /// Redeems the saved refresh token for a registry token. The session then ends with whichever token expires first.
    /// </summary>
    /// <param name="properties">Session properties with the saved tokens.</param>
    /// <param name="tokenEndpoint">The identity provider's token endpoint.</param>
    /// <param name="clientSecret">Client secret, or <c>null</c> with a client assertion.</param>
    /// <param name="backchannel">Client for the identity provider.</param>
    /// <param name="ui">UI settings.</param>
    /// <param name="clock">Clock.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public static async Task ExchangeAsync(
        AuthenticationProperties properties, Uri tokenEndpoint, string? clientSecret, HttpClient backchannel, UiOptions ui, TimeProvider clock, ILogger logger,
        CancellationToken cancellationToken)
    {
        var tokens = properties.GetTokens().ToDictionary(t => t.Name, t => t.Value);
        if (tokens.Remove("refresh_token", out var refresh))
        {
            var granted = await RedeemAsync(refresh, tokenEndpoint, clientSecret, backchannel, ui, logger, cancellationToken);
            if (granted is { AccessToken.Length: > 0 })
            {
                tokens[Name] = granted.AccessToken;
                tokens["expires_at"] = Earliest(tokens.GetValueOrDefault("expires_at"), granted.ExpiresIn, clock);
            }
        }
        else
        {
            LogNoRefreshToken(logger);
        }

        properties.StoreTokens(tokens.Select(t => new AuthenticationToken { Name = t.Key, Value = t.Value }));
    }

    /// <summary>
    /// The token response, or <c>null</c> when the identity provider refuses or cannot be reached.
    /// </summary>
    private static async Task<OpenIdConnectMessage?> RedeemAsync(
        string refreshToken, Uri tokenEndpoint, string? clientSecret, HttpClient backchannel, UiOptions ui, ILogger logger, CancellationToken cancellationToken)
    {
        var request = new OpenIdConnectMessage { GrantType = "refresh_token", RefreshToken = refreshToken, ClientId = ui.ClientId, ClientSecret = clientSecret, Scope = ui.RegistryScope };
        ClientCredentials.AddAssertion(request, ui);
        try
        {
            using var response = await backchannel.PostAsync(tokenEndpoint, new FormUrlEncodedContent(request.Parameters), cancellationToken);
            if (response.IsSuccessStatusCode) return new OpenIdConnectMessage(await response.Content.ReadAsStringAsync(cancellationToken));
            LogRefused(logger, (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            LogUnreachable(logger, ex);
        }

        return null;
    }

    /// <summary>
    /// The earlier of the session's expiry and the new token's. An unreadable lifetime ends the session at once.
    /// </summary>
    private static string Earliest(string? expiresAt, string? expiresIn, TimeProvider clock)
    {
        var granted = clock.GetUtcNow().AddSeconds(int.TryParse(expiresIn, CultureInfo.InvariantCulture, out var seconds) ? seconds : 0);
        var session = DateTimeOffset.TryParse(expiresAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : granted;
        return (session < granted ? session : granted).ToString("o", CultureInfo.InvariantCulture);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sign-in returned no refresh token, so the session has no registry token.")]
    private static partial void LogNoRefreshToken(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The identity provider refused a registry token with status {Status}.")]
    private static partial void LogRefused(ILogger logger, int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The identity provider could not be reached for a registry token.")]
    private static partial void LogUnreachable(ILogger logger, Exception exception);
}
