using System.Net.Http.Headers;
using System.Net.Http.Json;
using Evaluation.Harness.Datasets;

namespace Evaluation.Harness.Reporting;

/// <summary>
/// Records a sealed run in the registry (EV-I04, EV-F14): the agent's evaluation entry carries the dataset version, its
/// owner, the score, and the artifact's location with its SHA-256, so dashboards and the governance view show the latest
/// score and anyone can verify the artifact it came from. Registry entries are append-only.
/// </summary>
/// <param name="http">HTTP client (base address: the registry).</param>
/// <param name="token">The pipeline principal's token.</param>
public sealed class RegistryPublisher(HttpClient http, string token)
{
    /// <summary>
    /// Publishes a run.
    /// </summary>
    /// <param name="agentId">Registry agent id.</param>
    /// <param name="dataset">Dataset run.</param>
    /// <param name="artifact">Sealed artifact.</param>
    /// <param name="location">Where the artifact is stored (write-once storage).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task completing when recorded.</returns>
    /// <exception cref="HttpRequestException">When the registry refuses the record.</exception>
    public async Task PublishAsync(Guid agentId, Dataset dataset, ResultArtifact artifact, string location, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/agents/{agentId}/evaluations")
        {
            Content = JsonContent.Create(new
            {
                suite = $"{dataset.Id} ({dataset.Kind})",
                score = artifact.Result.PassRate,
                dataset = dataset.Reference,
                datasetOwner = dataset.Owner,
                evaluatedAt = artifact.Result.StartedAt,
                evidence = $"{location}#sha256={artifact.Sha256}",
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}
