using Gateway.Core;
using Gateway.Core.Controls;
using Gateway.Core.Errors;
using Gateway.Core.JsonRpc;
using Gateway.Core.Pipeline;
using Microsoft.Extensions.Options;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Identity;
using Platform.Identity.Providers;
using Platform.Identity.Replay;

namespace Gateway.Identity;

/// <summary>
/// Identity layer: every request must carry an actor (agent) token in <c>Authorization</c> and a subject (human) token in
/// the subject header. Both are validated by issuers trusted for their role (MG-I03); the raw tokens are kept only for
/// forwarding (MG-03). Both tokens' claims are screened for sensitive data (token-claim-screening, in the mode set for the issuing
/// provider) before tokens that carry replay protection (e.g. SAML assertions) are checked fleet-wide. Findings of
/// controls in audit mode are recorded on the request.
/// </summary>
/// <param name="registry">Identity provider registry.</param>
/// <param name="replayGuard">Replay guard.</param>
/// <param name="claimScreens">Token claim screens.</param>
/// <param name="options">Gateway options.</param>
/// <param name="controls">The gateway's controls.</param>
public sealed class DualTokenStage(
    IdentityProviderRegistry registry,
    TokenReplayGuard replayGuard,
    IEnumerable<ITokenClaimScreen> claimScreens,
    IOptions<GatewayOptions> options,
    IControls controls) : IGatewayStage
{
    private const string BearerPrefix = "Bearer ";

    /// <inheritdoc />
    public int Order => StageOrder.Identity;

    /// <inheritdoc />
    public async Task<JsonRpcResponse?> InvokeAsync(GatewayContext context, GatewayDelegate next)
    {
        var http = context.Http;
        var actorToken = ReadBearer(http.Request.Headers.Authorization.ToString())
                         ?? throw GatewayRejection.Unauthorized(GatewayReasons.ActorTokenMissing, "An agent bearer token is required.");
        var subjectToken = http.Request.Headers[options.Value.SubjectTokenHeader].ToString();
        if (string.IsNullOrWhiteSpace(subjectToken))
        {
            throw GatewayRejection.Unauthorized(GatewayReasons.SubjectTokenMissing, $"A subject token is required in {options.Value.SubjectTokenHeader}.");
        }

        if (string.Equals(actorToken, subjectToken, StringComparison.Ordinal))
        {
            throw GatewayRejection.Unauthorized(GatewayReasons.TokenInvalid, "The actor and subject tokens must be different tokens.");
        }

        try
        {
            var environment = options.Value.Environment;
            var actorTask = registry.ValidateAsync(actorToken, new TokenValidationContext(TokenRole.Actor, environment), http.RequestAborted);
            var subjectTask = registry.ValidateAsync(subjectToken, new TokenValidationContext(TokenRole.Subject, environment), http.RequestAborted);

            context.Actor = await actorTask;
            context.Subject = await subjectTask;
            Screen(context, context.Actor);
            Screen(context, context.Subject);
            foreach (var finding in (context.Actor.AuditFindings ?? []).Concat(context.Subject.AuditFindings ?? [])) ControlAudit.Record(context, finding);
            await replayGuard.EnforceAsync(context.Actor, context.Subject, http.RequestAborted);
        }
        catch (IdentityRejection rejection)
        {
            throw GatewayRejection.From(rejection);
        }

        context.ActorToken = actorToken;
        context.SubjectToken = subjectToken;
        return await next(context);
    }

    /// <summary>
    /// Refuses a token whose claims carry sensitive data, naming the claims but never their values.
    /// </summary>
    private void Screen(GatewayContext context, ValidatedIdentity identity)
    {
        var mode = controls.ModeFor(GatewayControls.TokenClaimScreening, ControlTarget.Provider(identity.ProviderId));
        if (mode == ControlMode.Off) return;

        var claims = claimScreens.SelectMany(s => s.Screen(identity)).Distinct(StringComparer.Ordinal).ToList();
        if (claims.Count == 0) return;
        if (mode == ControlMode.Audit)
        {
            ControlAudit.Record(context, GatewayControls.TokenClaimScreening, GatewayReasons.TokenClaimsSensitive);
            return;
        }

        throw GatewayRejection.Forbidden(
            GatewayReasons.TokenClaimsSensitive,
            $"The {identity.Role.ToString().ToLowerInvariant()} token carries sensitive data in claim(s): {string.Join(", ", claims)}.");
    }

    /// <summary>
    /// Extracts the token from a <c>Bearer</c> authorization header.
    /// </summary>
    private static string? ReadBearer(string header) =>
        header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase) && header.Length > BearerPrefix.Length
            ? header[BearerPrefix.Length..].Trim()
            : null;
}
