using LlmGateway.Pipeline.Controls;
using LlmGateway.Pipeline.Credentials;
using LlmGateway.Pipeline.Errors;
using Microsoft.Extensions.Options;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Guardrail.Claims;
using Platform.Guardrail.Detectors;
using Platform.Identity;
using Platform.Identity.Providers;
using Platform.Identity.Replay;

namespace LlmGateway.Pipeline.Stages;

/// <summary>
/// Authenticates the agent credential (ADR-0017 decision 4): a virtual key, checked by introspection, or a workload
/// token from the agent's identity provider, validated by the shared providers (signature, issuer, audience, expiry,
/// required scopes). An optional subject token names the person the agent acts for; without one the call runs as the
/// <c>system</c> persona. Token claims are screened for sensitive data (token-claim-screening), and replayable subject tokens are
/// checked fleet-wide.
/// </summary>
public sealed class IdentityStage : ILlmStage
{
    private const string BearerPrefix = "Bearer ";
    private const string KeyProvider = "registry";

    private readonly IVirtualKeyValidator _keys;
    private readonly IdentityProviderRegistry _providers;
    private readonly TokenReplayGuard _replayGuard;
    private readonly IControls _controls;
    private readonly LlmGatewayOptions _options;
    private readonly TokenClaimScanner _claims;

    /// <summary>
    /// Creates the stage.
    /// </summary>
    /// <param name="keys">Virtual key validator.</param>
    /// <param name="providers">Identity providers.</param>
    /// <param name="replayGuard">Replay guard.</param>
    /// <param name="controls">The gateway's controls.</param>
    /// <param name="catalog">Detector packs (token-claim-screening).</param>
    /// <param name="options">Gateway options.</param>
    /// <exception cref="InvalidOperationException">When token-claim-screening names an unknown pack.</exception>
    public IdentityStage(
        IVirtualKeyValidator keys,
        IdentityProviderRegistry providers,
        TokenReplayGuard replayGuard,
        IControls controls,
        DetectorCatalog catalog,
        IOptions<LlmGatewayOptions> options)
    {
        _keys = keys;
        _providers = providers;
        _replayGuard = replayGuard;
        _controls = controls;
        _options = options.Value;
        var settings = controls.SettingsFor<TokenClaimSettings>(LlmControls.TokenClaimScreening) ?? new TokenClaimSettings();
        _claims = new TokenClaimScanner(
            settings.EffectivePacks.Select(p => catalog.Find(p) ?? throw new InvalidOperationException($"token-claim-screening settings name unknown detector pack '{p}'.")).ToList(),
            settings.EffectiveIgnoredFindings);
    }

    /// <inheritdoc />
    public int Order => StageOrder.Identity;

    /// <inheritdoc />
    public async Task InvokeAsync(LlmContext context, LlmDelegate next)
    {
        var http = context.Http;
        var bearer = ReadBearer(http.Request.Headers.Authorization.ToString())
                     ?? throw LlmRejection.Unauthorized(LlmReasons.CredentialMissing, "An agent credential is required in Authorization (Bearer).");
        var subjectToken = http.Request.Headers[_options.SubjectTokenHeader].ToString();
        if (string.Equals(bearer, subjectToken, StringComparison.Ordinal))
        {
            throw LlmRejection.Unauthorized(LlmReasons.TokenInvalid, "The agent credential and the subject token must be different.");
        }

        try
        {
            var (caller, actor) = VirtualKey.Is(bearer)
                ? await KeyCallerAsync(context, bearer, http.RequestAborted)
                : await WorkloadCallerAsync(context, bearer, http.RequestAborted);

            if (!string.IsNullOrWhiteSpace(subjectToken))
            {
                var subject = await _providers.ValidateAsync(subjectToken, new TokenValidationContext(TokenRole.Subject, _options.Environment), http.RequestAborted);
                Screen(context, subject);
                await _replayGuard.EnforceAsync(actor, subject, http.RequestAborted);
                caller = caller with { Subject = subject };
            }

            context.Caller = caller;
        }
        catch (IdentityRejection rejection)
        {
            throw LlmRejection.From(rejection);
        }

        await next(context);
    }

    /// <summary>
    /// Authenticates a virtual key. The key itself is never kept; audit records its fingerprint.
    /// </summary>
    private async Task<(LlmCaller, ValidatedIdentity)> KeyCallerAsync(LlmContext context, string key, CancellationToken cancellationToken)
    {
        context.PresentedCredential = VirtualKey.Fingerprint(key);
        Platform.Policy.CredentialIntrospection result;
        try
        {
            result = await _keys.IntrospectAsync(key, cancellationToken);
        }
        catch (CredentialUnavailableException)
        {
            throw LlmRejection.Unavailable(LlmReasons.CredentialUnavailable, "Virtual keys cannot be checked right now.");
        }

        if (!result.Active || result.PrincipalId is not { Length: > 0 } principal)
        {
            throw LlmRejection.Unauthorized(LlmReasons.CredentialInvalid, "The virtual key is not valid.");
        }

        if (result.Environment is { } environment && !string.Equals(environment, _options.Environment, StringComparison.OrdinalIgnoreCase))
        {
            throw LlmRejection.Forbidden(LlmReasons.EnvironmentMismatch, "The virtual key was issued for a different environment.");
        }

        var identity = new ValidatedIdentity(KeyProvider, TokenRole.Actor, principal, KeyProvider, new Dictionary<string, object>(), result.ExpiresAt ?? DateTimeOffset.MaxValue, null);
        return (new LlmCaller(CredentialKinds.VirtualKey, principal, KeyProvider, VirtualKey.Fingerprint(key), result.AgentId), identity);
    }

    /// <summary>
    /// Authenticates a workload token with the providers trusted for agents.
    /// </summary>
    private async Task<(LlmCaller, ValidatedIdentity)> WorkloadCallerAsync(LlmContext context, string token, CancellationToken cancellationToken)
    {
        var actor = await _providers.ValidateAsync(token, new TokenValidationContext(TokenRole.Actor, _options.Environment), cancellationToken);
        Screen(context, actor);
        return (new LlmCaller(CredentialKinds.Workload, actor.Subject, actor.ProviderId), actor);
    }

    /// <summary>
    /// Records audit-mode findings from validation, and refuses a token whose claims carry sensitive data (token-claim-screening),
    /// naming the claims but never their values.
    /// </summary>
    private void Screen(LlmContext context, ValidatedIdentity identity)
    {
        foreach (var finding in identity.AuditFindings ?? []) context.AuditFindings.Add(finding);
        var mode = _controls.ModeFor(LlmControls.TokenClaimScreening, ControlTarget.Provider(identity.ProviderId));
        if (mode == ControlMode.Off) return;

        var claims = _claims.Scan(identity.Claims);
        if (claims.Count == 0) return;
        if (mode == ControlMode.Audit)
        {
            context.RecordAuditFinding(LlmControls.TokenClaimScreening, LlmReasons.TokenClaimsSensitive);
            return;
        }

        throw LlmRejection.Forbidden(
            LlmReasons.TokenClaimsSensitive,
            $"The {identity.Role.ToString().ToLowerInvariant()} token carries sensitive data in claim(s): {string.Join(", ", claims)}.");
    }

    /// <summary>
    /// Extracts the value of a <c>Bearer</c> authorization header.
    /// </summary>
    private static string? ReadBearer(string header) =>
        header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase) && header.Length > BearerPrefix.Length
            ? header[BearerPrefix.Length..].Trim()
            : null;
}
