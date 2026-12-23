using System.Text.RegularExpressions;
using LlmGateway.Pipeline.Errors;
using LlmGateway.Pipeline.Model;
using Microsoft.Extensions.Options;

namespace LlmGateway.Pipeline.Stages;

/// <summary>
/// Parses the body with the inbound surface (known fields only) and applies the request limits. The provider-hosted features a
/// request asks for are collected here and refused per model by the routing stage. The optional prompt version header
/// is validated here too.
/// </summary>
/// <param name="options">Gateway options.</param>
public sealed partial class ValidationStage(IOptions<LlmGatewayOptions> options) : ILlmStage
{
    /// <summary>Context item holding the provider-hosted features the request asked for.</summary>
    public const string RefusedFeaturesItem = "request.refused_features";

    /// <summary>Context item holding the refusal for a body that could not be read or parsed.</summary>
    public const string BodyProblemItem = "request.body_problem";

    /// <inheritdoc />
    public int Order => StageOrder.Validation;

    /// <inheritdoc />
    public async Task InvokeAsync(LlmContext context, LlmDelegate next)
    {
        if (context.Http.Items[BodyProblemItem] is LlmRejection problem) throw problem;
        context.PromptVersion = PromptVersion(context);
        if (context.Operation == LlmOperations.Embeddings)
        {
            context.Embedding = context.Surface.ParseEmbeddings(context.Body);
            if (context.Embedding.Inputs.Count == 0) throw LlmRejection.Invalid(LlmReasons.RequestInvalid, "input must not be empty.");
        }
        else
        {
            var (request, refused) = context.Surface.ParseChat(context.Body);
            if (request.Messages.Count == 0) throw LlmRejection.Invalid(LlmReasons.RequestInvalid, "messages must not be empty.");
            if (request.Messages.Count > options.Value.MaxMessages)
            {
                throw LlmRejection.Invalid(LlmReasons.RequestTooLarge, $"A request may carry at most {options.Value.MaxMessages} messages.");
            }

            context.Chat = request;
            context.Http.Items[RefusedFeaturesItem] = refused;
        }

        await next(context);
    }

    /// <summary>
    /// Reads the declared prompt version. It is recorded on the span and the audit event, so it must be a short
    /// identifier: anything else could carry data and is refused.
    /// </summary>
    private string? PromptVersion(LlmContext context)
    {
        var value = context.Http.Request.Headers[options.Value.PromptVersionHeader].ToString();
        if (value.Length == 0) return null;
        return PromptVersionPattern().IsMatch(value)
            ? value
            : throw LlmRejection.Invalid(LlmReasons.RequestInvalid, $"{options.Value.PromptVersionHeader} must be 1-128 letters, digits or . _ : / @ -.");
    }

    [GeneratedRegex("^[A-Za-z0-9._:/@-]{1,128}$")]
    private static partial Regex PromptVersionPattern();
}
