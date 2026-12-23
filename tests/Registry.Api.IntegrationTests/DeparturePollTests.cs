using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.Agents;
using Registry.Contracts.People;
using Registry.Infrastructure.Reconciliation;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// A sponsor leaves without a deactivation event: the departure poll finds sponsors whose directory account is gone or disabled,
/// and halts instead of acting when it finds more than the limit at once.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class DeparturePollTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> ConfigurationOverrides => new Dictionary<string, string?>
    {
        ["Lifecycle:DeparturePoll:MaxDeparturesPerRun"] = "1",
    };

    /// <inheritdoc />
    protected override void ConfigureTestServices(IServiceCollection services)
    {
        services.RemoveAll<IPersonDirectory>();
        services.AddSingleton<IPersonDirectory>(new FakeDirectory());
    }

    /// <summary>Too many departures halt the poll; within the limit, a gone sponsor is recorded as departed.</summary>
    [Fact]
    public async Task Poll_RecordsDepartures_AndHaltsAboveTheLimit()
    {
        var first = await SponsoredAgentAsync("poll-a", "gone-a");
        var second = await SponsoredAgentAsync("poll-b", "off-b");

        var halted = await As(TestUsers.Pipeline).SendOkAsync<DeparturePollReport>(HttpMethod.Post, "/v1/lifecycle/departure-polls");
        Assert.True(halted.Halted);
        Assert.Empty(halted.Departed);

        await SetSubjectAsync(second.SponsorId, "here-b");
        var report = await As(TestUsers.Pipeline).SendOkAsync<DeparturePollReport>(HttpMethod.Post, "/v1/lifecycle/departure-polls");
        var sponsor = await As(TestUsers.Reader).SendOkAsync<PersonResponse>(HttpMethod.Get, $"/v1/persons/{first.SponsorId}");
        var denied = await As(TestUsers.Reader).SendAsync(HttpMethod.Post, "/v1/lifecycle/departure-polls");

        Assert.False(report.Halted);
        Assert.Equal([first.SponsorId], report.Departed);
        Assert.False(sponsor.Active);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    /// <summary>
    /// An active agent whose sponsor has the given directory subject.
    /// </summary>
    private async Task<AgentResponse> SponsoredAgentAsync(string suffix, string subject)
    {
        var agent = await Scenario.ActiveAgentAsync(suffix, $"spn-{suffix}");
        await SetSubjectAsync(agent.SponsorId, subject);
        return agent;
    }

    /// <summary>
    /// Points a person at a directory subject.
    /// </summary>
    private async Task SetSubjectAsync(Guid personId, string subject)
    {
        var person = await As(TestUsers.Reader).SendOkAsync<PersonResponse>(HttpMethod.Get, $"/v1/persons/{personId}");
        await As(TestUsers.IdentityAdmin).SendOkAsync<PersonResponse>(HttpMethod.Put, $"/v1/persons/{personId}", new PersonRequest(person.DisplayName, person.Email, "corporate", subject));
    }

    /// <summary>
    /// A directory where <c>gone-</c> accounts are deleted and <c>off-</c> accounts disabled.
    /// </summary>
    private sealed class FakeDirectory : IPersonDirectory
    {
        /// <inheritdoc />
        public Task<PersonAccountState> FindAsync(string subject, CancellationToken cancellationToken) => Task.FromResult(
            subject.StartsWith("gone-", StringComparison.Ordinal) ? PersonAccountState.NotFound
            : subject.StartsWith("off-", StringComparison.Ordinal) ? PersonAccountState.Disabled
            : PersonAccountState.Enabled);
    }
}
