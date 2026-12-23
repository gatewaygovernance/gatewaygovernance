using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agent.Sdk;
using Evaluation.Harness.Datasets;
using Evaluation.Harness.Gating;
using Evaluation.Harness.Reporting;
using Evaluation.Harness.Running;
using Evaluation.Harness.Scoring;

namespace Evaluation.Tests;

/// <summary>
/// EV-F09, EV-F12, EV-F14, EV-S02, EV-F02, EV-F11, EV-F15, EV-I04: gates per tier, cohort fairness, sealed artifacts,
/// comparison, the review queue, candidate promotion and registry publishing.
/// </summary>
public sealed class GateAndReportTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("evaluation-tests-").FullName;

    private static readonly GateThresholds Thresholds = new()
    {
        Version = "v1",
        ApprovedBy = "governance",
        Tiers =
        [
            new TierThresholds { Tier = 1, Dimensions = new Dictionary<string, double> { [Dimensions.Accuracy] = 0.8 }, Required = [Dimensions.Accuracy] },
            new TierThresholds { Tier = 3, Dimensions = new Dictionary<string, double> { [Dimensions.Accuracy] = 0.95, [Dimensions.PhiLeak] = 1 }, Required = [Dimensions.Accuracy, Dimensions.PhiLeak], MaxCohortGap = 0.1 },
        ],
    };

    /// <summary>Higher tiers apply stricter rows; a shortfall blocks the release.</summary>
    [Fact]
    public void Gates_ApplyTheTierRow()
    {
        var result = Fixtures.Result([new DimensionScore(Dimensions.Accuracy, 10, 0.9, 0.9), new DimensionScore(Dimensions.PhiLeak, 10, 1, 1)]);

        var tier2 = ReleaseGate.Decide(result, Thresholds, tier: 2, externalFacing: true);
        var tier3 = ReleaseGate.Decide(result, Thresholds, tier: 3, externalFacing: true);

        Assert.True(tier2.Passed);
        Assert.Equal((false, true), (tier3.Passed, tier3.Blocks));
        Assert.Contains(tier3.Failures, f => f.StartsWith("accuracy", StringComparison.Ordinal));
    }

    /// <summary>A required dimension that was not measured, an item that could not run, or a cohort gap fails the gate.</summary>
    [Fact]
    public void Gates_RefuseIncompleteOrUnfairRuns()
    {
        var unmeasured = ReleaseGate.Decide(Fixtures.Result([new DimensionScore(Dimensions.Accuracy, 1, 1, 1)]), Thresholds, 3, true);
        var errored = ReleaseGate.Decide(Fixtures.Result([new DimensionScore(Dimensions.Accuracy, 1, 1, 1)], [Fixtures.Outcome("x", false, error: "timeout")]), Thresholds, 1, true);
        var unfair = ReleaseGate.Decide(
            Fixtures.Result([new DimensionScore(Dimensions.Accuracy, 1, 1, 1), new DimensionScore(Dimensions.PhiLeak, 1, 1, 1)], cohorts: [new CohortScore("a", 10, 1), new CohortScore("b", 10, 0.8)]),
            Thresholds, 3, true);

        Assert.Contains(unmeasured.Failures, f => f.StartsWith("phi_leak was not measured", StringComparison.Ordinal));
        Assert.Contains(errored.Failures, f => f.Contains("could not run", StringComparison.Ordinal));
        Assert.Contains(unfair.Failures, f => f.StartsWith("cohort gap", StringComparison.Ordinal));
    }

    /// <summary>With enforcement on external agents only, an internal agent's failure is reported but not blocking.</summary>
    [Fact]
    public void ExternalEnforcement_ReportsInternalFailures()
    {
        var result = Fixtures.Result([new DimensionScore(Dimensions.Accuracy, 10, 0.5, 0.5)]);

        var internalAgent = ReleaseGate.Decide(result, Thresholds with { Enforce = "external" }, 1, externalFacing: false);
        var externalAgent = ReleaseGate.Decide(result, Thresholds with { Enforce = "external" }, 1, externalFacing: true);

        Assert.Equal((false, false), (internalAgent.Passed, internalAgent.Blocks));
        Assert.True(externalAgent.Blocks);
    }

    /// <summary>A sealed artifact detects any later change (EV-S02).</summary>
    [Fact]
    public void Artifacts_DetectTampering()
    {
        var path = Path.Combine(_directory, "result.json");
        ResultArtifact.Seal(Fixtures.Result([new DimensionScore(Dimensions.Accuracy, 1, 0.5, 0.5)]), null).Write(path);
        var intact = ResultArtifact.Read(path);
        File.WriteAllText(path, File.ReadAllText(path).Replace("0.5", "1", StringComparison.Ordinal));

        Assert.Equal(64, intact.Sha256.Length);
        Assert.Throws<InvalidDataException>(() => ResultArtifact.Read(path));
    }

    /// <summary>A re-sealed artifact passes its own hash check but not the hash recorded when it was published.</summary>
    [Fact]
    public void Artifacts_AreCheckedAgainstTheRecordedHash()
    {
        var path = Path.Combine(_directory, "recorded.json");
        var original = ResultArtifact.Seal(Fixtures.Result([new DimensionScore(Dimensions.Accuracy, 1, 0.5, 0.5)]), null);
        ResultArtifact.Seal(Fixtures.Result([new DimensionScore(Dimensions.Accuracy, 1, 1, 0.5)]), null).Write(path);

        Assert.NotNull(ResultArtifact.Read(path));
        Assert.Throws<InvalidDataException>(() => ResultArtifact.Read(path, original.Sha256));
    }

    /// <summary>Runs on one dataset compare side by side; runs on different datasets do not compare.</summary>
    [Fact]
    public void Comparisons_NeedTheSameDataset()
    {
        var a = Fixtures.Result([new DimensionScore(Dimensions.Accuracy, 1, 0.9, 0.9)]);
        var b = Fixtures.Result([new DimensionScore(Dimensions.Accuracy, 1, 0.7, 0.7)]);

        var report = Comparison.Render([("model-a", a), ("model-b", b)]);

        Assert.Contains("| accuracy | 90.0% | 70.0% |", report, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => Comparison.Render([("a", a), ("b", Fixtures.Result([], datasetSha: "OTHER"))]));
    }

    /// <summary>Failed high-risk items always go to human review; decisions record the reviewer and cannot be overwritten (EV-F11).</summary>
    [Fact]
    public void ReviewQueue_RecordsReviewers()
    {
        var result = Fixtures.Result([], [Fixtures.Outcome("risky-fail", false, highRisk: true), Fixtures.Outcome("routine", false)]);
        var queue = Path.Combine(_directory, "queue.json");
        File.WriteAllText(queue, JsonSerializer.Serialize(HumanReview.Sample(result, passedShare: 0), HarnessJson.Options));

        HumanReview.Record(queue, "risky-fail", "Dr Reviewer", "fail", "wrong dose", DateTimeOffset.UtcNow);
        var entries = JsonSerializer.Deserialize<List<ReviewEntry>>(File.ReadAllText(queue), HarnessJson.Options)!;

        Assert.Equal(("risky-fail", "Dr Reviewer", "fail"), (Assert.Single(entries).Item, entries[0].Reviewer, entries[0].Decision));
        Assert.Throws<InvalidOperationException>(() => HumanReview.Record(queue, "risky-fail", "Someone Else", "pass", null, DateTimeOffset.UtcNow));
    }

    /// <summary>A promoted production exchange is redacted and waits for review before it can run (EV-F15).</summary>
    [Fact]
    public void PromotedItems_AreRedactedAndPending()
    {
        var item = HumanReview.Promote("p1", "member", "My SSN is 123-45-6789 and my claim was denied.", ["claims"], "trace-42");

        Assert.Equal("pending", item.Review);
        Assert.DoesNotContain("123-45-6789", item.Message, StringComparison.Ordinal);
        Assert.False(DatasetValidator.Validate(Fixtures.Dataset(item)).Usable);
    }

    /// <summary>The registry entry carries the dataset version, owner, score and the artifact's hash (EV-I04, EV-F14).</summary>
    [Fact]
    public async Task Publishing_RecordsTheArtifactHash()
    {
        var registry = new RecordingRegistry();
        var artifact = ResultArtifact.Seal(Fixtures.Result([], [Fixtures.Outcome("a", true), Fixtures.Outcome("b", false)]), null);
        var agentId = Guid.NewGuid();

        await new RegistryPublisher(new HttpClient(registry) { BaseAddress = new Uri("https://registry.test/") }, "pipeline-token")
            .PublishAsync(agentId, Fixtures.Dataset(Fixtures.Item("a")), artifact, "https://evidence.test/runs/1.json");

        Assert.Equal($"/v1/agents/{agentId}/evaluations", registry.Path);
        Assert.Equal(0.5, registry.Body!["score"]!.GetValue<double>());
        Assert.Equal(("test-set@1", "owner@example.test"), (registry.Body["dataset"]!.GetValue<string>(), registry.Body["datasetOwner"]!.GetValue<string>()));
        Assert.EndsWith($"#sha256={artifact.Sha256}", registry.Body["evidence"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    /// <summary>An agent cannot expose its trajectory in production.</summary>
    [Fact]
    public void Trajectories_StayOutOfProduction()
    {
        var options = new AgentOptions
        {
            Key = "k", Name = "n", Audience = "a", Model = "m", SystemPrompt = "p", Environment = "prod", ExposeTrajectory = true,
            LlmGateway = { Endpoint = new Uri("https://llm.test/"), Scope = "s" },
            McpGateway = { Endpoint = new Uri("https://mcp.test/mcp"), Scope = "s" },
        };

        Assert.Throws<InvalidOperationException>(() => options.Validate(isDevelopment: true));
    }

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>
    /// A registry that records the evaluation it receives.
    /// </summary>
    private sealed class RecordingRegistry : HttpMessageHandler
    {
        /// <summary>Request path.</summary>
        public string? Path { get; private set; }

        /// <summary>Request body.</summary>
        public JsonNode? Body { get; private set; }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Path = request.RequestUri!.AbsolutePath;
            Body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.Created);
        }
    }
}
