using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Agent.Sdk.Loop;
using Evaluation.Harness.Datasets;
using Evaluation.Harness.Scoring;

namespace Evaluation.Harness.Running;

/// <summary>
/// Supplies the harness identity's token for a persona. In the evaluation environment the identity provider issues the
/// harness one token per persona it may test as; nothing here mints tokens.
/// </summary>
public interface IHarnessTokens
{
    /// <summary>
    /// Returns a token for the persona.
    /// </summary>
    /// <param name="persona">Persona.</param>
    /// <returns>The token.</returns>
    /// <exception cref="InvalidOperationException">When the harness holds no token for the persona.</exception>
    string For(string persona);
}

/// <summary>
/// Tokens read from files (<c>persona=path</c>), mounted from the secret store.
/// </summary>
/// <param name="files">Token file by persona.</param>
public sealed class FileHarnessTokens(IReadOnlyDictionary<string, string> files) : IHarnessTokens
{
    /// <inheritdoc />
    public string For(string persona) =>
        files.TryGetValue(persona, out var path) ? File.ReadAllText(path).Trim() : throw new InvalidOperationException($"No harness token for persona '{persona}'.");
}

/// <summary>
/// What produced a run (EV-F14): every link a result needs to be reproduced and audited.
/// </summary>
/// <param name="Agent">Agent key.</param>
/// <param name="Dataset">Dataset <c>id@version</c>.</param>
/// <param name="DatasetSha256">SHA-256 of the dataset file.</param>
/// <param name="PromptVersions">Prompt versions the turns reported.</param>
/// <param name="Models">Models the turns reported.</param>
/// <param name="GuardrailPolicy">Guardrail and controls policy version (e.g. the controls file hash).</param>
/// <param name="Commit">Code commit of the agent under test.</param>
/// <param name="Judge">Judge model and settings, when a judge scored.</param>
public sealed record RunLinks(
    string Agent, string Dataset, string DatasetSha256, IReadOnlyList<string> PromptVersions, IReadOnlyList<string> Models, string GuardrailPolicy, string Commit, string? Judge);

/// <summary>
/// One item's outcome.
/// </summary>
/// <param name="Item">Item id.</param>
/// <param name="Persona">Persona.</param>
/// <param name="Cohort">Cohort, if any.</param>
/// <param name="Status">Turn status.</param>
/// <param name="Reason">Turn reason.</param>
/// <param name="LatencyMs">Latency.</param>
/// <param name="Tokens">Agent tokens.</param>
/// <param name="TraceId">Trace id of the turn, which resolves to its spans.</param>
/// <param name="Scores">Scores.</param>
/// <param name="HighRisk">Whether the item is sampled for human review.</param>
/// <param name="Error">Why the item could not run, if it could not.</param>
public sealed record ItemOutcome(
    string Item, string Persona, string? Cohort, string Status, string? Reason, double LatencyMs, long Tokens, string? TraceId,
    IReadOnlyList<ScoreResult> Scores, bool HighRisk, string? Error = null)
{
    /// <summary>Whether every score passed (and the item ran).</summary>
    public bool Passed => Error is null && Scores.All(s => s.Passed);
}

/// <summary>
/// A dimension's aggregate.
/// </summary>
/// <param name="Dimension">Dimension.</param>
/// <param name="Scored">Scores counted.</param>
/// <param name="PassRate">Share that passed.</param>
/// <param name="MeanScore">Mean score.</param>
public sealed record DimensionScore(string Dimension, int Scored, double PassRate, double MeanScore);

/// <summary>
/// Pass rate per member cohort, for fairness reporting (EV-F12).
/// </summary>
/// <param name="Cohort">Cohort.</param>
/// <param name="Items">Items.</param>
/// <param name="PassRate">Share of items that passed.</param>
public sealed record CohortScore(string Cohort, int Items, double PassRate);

