using System.Net.Http.Json;
using System.Text.Json;
using Gateway.Core.Inspection;
using Microsoft.Extensions.Options;
using Platform.Guardrail.Contract;

namespace Gateway.Inspection.Hooks;

/// <summary>
/// Adapter for a guardrail service speaking contract v1 (ADR-0015, MG-I04): the <c>Guardrail.Api</c> service or any
/// implementation of it. It POSTs the result segments and receives content-free findings with an action. A timeout,
/// error, malformed reply or unknown requested pack is itself a finding in the configured mode, so block mode denies
/// and flag mode forwards and alerts (GR-N02).
/// </summary>
/// <param name="httpClients">HTTP client factory (named client <see cref="ClientName"/>).</param>
/// <param name="options">Inspection options.</param>
public sealed class GuardrailInspectionHook(IHttpClientFactory httpClients, IOptions<InspectionOptions> options) : IInspectionHook
{
    /// <summary>Named HTTP client for the guardrail.</summary>
    public const string ClientName = "inspection-guardrail";

    /// <inheritdoc />
    public string Name => "guardrail";

    /// <inheritdoc />
    public async Task<IReadOnlyList<InspectionFinding>> InspectAsync(InspectionRequest request, CancellationToken cancellationToken)
    {
        var settings = options.Value.Guardrail;
        if (string.IsNullOrEmpty(settings.Endpoint) || request.Segments.Count == 0) return [];

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.Timeout);
        try
        {
            var body = new GuardrailRequestV1(
                request.TraceId,
                [.. request.Segments.Select(s => new GuardrailSegmentV1(s.Index, s.Text))],
                new GuardrailContextV1(Persona: request.Persona, Tool: request.ToolName));
            using var response = await httpClients.CreateClient(ClientName).PostAsJsonAsync(settings.Endpoint, body, timeout.Token);
            response.EnsureSuccessStatusCode();
            var reply = await response.Content.ReadFromJsonAsync<GuardrailVerdictV1>(JsonSerializerOptions.Web, timeout.Token) ?? throw new InvalidDataException("Empty guardrail reply.");
            if (reply.Findings is null || reply.UnknownPacks is { Count: > 0 }) throw new InvalidDataException("The guardrail reply is malformed or lacks requested packs.");
            return reply.Findings.Select(f => new InspectionFinding(
                Name,
                f.Kind,
                f.Segment,
                f.Start,
                f.Length,
                [],
                (InspectionMode?)InspectionModes.Parse(f.Action))).ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException
                                       || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return [new InspectionFinding(Name, "guardrail-unavailable", request.Segments[0].Index, 0, 0, [], settings.Mode)];
        }
    }
}
