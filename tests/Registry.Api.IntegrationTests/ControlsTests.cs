using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Platform.Controls.Hosting;
using Registry.Api.IntegrationTests.Infrastructure;
using Registry.Contracts.Controls;
using Registry.Contracts.People;

namespace Registry.Api.IntegrationTests;

/// <summary>
/// ADR-0011 in the running registry: the effective controls are served to auditors and recorded on the audit chain at
/// startup.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class ControlsTests(PostgresFixture postgres) : RegistryTestBase(postgres)
{
    /// <summary>The report lists every registry control at enforce, with the active profiles, and is on the chain.</summary>
    [Fact]
    public async Task Report_ListsControls_AndIsOnTheAuditChain()
    {
        var response = await ClientAs(TestUsers.ComplianceReviewer).GetAsync("/v1/controls");
        var report = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("registry", report["component"]!.GetValue<string>());
        Assert.Equal(["hipaa"], report["profiles"]!.AsArray().Select(p => p!.GetValue<string>()));
        var controls = report["controls"]!.AsArray().ToDictionary(c => c!["id"]!.GetValue<string>(), c => c!["mode"]!.GetValue<string>());
        Assert.Equal(new Dictionary<string, string> { ["approved-agent-stack"] = "audit", ["nonprod-data"] = "enforce", ["agent-class"] = "enforce", ["class-limits"] = "enforce", ["directory-reconciliation"] = "enforce", ["pipeline-only-config"] = "enforce", ["manifest-signature"] = "audit", ["tool-metadata"] = "enforce", ["approved-server-stack"] = "enforce", ["admin-mfa"] = "enforce" }, controls);
        Assert.True(await ScalarAsync<long>("""SELECT count(*) FROM audit_events WHERE "EntityType" = 'ControlsReport' AND "Action" = 'startup'""") >= 1);
    }

    /// <summary>Only auditors and administrators may read it.</summary>
    [Fact]
    public async Task Report_RequiresAuditRead() =>
        Assert.Equal(HttpStatusCode.Forbidden, (await ClientAs(TestUsers.Editor).GetAsync("/v1/controls")).StatusCode);
}

/// <summary>
/// The registry's control exceptions end to end: a controls file puts admin-mfa in audit mode under an exception that
/// applies only once approved in the registry, and stops applying when revoked. The HIPAA profile allows exceptions
/// for admin-mfa, so the file is accepted.
/// </summary>
/// <param name="postgres">Database fixture.</param>
[Collection(PostgresCollection.Name)]
public sealed class ControlsAuditModeTests(PostgresFixture postgres) : RegistryTestBase(postgres), IDisposable
{
    private const string Reference = "EXC-TEST-2";
    private static readonly DateOnly Expires = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
    private readonly string _file = WriteControlsFile();

    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string?> ConfigurationOverrides => new Dictionary<string, string?>
    {
        ["Controls:File"] = _file,
        ["Controls:ExceptionRecheckInterval"] = "00:00:00.500",
    };

    /// <summary>Unapproved: refused. Approved: allowed with an audit header. Revoked: refused again.</summary>
    [Fact]
    public async Task Exception_AppliesOnlyWhileApproved()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await CreatePersonWithoutMfaAsync("before")).StatusCode);

        var exception = await As(TestUsers.Editor).SendOkAsync<ControlExceptionResponse>(
            HttpMethod.Post, "/v1/control-exceptions", new ControlExceptionRequest(Reference, "registry", "admin-mfa", null, null, "Partner IdP has no MFA claim until Q1.", Expires));
        Assert.Equal(HttpStatusCode.Forbidden, (await As(TestUsers.Editor).SendAsync(HttpMethod.Post, $"/v1/control-exceptions/{exception.Id}/approval")).StatusCode);   // approvers only
        await As(TestUsers.Approver).SendOkAsync<ControlExceptionResponse>(HttpMethod.Post, $"/v1/control-exceptions/{exception.Id}/approval");

        var allowed = await EventuallyAsync(HttpStatusCode.Created, "during");
        Assert.Equal(["admin-mfa:mfa_required"], allowed.Headers.GetValues("X-Control-Audit"));

        await As(TestUsers.Approver).SendOkAsync<ControlExceptionResponse>(HttpMethod.Post, $"/v1/control-exceptions/{exception.Id}/revoke", new ControlExceptionDecision("Partner fixed its IdP."));
        await EventuallyAsync(HttpStatusCode.Forbidden, "after");
    }

    /// <summary>The pipeline check with --confirm-exceptions fails until the cited exception is approved.</summary>
    [Fact]
    public async Task PipelineCheck_RequiresApprovedExceptions()
    {
        var before = new StringWriter();
        Assert.Equal(1, ControlsCommand.Run(Factory.Services, [ControlsCommand.Switch, _file, ControlsCommand.ConfirmSwitch], before));
        Assert.Contains($"exception {Reference} for admin-mfa", before.ToString(), StringComparison.Ordinal);

        var exception = await As(TestUsers.Editor).SendOkAsync<ControlExceptionResponse>(
            HttpMethod.Post, "/v1/control-exceptions", new ControlExceptionRequest(Reference, "registry", "admin-mfa", null, null, "Partner IdP has no MFA claim until Q1.", Expires));
        await As(TestUsers.Approver).SendOkAsync<ControlExceptionResponse>(HttpMethod.Post, $"/v1/control-exceptions/{exception.Id}/approval");

        Assert.Equal(0, ControlsCommand.Run(Factory.Services, [ControlsCommand.Switch, _file, ControlsCommand.ConfirmSwitch], new StringWriter()));
        Assert.Equal(0, ControlsCommand.Run(Factory.Services, [ControlsCommand.Switch, _file], new StringWriter()));
    }

    /// <summary>The expiry is bounded by the exception limit.</summary>
    [Fact]
    public async Task Requests_AreValidated()
    {
        var tooLong = await As(TestUsers.Editor).SendAsync(
            HttpMethod.Post, "/v1/control-exceptions", new ControlExceptionRequest("EXC-LONG", "registry", "admin-mfa", null, null, "x", DateOnly.FromDateTime(DateTime.UtcNow.AddDays(400))));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
    }

    /// <inheritdoc />
    public void Dispose() => File.Delete(_file);

    /// <summary>
    /// Retries a change without MFA until it returns the expected status (the registry re-checks exceptions every half second).
    /// </summary>
    private async Task<HttpResponseMessage> EventuallyAsync(HttpStatusCode expected, string suffix)
    {
        HttpResponseMessage response = null!;
        for (var attempt = 0; attempt < 40; attempt++)
        {
            response = await CreatePersonWithoutMfaAsync($"{suffix}-{attempt}");
            if (response.StatusCode == expected) return response;
            await Task.Delay(250);
        }

        Assert.Equal(expected, response.StatusCode);
        return response;
    }

    /// <summary>
    /// Creates a person as an editor without MFA.
    /// </summary>
    private Task<HttpResponseMessage> CreatePersonWithoutMfaAsync(string suffix) =>
        As(TestUsers.EditorWithoutMfa).SendAsync(HttpMethod.Post, "/v1/persons", new PersonRequest("Sam", $"sam-{suffix}@example.test", null, null));

    /// <summary>
    /// Writes a controls file putting admin-mfa in audit mode under <see cref="Reference"/>.
    /// </summary>
    private static string WriteControlsFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"registry-controls-{Guid.NewGuid():N}.yaml");
        var expires = Expires.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        File.WriteAllText(path, $"component: registry\ncontrols:\n  admin-mfa: {{ mode: audit, exception: {{ id: {Reference}, expires: {expires} }} }}\n");
        return path;
    }
}
