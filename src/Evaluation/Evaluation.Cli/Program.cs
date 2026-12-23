using System.Globalization;
using System.Text.Json;
using Evaluation.Cli;
using Evaluation.Harness.Datasets;
using Evaluation.Harness.Gating;
using Evaluation.Harness.Reporting;
using Evaluation.Harness.Running;
using Evaluation.Harness.Scoring;

// The evaluation pipeline task (ADR-0022, EV-I01). Exit codes: 0 passed (or failed without blocking), 1 blocked by the
// gate or an invalid dataset, 2 a usage or runtime error.
var arguments = Arguments.Parse(args);
try
{
    return arguments.Command switch
    {
        "validate" => Validate(arguments),
        "run" => await RunAsync(arguments),
        "compare" => Compare(arguments),
        "calibrate" => await CalibrateAsync(arguments),
        "review" => Review(arguments),
        "promote" => Promote(arguments),
        "generate" => await GenerateAsync(arguments),
        "approve" => Approve(arguments),
        _ => Help(),
    };
}
catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException or IOException or HttpRequestException)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}

// validate --dataset <file>: field, PHI, review and SME checks (EV-F01, EV-F06, EV-S01).
static int Validate(Arguments arguments)
{
    var report = DatasetValidator.Validate(Dataset.Load(arguments.Required("dataset")));
    Console.WriteLine(JsonSerializer.Serialize(report, HarnessJson.Options));
    return report.Usable ? 0 : 1;
}

// run --dataset --agent --token persona=file... --thresholds --tier [--external] --guardrail-policy --commit --out
//     [--rubrics --judge-gateway --judge-key-file --judge-model --judge-version]
//     [--registry --registry-token-file --agent-id --artifact-location] [--parallelism] [--max-tokens]
static async Task<int> RunAsync(Arguments arguments)
{
    var dataset = Dataset.Load(arguments.Required("dataset"));
    var tokens = new FileHarnessTokens(arguments.All("token").Select(t => t.Split('=', 2)).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal));
    using var agent = new HttpClient { BaseAddress = new Uri(arguments.Required("agent")), Timeout = TimeSpan.FromMinutes(6) };
    var scorers = new List<IScorer> { new DeterministicScorer() };
    using var judgeHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
    if (arguments.Optional("rubrics") is { } rubrics)
    {
        scorers.Add(new JudgeScorer(judgeHttp, new JudgeOptions
        {
            Gateway = new Uri(arguments.Required("judge-gateway").TrimEnd('/') + "/"),
            Key = File.ReadAllText(arguments.Required("judge-key-file")).Trim(),
            Model = arguments.Required("judge-model"),
            ModelVersion = arguments.Required("judge-version"),
        }, Rubric.LoadAll(rubrics)));
    }

    var runner = new EvaluationRunner(agent, tokens, scorers);
    var result = await runner.RunAsync(
        dataset, arguments.Required("guardrail-policy"), arguments.Required("commit"),
        int.Parse(arguments.Optional("parallelism") ?? "4", CultureInfo.InvariantCulture),
        arguments.Optional("max-tokens") is { } budget ? long.Parse(budget, CultureInfo.InvariantCulture) : null);
    var gate = ReleaseGate.Decide(result, GateThresholds.Load(arguments.Required("thresholds")), int.Parse(arguments.Required("tier"), CultureInfo.InvariantCulture), arguments.Flag("external"));
    var artifact = ResultArtifact.Seal(result, gate);
    var output = arguments.Required("out");
    artifact.Write(output);
    File.WriteAllText(Path.ChangeExtension(output, ".review.json"), JsonSerializer.Serialize(HumanReview.Sample(result), HarnessJson.Options));

    if (arguments.Optional("registry") is { } registry)
    {
        using var http = new HttpClient { BaseAddress = new Uri(registry) };
        await new RegistryPublisher(http, File.ReadAllText(arguments.Required("registry-token-file")).Trim())
            .PublishAsync(Guid.Parse(arguments.Required("agent-id")), dataset, artifact, arguments.Required("artifact-location"));
    }

    Console.WriteLine(JsonSerializer.Serialize(new { gate.Passed, gate.Blocks, gate.Failures, result.Dimensions, result.Cost, artifact.Sha256 }, HarnessJson.Options));
    return gate.Blocks ? 1 : 0;
}