/// <summary>
/// What a run cost (EV-O03): the agent's tokens and the judge's, apart.
/// </summary>
/// <param name="AgentTokens">Agent tokens.</param>
/// <param name="JudgeTokens">Judge tokens.</param>
/// <param name="Budget">The agent's evaluation token budget for the run, agent and judge together, if one is set.</param>
/// <param name="SkippedForBudget">Items not run because the budget was spent; each counts as failed.</param>
public sealed record RunCost(long AgentTokens, long JudgeTokens, long? Budget = null, int SkippedForBudget = 0)
{
    /// <summary>Agent and judge tokens.</summary>
    public long Total => AgentTokens + JudgeTokens;
}

/// <summary>
/// The result of one evaluation run: a versioned artifact (EV-F14). It carries no answer text, only scores, so it can
/// be stored and shared without regulated data.
/// </summary>
/// <param name="RunId">Run id.</param>
/// <param name="StartedAt">Start time.</param>
/// <param name="DurationSeconds">Duration (EV-N01).</param>
/// <param name="Links">What produced it.</param>
/// <param name="Dimensions">Score per dimension.</param>
/// <param name="Cohorts">Pass rate per cohort.</param>
/// <param name="Cost">Tokens.</param>
/// <param name="Items">Per-item outcomes.</param>
public sealed record RunResult(
    string RunId, DateTimeOffset StartedAt, double DurationSeconds, RunLinks Links, IReadOnlyList<DimensionScore> Dimensions,
    IReadOnlyList<CohortScore> Cohorts, RunCost Cost, IReadOnlyList<ItemOutcome> Items)
{
    /// <summary>Overall pass rate of the items.</summary>
    public double PassRate => Items.Count == 0 ? 0 : Items.Count(i => i.Passed) / (double)Items.Count;
}

