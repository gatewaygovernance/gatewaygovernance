using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Platform.Guardrail;
using Platform.Guardrail.Contract;

namespace LlmGateway.Pipeline.Inspection;

/// <summary>
/// Runs the guardrail (ADR-0015, ADR-0017 decision 7): the library in process, or the service. Both run the same
/// detectors at the same version.
/// </summary>
public interface IGuardrailClient
{
    /// <summary>
    /// Inspects text.
    /// </summary>
    /// <param name="request">Request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The verdict.</returns>
    /// <exception cref="GuardrailUnavailableException">When the guardrail cannot answer reliably.</exception>
    Task<GuardrailVerdictV1> InspectAsync(GuardrailRequestV1 request, CancellationToken cancellationToken);
}

/// <summary>
/// Raised when the guardrail is unreachable, slow, malformed, or lacks a requested pack.
/// </summary>
/// <param name="message">Message.</param>
/// <param name="inner">Underlying failure.</param>
public sealed class GuardrailUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The guardrail library, in process (<c>Integrations:Guardrail: library</c>).
/// </summary>
/// <param name="engine">Engine.</param>
public sealed class LibraryGuardrail(GuardrailEngine engine) : IGuardrailClient
{
    /// <inheritdoc />
    public async Task<GuardrailVerdictV1> InspectAsync(GuardrailRequestV1 request, CancellationToken cancellationToken)
    {
        var verdict = await engine.InspectAsync(request, cancellationToken);
        if (verdict.UnknownPacks.Count > 0) throw new GuardrailUnavailableException($"Unknown detector packs: {string.Join(", ", verdict.UnknownPacks)}.");
        if (verdict.UnknownCategories is { Count: > 0 } categories) throw new GuardrailUnavailableException($"Unknown content-safety categories: {string.Join(", ", categories)}.");
        return verdict;
    }
}

/// <summary>
/// The guardrail service over contract v1 (<c>Integrations:Guardrail: service</c>), called with the gateway's workload
/// token (<see cref="GuardrailTokenHandler"/>).
/// </summary>
/// <param name="httpClients">HTTP client factory.</param>
/// <param name="options">Inspection options.</param>
public sealed class ServiceGuardrail(IHttpClientFactory httpClients, IOptions<LlmInspectionOptions> options) : IGuardrailClient
{
    /// <summary>Named HTTP client.</summary>
    public const string ClientName = "llm-guardrail";

    /// <inheritdoc />
    public async Task<GuardrailVerdictV1> InspectAsync(GuardrailRequestV1 request, CancellationToken cancellationToken)
    {
        var settings = options.Value.Guardrail;
        if (string.IsNullOrEmpty(settings.Endpoint)) throw new GuardrailUnavailableException("Inspection:Guardrail:Endpoint is not set.");
        if (string.IsNullOrEmpty(settings.Scope)) throw new GuardrailUnavailableException("Inspection:Guardrail:Scope is not set.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.Timeout);
        try
        {
            using var response = await httpClients.CreateClient(ClientName).PostAsJsonAsync(settings.Endpoint, request, JsonSerializerOptions.Web, timeout.Token);
            response.EnsureSuccessStatusCode();
            var verdict = await response.Content.ReadFromJsonAsync<GuardrailVerdictV1>(JsonSerializerOptions.Web, timeout.Token);
            if (verdict?.Findings is null || verdict.UnknownPacks is null or { Count: > 0 }) throw new GuardrailUnavailableException("The guardrail reply is malformed or lacks requested packs.");

            // A service that predates content safety ignores the categories and omits UnknownCategories: nothing was scored.
            if (request.SafetyCategories is { Count: > 0 } && verdict.UnknownCategories is null or { Count: > 0 }) throw new GuardrailUnavailableException("The guardrail cannot score the requested content-safety categories.");
            return verdict;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or Azure.Identity.AuthenticationFailedException
                                       || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new GuardrailUnavailableException("The guardrail service is unavailable.", ex);
        }
    }
}
