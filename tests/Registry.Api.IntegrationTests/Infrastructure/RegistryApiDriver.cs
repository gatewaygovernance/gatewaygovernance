using System.Net.Http.Json;
using Registry.Contracts.Agents;
using Registry.Contracts.People;
using Registry.Contracts.Themes;
using Registry.Contracts.Vendors;

namespace Registry.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Thin, typed wrapper over the Registry API for one caller, so tests read as scenarios rather than HTTP plumbing.
/// </summary>
/// <param name="client">HTTP client authenticated as the caller.</param>
public sealed class RegistryApiDriver(HttpClient client)
{
    /// <summary>Production identity principal used for agents created by <see cref="AgentRequestFor"/>.</summary>
    public const string ProdPrincipal = "spn-test-agent-prod";

    /// <summary>The underlying client, for requests the driver does not wrap.</summary>
    public HttpClient Client => client;

    /// <summary>
    /// Sends a JSON request and returns the raw response.
    /// </summary>
    /// <param name="method">HTTP method.</param>
    /// <param name="url">Relative URL.</param>
    /// <param name="body">Optional JSON body.</param>
    /// <returns>The response.</returns>
    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null) =>
        client.SendAsync(new HttpRequestMessage(method, url)
        {
            Content = body is null ? null : JsonContent.Create(body, body.GetType(), options: TestJson.Options),
        });

    /// <summary>
    /// Sends a JSON request, asserts a success status, and deserializes the body.
    /// </summary>
    /// <typeparam name="T">Response type.</typeparam>
    /// <param name="method">HTTP method.</param>
    /// <param name="url">Relative URL.</param>
    /// <param name="body">Optional JSON body.</param>
    /// <returns>The response body.</returns>
    public async Task<T> SendOkAsync<T>(HttpMethod method, string url, object? body = null)
    {
        var response = await SendAsync(method, url, body);
        Assert.True(response.IsSuccessStatusCode, $"{method} {url} returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.ReadAsync<T>();
    }

    /// <summary>
    /// Creates a person.
    /// </summary>
    /// <param name="email">Unique email.</param>
    /// <returns>The created person.</returns>
    public Task<PersonResponse> CreatePersonAsync(string email) =>
        SendOkAsync<PersonResponse>(HttpMethod.Post, "/v1/persons", new PersonRequest(email.Split('@')[0], email, null, null));

    /// <summary>
    /// Creates a root business theme.
    /// </summary>
    /// <param name="name">Unique theme name.</param>
    /// <returns>The created theme.</returns>
    public Task<ThemeResponse> CreateThemeAsync(string name) =>
        SendOkAsync<ThemeResponse>(HttpMethod.Post, "/v1/themes", new ThemeRequest(name, null, null));

    /// <summary>
    /// Creates a vendor, optionally holding an agreement in force from a year ago until a year from now.
    /// </summary>
    /// <param name="name">Unique vendor name.</param>
    /// <param name="agreementType">Agreement type to add, or <c>null</c>.</param>
    /// <returns>The vendor.</returns>
    public async Task<VendorResponse> CreateVendorAsync(string name, string? agreementType = null)
    {
        var vendor = await SendOkAsync<VendorResponse>(HttpMethod.Post, "/v1/vendors", new VendorRequest(name));
        if (agreementType is null) return vendor;

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var agreement = new VendorAgreementDto(agreementType, AgreementStatus.Active, today.AddYears(-1), today.AddYears(1), "contract-ref");
        return await SendOkAsync<VendorResponse>(HttpMethod.Put, $"/v1/vendors/{vendor.Id}/agreements", agreement);
    }

    /// <summary>
    /// Builds a registration request for an agent with one production environment and one model.
    /// </summary>
    /// <param name="externalKey">Unique external key.</param>
    /// <param name="sponsorId">Sponsor.</param>
    /// <param name="themeId">Business theme.</param>
    /// <param name="vendorId">Model vendor.</param>
    /// <param name="category">Sensitive data category, or <c>null</c> for none.</param>
    /// <param name="riskTier">Risk tier.</param>
    /// <param name="principal">Production identity principal (defaults to <see cref="ProdPrincipal"/>).</param>
    /// <param name="stagingPrincipal">Optional staging identity principal of the same agent.</param>
    /// <returns>The request.</returns>
    public static AgentRequest AgentRequestFor(
        string externalKey, Guid sponsorId, Guid themeId, Guid vendorId, string? category, int riskTier = 3, string principal = ProdPrincipal, string? stagingPrincipal = null) => new(
        externalKey,
        $"Agent {externalKey}",
        sponsorId,
        null,
        null,
        AgentClass.Application,
        riskTier,
        category is null ? [] : [category],
        themeId,
        CreatedVia.EngineeringPipeline,
        "abc123",
        stagingPrincipal is null
            ? [new AgentEnvironmentDto(EnvironmentType.Prod, principal)]
            : [new AgentEnvironmentDto(EnvironmentType.Prod, principal), new AgentEnvironmentDto(EnvironmentType.Staging, stagingPrincipal)],
        [new ModelUsedDto(vendorId, "model-x")],
        []);

    /// <summary>
    /// Registers an agent and returns it.
    /// </summary>
    /// <param name="request">Registration request.</param>
    /// <returns>The registered agent.</returns>
    public Task<AgentResponse> RegisterAgentAsync(AgentRequest request) =>
        SendOkAsync<AgentResponse>(HttpMethod.Post, "/v1/agents", request);

    /// <summary>
    /// Requests a lifecycle transition and returns the raw response (callers assert success or the expected violation).
    /// </summary>
    /// <param name="agentId">Agent id.</param>
    /// <param name="target">Target state.</param>
    /// <returns>The response.</returns>
    public Task<HttpResponseMessage> TransitionAsync(Guid agentId, LifecycleState target) =>
        SendAsync(HttpMethod.Post, $"/v1/agents/{agentId}/transitions", new TransitionRequest(target, "integration test"));

    /// <summary>
    /// Posts a bulk import document.
    /// </summary>
    /// <param name="document">YAML or JSON text.</param>
    /// <param name="dryRun">Whether to dry-run.</param>
    /// <returns>The response.</returns>
    public Task<HttpResponseMessage> ImportAsync(string document, bool dryRun = false) =>
        client.PostAsync($"/v1/import?dryRun={dryRun.ToString().ToLowerInvariant()}", new StringContent(document));
}