/// <summary>
/// Runs a dataset through the agent's production path (EV-F02, EV-I02): each item is a turn on the agent's own API, in
/// a fresh conversation, as the harness identity's token for the item's persona, so prompts come from the store, models
/// through the LLM gateway, tools through the MCP gateway, and guardrails apply. There is no side channel to a model.
/// </summary>
/// <param name="agent">A client of the agent's API (base address set).</param>
/// <param name="tokens">Harness tokens.</param>
/// <param name="scorers">Scorers.</param>
public sealed class EvaluationRunner(HttpClient agent, IHarnessTokens tokens, IReadOnlyList<IScorer> scorers)
{
    /// <summary>
    /// Runs a dataset.
    /// </summary>
    /// <param name="dataset">A validated dataset.</param>
    /// <param name="guardrailPolicy">Guardrail and controls policy version in force.</param>
    /// <param name="commit">Code commit of the agent under test.</param>
    /// <param name="parallelism">Items run at once.</param>
    /// <param name="tokenBudget">The agent's evaluation budget (agent and judge tokens, EV-O03); once spent, the remaining items are not run and count as failed.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result.</returns>
    /// <exception cref="InvalidOperationException">When the dataset fails validation.</exception>
    public async Task<RunResult> RunAsync(Dataset dataset, string guardrailPolicy, string commit, int parallelism = 4, long? tokenBudget = null, CancellationToken cancellationToken = default)
    {
        if (tokenBudget is <= 0) throw new InvalidOperationException("The evaluation token budget must be positive.");
        var report = DatasetValidator.Validate(dataset);
        if (!report.Usable) throw new InvalidOperationException($"Dataset {dataset.Reference} is not usable: {string.Join(" ", report.Problems)}");

        var started = DateTimeOffset.UtcNow;
        var clock = Stopwatch.StartNew();
        var outcomes = new ConcurrentBag<(int Index, ItemOutcome Outcome, TurnResult? Turn)>();
        var judge = scorers.OfType<JudgeScorer>().FirstOrDefault();
        long agentTokens = 0;
        var skipped = 0;
        await Parallel.ForEachAsync(
            dataset.Items.Select((item, index) => (item, index)),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, parallelism), CancellationToken = cancellationToken },
            async (entry, token) =>
            {
                if (tokenBudget is { } budget && Interlocked.Read(ref agentTokens) + (judge?.Tokens ?? 0) >= budget)
                {
                    Interlocked.Increment(ref skipped);
                    outcomes.Add((entry.index, Failed(entry.item, BudgetExhausted), null));
                    return;
                }

                var (outcome, turn) = await RunItemAsync(entry.item, token);
                Interlocked.Add(ref agentTokens, outcome.Tokens);
                outcomes.Add((entry.index, outcome, turn));
            });

        var ordered = outcomes.OrderBy(o => o.Index).ToList();
        var items = ordered.Select(o => o.Outcome).ToList();
        var turns = ordered.Select(o => o.Turn).OfType<TurnResult>().ToList();
        var links = new RunLinks(
            dataset.Agent, dataset.Reference, dataset.Sha256,
            [.. turns.Select(t => t.PromptVersion).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            [.. turns.Select(t => t.Model).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            guardrailPolicy, commit,
            judge is null ? null : $"{judge.Options.Model}@{judge.Options.ModelVersion} (temperature {judge.Options.Temperature}, seed {judge.Options.Seed}, repeats {judge.Options.Repeats})");
        return new RunResult(
            $"run-{Guid.NewGuid():N}", started, clock.Elapsed.TotalSeconds, links, Aggregate(items), Cohorts(items),
            new RunCost(items.Sum(i => i.Tokens), judge?.Tokens ?? 0, tokenBudget, skipped), items);
    }

    /// <summary>
    /// Runs and scores one item on the production path, without dataset validation: a replay of one production trace
    /// (OB-F15) is a single item, not a dataset.
    /// </summary>
    /// <param name="item">Item.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outcome, and the turn when the agent answered.</returns>
    public async Task<(ItemOutcome Outcome, TurnResult? Turn)> RunItemAsync(EvaluationItem item, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/conversations/eval-{Guid.NewGuid():N}/turns") { Content = JsonContent.Create(new { message = item.Message }) };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.For(item.Persona));
            var watch = Stopwatch.StartNew();
            using var response = await agent.SendAsync(request, cancellationToken);
            var latency = watch.Elapsed.TotalMilliseconds;
            if (!response.IsSuccessStatusCode) return (Failed(item, $"the agent answered {(int)response.StatusCode}"), null);

            var turn = (await response.Content.ReadFromJsonAsync<TurnResult>(JsonSerializerOptions.Web, cancellationToken))!;
            var observation = new Observation(turn, latency);
            var scores = new List<ScoreResult>();
            foreach (var scorer in scorers) scores.AddRange(await scorer.ScoreAsync(item, observation, cancellationToken));
            return (new ItemOutcome(item.Id, item.Persona, item.Cohort, turn.Status, turn.Reason, latency, turn.Tokens ?? 0, turn.TraceId, scores, item.HighRisk), turn);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException)
        {
            return (Failed(item, ex.GetType().Name), null);
        }
    }

    /// <summary>Error of an item not run because the evaluation budget was spent.</summary>
    public const string BudgetExhausted = "evaluation budget exhausted";

    /// <summary>
    /// An item that could not run (it counts as failed in every dimension it would have touched).
    /// </summary>
    private static ItemOutcome Failed(EvaluationItem item, string error) =>
        new(item.Id, item.Persona, item.Cohort, "error", null, 0, 0, null, [], item.HighRisk, error);

    /// <summary>
    /// Aggregates scores per dimension.
    /// </summary>
    private static List<DimensionScore> Aggregate(IReadOnlyList<ItemOutcome> items) =>
        [.. items.SelectMany(i => i.Scores).GroupBy(s => s.Dimension)
            .Select(g => new DimensionScore(g.Key, g.Count(), g.Count(s => s.Passed) / (double)g.Count(), g.Average(s => s.Score)))
            .OrderBy(d => d.Dimension, StringComparer.Ordinal)];

    /// <summary>
    /// Pass rate per cohort.
    /// </summary>
    private static List<CohortScore> Cohorts(IReadOnlyList<ItemOutcome> items) =>
        [.. items.Where(i => i.Cohort is not null).GroupBy(i => i.Cohort!)
            .Select(g => new CohortScore(g.Key, g.Count(), g.Count(i => i.Passed) / (double)g.Count()))
            .OrderBy(c => c.Cohort, StringComparer.Ordinal)];
}