// compare <label>=<artifact>#<sha256> ... [--unanchored]: side by side on one dataset (EV-F02, EV-F10). Each run is
// checked against the hash recorded in the registry or release; --unanchored accepts self-consistent files instead.
static int Compare(Arguments arguments)
{
    var unanchored = arguments.Flag("unanchored");
    var runs = new List<(string, RunResult)>();
    foreach (var (label, reference) in arguments.Positionals.Select(p => p.Split('=', 2)).Select(p => (p[0], p[1])))
    {
        var hash = reference.LastIndexOf('#');
        if (hash < 0 && !unanchored)
        {
            Console.Error.WriteLine($"{label}: give the recorded hash as <artifact>#<sha256>, or pass --unanchored.");
            return 2;
        }

        runs.Add((label, ResultArtifact.Read(hash < 0 ? reference : reference[..hash], hash < 0 ? null : reference[(hash + 1)..]).Result));
    }

    Console.WriteLine(Comparison.Render(runs));
    return 0;
}

// calibrate --dataset <calibration set> --rubrics --rubric <id> --judge-...: judge against human labels (EV-F03, EV-N02).
static async Task<int> CalibrateAsync(Arguments arguments)
{
    using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
    var rubrics = Rubric.LoadAll(arguments.Required("rubrics"));
    var judge = new JudgeScorer(http, new JudgeOptions
    {
        Gateway = new Uri(arguments.Required("judge-gateway").TrimEnd('/') + "/"),
        Key = File.ReadAllText(arguments.Required("judge-key-file")).Trim(),
        Model = arguments.Required("judge-model"),
        ModelVersion = arguments.Required("judge-version"),
    }, rubrics);
    var report = await Calibration.RunAsync(judge, rubrics[arguments.Required("rubric")], Dataset.Load(arguments.Required("dataset")));
    Console.WriteLine(JsonSerializer.Serialize(report, HarnessJson.Options));
    return report.WithinTolerance ? 0 : 1;
}

// review --queue <file> --item <id> --reviewer <name> --decision pass|fail [--note]: the human review log (EV-F11).
static int Review(Arguments arguments)
{
    HumanReview.Record(arguments.Required("queue"), arguments.Required("item"), arguments.Required("reviewer"), arguments.Required("decision"), arguments.Optional("note"), DateTimeOffset.UtcNow);
    return 0;
}

// promote --id --persona --message --data-classes a,b --source <trace> --out <file>: a pending candidate (EV-F15).
static int Promote(Arguments arguments)
{
    var item = HumanReview.Promote(
        arguments.Required("id"), arguments.Required("persona"), arguments.Required("message"),
        arguments.Required("data-classes").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), arguments.Required("source"));
    File.WriteAllText(arguments.Required("out"), JsonSerializer.Serialize(item, HarnessJson.Options));
    return 0;
}

// generate --dataset <seed> --count <n> --generator-gateway --generator-key-file --generator-model --generator-version --out <file>:
//     synthetic candidates, all pending review (EV-F16).
static async Task<int> GenerateAsync(Arguments arguments)
{
    using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
    var generator = new SyntheticGenerator(http, new GeneratorOptions
    {
        Gateway = new Uri(arguments.Required("generator-gateway").TrimEnd('/') + "/"),
        Key = File.ReadAllText(arguments.Required("generator-key-file")).Trim(),
        Model = arguments.Required("generator-model"),
        ModelVersion = arguments.Required("generator-version"),
    });
    var (candidates, report) = await generator.GenerateAsync(
        Dataset.Load(arguments.Required("dataset")), int.Parse(arguments.Required("count"), CultureInfo.InvariantCulture), DateTimeOffset.UtcNow, CancellationToken.None);
    File.WriteAllText(arguments.Required("out"), JsonSerializer.Serialize(candidates, HarnessJson.Options));
    Console.WriteLine(JsonSerializer.Serialize(report, HarnessJson.Options));
    return 0;
}

// approve --dataset <file> --item <id>[,<id>...] --reviewer <name> [--reject]: records the review of pending items (EV-F15, EV-F16).
static int Approve(Arguments arguments)
{
    var path = arguments.Required("dataset");
    var ids = arguments.Required("item").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    var decided = DatasetReview.Decide(Dataset.Load(path), ids, arguments.Required("reviewer"), !arguments.Flag("reject"), DateTimeOffset.UtcNow);
    File.WriteAllText(path, JsonSerializer.Serialize(decided, HarnessJson.Options));
    return 0;
}

// Usage.
static int Help()
{
    Console.WriteLine("evaluate validate|run|compare|calibrate|review|promote|generate|approve [options] (see docs/evaluation/runbook.md)");
    return 2;
}
