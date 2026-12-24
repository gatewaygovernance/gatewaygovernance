using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Registry.Api.Hosting;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Api.Security;
using Registry.Contracts.Agents;
using Registry.Contracts.People;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// Admin-plane access control (registry-audit-retention, admin-mfa): authentication required, role-based policies enforced.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class AuthorizationTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>Unauthenticated callers are rejected.</summary>
    [Fact]
    public async Task Anonymous_IsUnauthorized()
    {
        var response = await ClientAs(null).GetAsync("/v1/agents");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>Readers can read but not write.</summary>
    [Fact]
    public async Task Reader_CannotMutate()
    {
        var reader = As(TestUsers.Reader);

        Assert.Equal(HttpStatusCode.OK, (await reader.SendAsync(HttpMethod.Get, "/v1/persons")).StatusCode);
        var response = await reader.SendAsync(HttpMethod.Post, "/v1/persons", new PersonRequest("Eve", "eve@example.test", null, null));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// A person without MFA can read but cannot change anything (admin-mfa); the pipeline service principal needs no MFA.
    /// </summary>
    [Fact]
    public async Task Changes_RequireMfa_ForPeopleOnly()
    {
        var editor = As(TestUsers.EditorWithoutMfa);

        Assert.Equal(HttpStatusCode.OK, (await editor.SendAsync(HttpMethod.Get, "/v1/persons")).StatusCode);
        var write = await editor.SendAsync(HttpMethod.Post, "/v1/persons", new PersonRequest("Mal", "mal@example.test", null, null));
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        var withMfa = await As(TestUsers.Editor).SendAsync(HttpMethod.Post, "/v1/persons", new PersonRequest("Pat", "pat-mfa@example.test", null, null));
        Assert.Equal(HttpStatusCode.Created, withMfa.StatusCode);
    }

    /// <summary>Only pure service principals are exempt from MFA; a service role does not exempt a person's token.</summary>
    /// <param name="roles">Comma-separated roles on a token without <c>amr</c>.</param>
    /// <param name="succeeds">Whether the MFA requirement is met.</param>
    [Theory]
    [InlineData(RegistryRoles.Pipeline, true)]
    [InlineData(RegistryRoles.Gateway, true)]
    [InlineData(RegistryRoles.Pipeline + "," + RegistryRoles.Editor, false)]
    [InlineData(RegistryRoles.Editor, false)]
    public async Task MfaRequirement_ExemptsServicePrincipalsOnly(string roles, bool succeeds)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity(roles.Split(',').Select(r => new Claim("roles", r)), "test", "sub", "roles"));
        var requirement = new MfaRequirement();
        var context = new AuthorizationHandlerContext([requirement], user, null);

        await Factory.Services.GetServices<IAuthorizationHandler>().OfType<MfaRequirementHandler>().Single().HandleAsync(context);

        Assert.Equal(succeeds, context.HasSucceeded);
    }

    /// <summary>Admins cannot approve, preserving separation between administration and approval.</summary>
    [Fact]
    public async Task Admin_CannotTransitionAgents()
    {
        var response = await As(TestUsers.Admin).TransitionAsync(Guid.NewGuid(), LifecycleState.Approved);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>Retirement needs the Admin role in addition to Approver.</summary>
    [Fact]
    public async Task Approver_CannotRetire()
    {
        var response = await As(TestUsers.Approver).TransitionAsync(Guid.NewGuid(), LifecycleState.Retired);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>Probes are anonymous and report the database as ready.</summary>
    [Theory]
    [InlineData("/healthz")]
    [InlineData("/readyz")]
    public async Task HealthProbes_AreAnonymousAndHealthy(string path)
    {
        var response = await ClientAs(null).GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
