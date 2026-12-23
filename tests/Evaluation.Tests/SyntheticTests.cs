using Agent.Sdk.Testing;
using Evaluation.Harness.Datasets;

namespace Evaluation.Tests;

/// <summary>
/// EV-F16: synthetic items are generated through the LLM gateway, pending review, without text the detectors flag, and
/// run only once a named reviewer approved them.
/// </summary>
public sealed class SyntheticTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 8, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Ten requested items: flagged and unparseable replies are dropped, the rest are pending and traced to their seed.</summary>
    [Fact]
    public async Task Generation_WritesPendingItemsAndDropsFlaggedText()
    {
        var gateway = new FakeLlmGateway();
        gateway.Answer("""{"message":"E-mail me at pat@example.com about claim CLM11112222."}""").Answer("I cannot help with that.");
        gateway.Model = (_, llm) => llm.Answer("""{"message":"Where does claim CLM99887766 stand right now?"}""");
        var seed = Fixtures.Dataset(Fixtures.Item("status"), Fixtures.Item("denied", message: "Why was claim CLM00054321 denied?"));

        var (candidates, report) = await Generator(gateway).GenerateAsync(seed, 10, Now, CancellationToken.None);

        Assert.Equal(new GenerationReport(10, 8, 2, 1000), report);
        Assert.All(candidates.Items, i => Assert.Equal((DatasetReview.Pending, (string?)null), (i.Review, i.ReviewedBy)));
        Assert.DoesNotContain(candidates.Items, i => i.Message.Contains("pat@example.com", StringComparison.Ordinal));
        var first = candidates.Items[0];
        Assert.Equal(("status-syn003", "synthetic:test-set@1#status by gen-large@2026-10-01"), (first.Id, first.Source));
        Assert.Equal(seed.Items[0].Expect, first.Expect);
        Assert.Equal("test-set.synthetic", candidates.Id);
        Assert.Contains(DatasetValidator.Validate(candidates).Problems, p => p.Contains("only approved items run", StringComparison.Ordinal));
        Assert.All(gateway.Requests, r => Assert.Equal("Bearer gen-key", r.Headers["Authorization"]));
        Assert.All(gateway.Requests, r => Assert.Equal("gen-large", r.Body["model"]!.GetValue<string>()));
    }

    /// <summary>A seed that is not usable is refused, so generation never starts from unreviewed or regulated text.</summary>
    [Fact]
    public async Task UnusableSeeds_AreRefused()
    {
        var gateway = new FakeLlmGateway();
        var seed = Fixtures.Dataset(Fixtures.Item("status") with { Review = DatasetReview.Pending });

        await Assert.ThrowsAsync<InvalidOperationException>(() => Generator(gateway).GenerateAsync(seed, 3, Now, CancellationToken.None));
        Assert.Empty(gateway.Requests);
    }

    /// <summary>Each decision names its reviewer and time; an approved synthetic item without a reviewer does not run.</summary>
    [Fact]
    public void Review_IsTrackedAndNamed()
    {
        static EvaluationItem Candidate(string id) => Fixtures.Item(id) with { Review = DatasetReview.Pending, Source = "synthetic:test-set@1#status by gen-large@2026-10-01" };
        var dataset = Fixtures.Dataset(Candidate("status-syn001"), Candidate("status-syn002"));

        Assert.Throws<InvalidOperationException>(() => DatasetReview.Decide(dataset, ["missing"], "Dr Rivera", approve: true, Now));
        Assert.Throws<InvalidOperationException>(() => DatasetReview.Decide(dataset, ["status-syn001"], " ", approve: true, Now));
        var decided = DatasetReview.Decide(dataset, ["status-syn001"], "Dr Rivera", approve: true, Now);
        decided = DatasetReview.Decide(decided, ["status-syn002"], "Dr Rivera", approve: false, Now);
        Assert.Throws<InvalidOperationException>(() => DatasetReview.Decide(decided, ["status-syn001"], "Dr Rivera", approve: false, Now));

        Assert.Equal((DatasetReview.Approved, "Dr Rivera", Now), (decided.Items[0].Review, decided.Items[0].ReviewedBy, decided.Items[0].ReviewedAt));
        Assert.Equal(DatasetReview.Rejected, decided.Items[1].Review);
        var approved = decided with { Items = [decided.Items[0]] };
        Assert.True(DatasetValidator.Validate(approved).Usable);
        var unnamed = approved with { Items = [approved.Items[0] with { ReviewedBy = null }] };
        Assert.Contains(DatasetValidator.Validate(unnamed).Problems, p => p.Contains("named reviewer", StringComparison.Ordinal));
    }

    private static SyntheticGenerator Generator(FakeLlmGateway gateway) => new(
        new HttpClient(gateway),
        new GeneratorOptions { Gateway = new Uri("https://llm-gateway.test/"), Key = "gen-key", Model = "gen-large", ModelVersion = "2026-10-01" });
}
