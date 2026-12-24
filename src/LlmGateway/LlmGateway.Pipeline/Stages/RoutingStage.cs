using LlmGateway.Pipeline.Controls;
using LlmGateway.Pipeline.Errors;
using LlmGateway.Pipeline.Model;
using LlmGateway.Pipeline.Routing;
using Platform.Controls;
using Platform.Controls.Model;
using Platform.Policy.Client;

namespace LlmGateway.Pipeline.Stages;

/// <summary>
/// Routes the requested model through the agent's allowlist (contract-authorization, ADR-0017 decision 5), read for the principal of the
/// policy the caller was bound to, never for an unbound credential and checks the request
/// against what the model accepts: provider-hosted features (provider-hosted-features), content the guardrail cannot inspect (uninspectable-content),
/// and the binding's token limits. An unresolved output limit becomes the binding's default.
/// </summary>
/// <param name="allowlists">Cached allowlists.</param>
/// <param name="router">Model router.</param>
/// <param name="controls">The gateway's controls.</param>
/// <param name="clock">Clock.</param>
public sealed class RoutingStage(CachedModelAllowlist allowlists, ModelRouter router, IControls controls, TimeProvider clock) : ILlmStage
{
    /// <summary>Rough characters per token, for the input estimate (the reservation's only estimated part).</summary>
    public const int CharactersPerToken = 4;

    /// <inheritdoc />
    public int Order => StageOrder.Routing;

    /// <inheritdoc />
    public async Task InvokeAsync(LlmContext context, LlmDelegate next)
    {
        var policy = context.RequiredPolicy;
        Platform.Policy.ModelAllowlist allowlist;
        try
        {
            allowlist = await allowlists.GetAsync(policy.PrincipalId, context.Http.RequestAborted);
        }
        catch (PolicyUnavailableException)
        {
            throw LlmRejection.Unavailable(LlmReasons.PolicyUnavailable, "The model allowlist is temporarily unavailable.");
        }

        var requested = context.Chat?.Model ?? context.Embedding?.Model ?? string.Empty;
        var enforce = controls.ModeFor(LlmControls.ModelRouting, policy, clock.GetUtcNow()) == ControlMode.Enforce
                      && controls.ModeFor(LlmControls.ModelRouting, ControlTarget.Model(Key(requested))) == ControlMode.Enforce;
        var (route, unlisted) = router.Resolve(requested, allowlist, enforce);
        if (unlisted) context.RecordAuditFinding(LlmControls.ModelRouting, LlmReasons.ModelNotAllowed);
        context.Route = route;

        if (context.Chat is { } chat)
        {
            RefuseProviderHostedFeatures(context, route);
            RefuseUninspectableContent(context, chat, route);
            context.Chat = ApplyLimits(chat, route.Primary);
        }

        await next(context);
    }

    /// <summary>
    /// Estimates input tokens from the request's text.
    /// </summary>
    /// <param name="request">Chat request.</param>
    /// <returns>The estimate.</returns>
    public static long EstimateInputTokens(ChatRequest request)
    {
        var characters = request.Messages.Sum(m => (long)(m.Text?.Length ?? 0) + (m.ToolCalls ?? []).Sum(c => (long)c.Arguments.Length + c.Name.Length))
                         + request.Tools.Sum(t => (long)t.Name.Length + (t.Description?.Length ?? 0) + (t.Parameters?.GetRawText().Length ?? 0));
        return characters / CharactersPerToken + 1;
    }

    /// <summary>
    /// provider-hosted-features: refuses the features the validation stage collected, unless provider-hosted-features is off for the model.
    /// </summary>
    private void RefuseProviderHostedFeatures(LlmContext context, ModelRoute route)
    {
        if (context.Http.Items[ValidationStage.RefusedFeaturesItem] is not IReadOnlyList<string> { Count: > 0 } refused) return;
        if (controls.ModeFor(LlmControls.ProviderHostedFeatures, ControlTarget.Model(route.ModelKey)) == ControlMode.Off) return;
        throw LlmRejection.Invalid(LlmReasons.FeatureRefused, $"Provider-hosted tools and provider-side state are refused: {string.Join(", ", refused)}.");
    }

    /// <summary>
    /// uninspectable-content: content the guardrail cannot read is refused. A binding may accept a modality only where uninspectable-content is
    /// lowered for the model (with an exception) or the modality is allowed component-wide.
    /// </summary>
    private void RefuseUninspectableContent(LlmContext context, ChatRequest chat, ModelRoute route)
    {
        var types = chat.Messages.SelectMany(m => m.Content).Select(p => p.Type).Where(t => t != ContentTypes.Text).Distinct(StringComparer.Ordinal).ToList();
        if (types.Count == 0) return;

        var allowedEverywhere = controls.SettingsFor<UninspectableContentSettings>(LlmControls.UninspectableContent)?.AllowedModalities ?? [];
        var mode = controls.ModeFor(LlmControls.UninspectableContent, ControlTarget.Model(route.ModelKey));
        foreach (var type in types)
        {
            var accepted = route.Primary.Modalities.Contains(type, StringComparer.Ordinal);
            if (accepted && (mode != ControlMode.Enforce || allowedEverywhere.Contains(type, StringComparer.Ordinal)))
            {
                if (mode == ControlMode.Audit) context.RecordAuditFinding(LlmControls.UninspectableContent, LlmReasons.ModalityRefused);
                continue;
            }

            throw LlmRejection.Invalid(LlmReasons.ModalityRefused, $"Content of type '{type}' cannot be inspected and is refused for model '{route.ModelKey}'.");
        }
    }

    /// <summary>
    /// Applies the binding's limits: an output limit above the maximum is refused, a missing one gets the default,
    /// and an estimated input above the maximum is refused.
    /// </summary>
    private static ChatRequest ApplyLimits(ChatRequest chat, ProviderBinding binding)
    {
        if (chat.MaxOutputTokens > binding.Limits.MaxOutputTokens)
        {
            throw LlmRejection.Invalid(LlmReasons.OutputLimitExceeded, $"max_tokens may be at most {binding.Limits.MaxOutputTokens} for this model.");
        }

        if (EstimateInputTokens(chat) > binding.Limits.MaxInputTokens)
        {
            throw LlmRejection.Invalid(LlmReasons.RequestTooLarge, $"The input exceeds {binding.Limits.MaxInputTokens} tokens for this model.");
        }

        return chat with { MaxOutputTokens = chat.MaxOutputTokens ?? binding.Limits.DefaultMaxOutputTokens };
    }

    /// <summary>
    /// The catalog key of a requested model.
    /// </summary>
    private static string Key(string requested) => requested.Split('@')[0];
}
