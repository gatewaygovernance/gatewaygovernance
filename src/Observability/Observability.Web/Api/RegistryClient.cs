using System.Text.Json;
using System.Text.Json.Serialization;
using Registry.Contracts.AccessContracts;
using Registry.Contracts.Agents;
using Registry.Contracts.BreakGlass;
using Registry.Contracts.Catalog;
using Registry.Contracts.Controls;
using Registry.Contracts.Models;
using Registry.Contracts.People;
using Registry.Contracts.Reports;
using Registry.Contracts.Themes;
using Registry.Contracts.Vendors;

namespace Observability.Web.Api;

/// <summary>
/// The registry API as the UI uses it: reads only. Every call carries the user's own registry token
/// (<see cref="RegistryTokenHandler"/>), so the registry decides what the user may see.
/// </summary>
/// <param name="http">Client with the registry's base address.</param>
public sealed class RegistryClient(HttpClient http) : ApiClient(http, "registry", Json)
{
    /// <summary>The registry's JSON conventions: web defaults with kebab-case enums.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) } };

    /// <summary>Every agent.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Agents by key.</returns>
    public Task<ApiResult<List<AgentResponse>>> AgentsAsync(CancellationToken cancellationToken) => GetAsync<List<AgentResponse>>("v1/agents", cancellationToken);

    /// <summary>One agent.</summary>
    /// <param name="id">Agent.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The agent.</returns>
    public Task<ApiResult<AgentResponse>> AgentAsync(Guid id, CancellationToken cancellationToken) => GetAsync<AgentResponse>($"v1/agents/{id}", cancellationToken);

    /// <summary>Every version of an agent's access contract, newest first.</summary>
    /// <param name="id">Agent.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Contracts.</returns>
    public Task<ApiResult<List<AccessContractResponse>>> ContractsAsync(Guid id, CancellationToken cancellationToken) =>
        GetAsync<List<AccessContractResponse>>($"v1/agents/{id}/contracts", cancellationToken);

    /// <summary>Contracts of every agent that wait for a review or an approval.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Contracts, longest wait first.</returns>
    public Task<ApiResult<List<AccessContractResponse>>> PendingContractsAsync(CancellationToken cancellationToken) =>
        GetAsync<List<AccessContractResponse>>("v1/contracts/pending", cancellationToken);

    /// <summary>An agent's risk assessments.</summary>
    /// <param name="id">Agent.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Assessments.</returns>
    public Task<ApiResult<List<RiskAssessmentResponse>>> AssessmentsAsync(Guid id, CancellationToken cancellationToken) =>
        GetAsync<List<RiskAssessmentResponse>>($"v1/agents/{id}/risk-assessments", cancellationToken);

    /// <summary>An agent's identity attestations.</summary>
    /// <param name="id">Agent.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Attestations.</returns>
    public Task<ApiResult<List<AttestationResponse>>> AttestationsAsync(Guid id, CancellationToken cancellationToken) =>
        GetAsync<List<AttestationResponse>>($"v1/agents/{id}/attestations", cancellationToken);

    /// <summary>Emergency access whose use has not been reviewed.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Grants.</returns>
    public Task<ApiResult<List<BreakGlassResponse>>> BreakGlassToReviewAsync(CancellationToken cancellationToken) =>
        GetAsync<List<BreakGlassResponse>>("v1/reports/break-glass-pending-review", cancellationToken);

    /// <summary>MCP servers with their tools.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Servers by key.</returns>
    public Task<ApiResult<List<McpServerResponse>>> ServersAsync(CancellationToken cancellationToken) => GetAsync<List<McpServerResponse>>("v1/catalog/servers", cancellationToken);

    /// <summary>The model catalog.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Models.</returns>
    public Task<ApiResult<List<ModelResponse>>> ModelsAsync(CancellationToken cancellationToken) => GetAsync<List<ModelResponse>>("v1/models", cancellationToken);

    /// <summary>Control exceptions, newest first.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Exceptions.</returns>
    public Task<ApiResult<List<ControlExceptionResponse>>> ExceptionsAsync(CancellationToken cancellationToken) =>
        GetAsync<List<ControlExceptionResponse>>("v1/control-exceptions", cancellationToken);

    /// <summary>Agents that miss something their next lifecycle state needs.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The completeness report.</returns>
    public Task<ApiResult<CompletenessReport>> CompletenessAsync(CancellationToken cancellationToken) => GetAsync<CompletenessReport>("v1/reports/completeness", cancellationToken);

    /// <summary>Vendor agreements that expire soon.</summary>
    /// <param name="withinDays">Window.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Agreements.</returns>
    public Task<ApiResult<List<ExpiringAgreementDto>>> ExpiringAgreementsAsync(int withinDays, CancellationToken cancellationToken) =>
        GetAsync<List<ExpiringAgreementDto>>($"v1/reports/expiring-agreements?withinDays={withinDays}", cancellationToken);

    /// <summary>Agents whose recertification or approval falls due soon.</summary>
    /// <param name="withinDays">Window.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Agents due.</returns>
    public Task<ApiResult<List<RecertificationDueDto>>> RecertificationsDueAsync(int withinDays, CancellationToken cancellationToken) =>
        GetAsync<List<RecertificationDueDto>>($"v1/recertifications/due?withinDays={withinDays}", cancellationToken);

    /// <summary>People, for names.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>People.</returns>
    public Task<ApiResult<List<PersonResponse>>> PeopleAsync(CancellationToken cancellationToken) => GetAsync<List<PersonResponse>>("v1/persons", cancellationToken);

    /// <summary>Business themes, for names.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Themes.</returns>
    public Task<ApiResult<List<ThemeResponse>>> ThemesAsync(CancellationToken cancellationToken) => GetAsync<List<ThemeResponse>>("v1/themes", cancellationToken);

    /// <summary>Vendors, for names.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Vendors.</returns>
    public Task<ApiResult<List<VendorResponse>>> VendorsAsync(CancellationToken cancellationToken) => GetAsync<List<VendorResponse>>("v1/vendors", cancellationToken);
}
