using Platform.Policy;
using Registry.Api.Application.Gateway;
using Registry.Api.Errors;
using Registry.Api.Security;

namespace Registry.Api.Endpoints;

/// <summary>
/// What an agent may read about itself (<c>/v1/self</c>, ADR-0021). The caller is identified by its own workload token
/// and receives only its own terms: there is no parameter that could name another agent.
/// </summary>
public static class SelfEndpoints
{
    /// <summary>
    /// Maps the endpoints.
    /// </summary>
    /// <param name="app">Route builder.</param>
    public static void MapSelfEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/v1/self").WithTags("Agents").RequireAuthorization(RegistryPolicies.AgentSelf);
        group.MapGet("/handoff", GetHandoffAsync);
    }

    /// <summary>
    /// Returns the caller's handoff routes and risk tier, or 404 when no registered agent owns the identity.
    /// </summary>
    private static async Task<IResult> GetHandoffAsync(HttpContext http, EffectivePolicyBuilder builder, CancellationToken cancellationToken)
    {
        var principal = http.User.RequiredActorId();
        return await builder.BuildForPrincipalAsync(principal, cancellationToken) is { } policy
            ? TypedResults.Ok(new AgentHandoffTermsDto(policy.ExternalKey, policy.RiskTier, policy.Handoff ?? []))
            : ApiProblems.NotFound("identity principal", principal);
    }
}
