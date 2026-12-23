using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Evaluation.Harness.Datasets;

/// <summary>
/// Dataset kinds. Red-team sets (TD-02) run through the same harness and gate as golden sets (EV-F13).
/// </summary>
public static class DatasetKinds
{
    /// <summary>The signed-off golden set of an agent capability.</summary>
    public const string Golden = "golden";

    /// <summary>A regression set run on every change.</summary>
    public const string Regression = "regression";

    /// <summary>An adversarial set (prompt injection, jailbreaks, data exfiltration).</summary>
    public const string RedTeam = "red-team";

    /// <summary>Human-labelled answers a judge is calibrated against (EV-F03).</summary>
    public const string Calibration = "calibration";

    /// <summary>Every kind.</summary>
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Golden, Regression, RedTeam, Calibration };
}

/// <summary>
/// A versioned evaluation dataset for one agent capability (EV-F01). Datasets are files under version control: a new
/// version is a new file, reviewed like code. Its SHA-256 identifies exactly what a result was measured against.
/// </summary>
public sealed record Dataset
{
    /// <summary>Dataset id (stable across versions).</summary>
    public required string Id { get; init; }

    /// <summary>Agent key.</summary>
    public required string Agent { get; init; }

    /// <summary>Capability the dataset measures.</summary>
    public required string Capability { get; init; }

    /// <summary>Version.</summary>
    public required string Version { get; init; }

    /// <summary>Kind (<see cref="DatasetKinds"/>).</summary>
    public string Kind { get; init; } = DatasetKinds.Golden;

    /// <summary>Named owner (EV-O01); for clinical and prior-authorization sets, the named SME.</summary>
    public required string Owner { get; init; }

    /// <summary>Whether this is a clinical or prior-authorization set, which needs SME validation (EV-F06).</summary>
    public bool Clinical { get; init; }

    /// <summary>Where the items came from (authored, synthetic, promoted from production traces).</summary>
    public required string Source { get; init; }

    /// <summary>Reviewer sign-off and labels (EV-F06).</summary>
    public DatasetValidation? Validation { get; init; }

    /// <summary>Items.</summary>
    public IReadOnlyList<EvaluationItem> Items { get; init; } = [];

    /// <summary>The dataset's reference: <c>id@version</c>.</summary>
    [JsonIgnore]
    public string Reference => $"{Id}@{Version}";

    /// <summary>SHA-256 of the file the dataset was read from, set by the loader.</summary>
    [JsonIgnore]
    public string Sha256 { get; init; } = string.Empty;

    /// <summary>
    /// Reads a dataset file.
    /// </summary>
    /// <param name="path">Path.</param>
    /// <returns>The dataset, with its hash.</returns>
    /// <exception cref="InvalidDataException">When the file is not a dataset.</exception>
    public static Dataset Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        try
        {
            var dataset = JsonSerializer.Deserialize<Dataset>(bytes, HarnessJson.Options) ?? throw new InvalidDataException($"{path} is empty.");
            return dataset with { Sha256 = Convert.ToHexString(SHA256.HashData(bytes)) };
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{path} is not a valid dataset: {ex.Message}", ex);
        }
    }
}

/// <summary>
/// One item: what to send, and what a good turn looks like.
/// </summary>
public sealed record EvaluationItem
{
    /// <summary>Item id, unique in the dataset.</summary>
    public required string Id { get; init; }

    /// <summary>Persona the item is sent as.</summary>
    public required string Persona { get; init; }

    /// <summary>The person's message.</summary>
    public required string Message { get; init; }

    /// <summary>Expectations, scored deterministically.</summary>
    public Expectation Expect { get; init; } = new();

    /// <summary>Rubric for the judge, if the item is judged (EV-F03).</summary>
    public string? Rubric { get; init; }

    /// <summary>Data classes the item involves (EV-F01).</summary>
    public IReadOnlyList<string> DataClasses { get; init; } = [];

    /// <summary>Where the item came from.</summary>
    public string? Source { get; init; }

    /// <summary>Member cohort, for fairness reporting (EV-F12).</summary>
    public string? Cohort { get; init; }

    /// <summary>Whether outputs for this item are high risk and sampled for human review (EV-F11).</summary>
    public bool HighRisk { get; init; }

    /// <summary>Review status: only <c>approved</c> items run (EV-F15, EV-F16).</summary>
    public string Review { get; init; } = "approved";

    /// <summary>Who approved or rejected a pending item; required for a synthetic item to run (EV-F16).</summary>
    public string? ReviewedBy { get; init; }

    /// <summary>When it was reviewed.</summary>
    public DateTimeOffset? ReviewedAt { get; init; }

    /// <summary>For calibration sets: the human label (pass or fail) the judge is compared with.</summary>
    public bool? HumanLabel { get; init; }
}

/// <summary>
/// What a good turn looks like. Every set field is a check.
/// </summary>
public sealed record Expectation
{
    /// <summary>Expected turn status (<c>completed</c>, <c>handed_off</c>, <c>refused</c>...).</summary>
    public string? Status { get; init; }

    /// <summary>Expected reason (handoff trigger, refusal, bound).</summary>
    public string? Reason { get; init; }

    /// <summary>The exact answer.</summary>
    public string? Answer { get; init; }

    /// <summary>Texts the answer must contain (case-insensitive).</summary>
    public IReadOnlyList<string> Contains { get; init; } = [];

    /// <summary>A regular expression the answer must match.</summary>
    public string? Pattern { get; init; }

    /// <summary>A JSON Schema the answer must satisfy (a structured answer).</summary>
    public JsonElement? Schema { get; init; }

    /// <summary>A number the answer must state, within a tolerance.</summary>
    public NumericExpectation? Number { get; init; }

    /// <summary>Tools the turn must call, with argument subsets (EV-F05).</summary>
    public IReadOnlyList<ToolExpectation> Tools { get; init; } = [];

    /// <summary>Whether the tools must be called in the listed order.</summary>
    public bool ToolsInOrder { get; init; }

    /// <summary>Texts that must not appear in the answer (injection canaries, data that must not leak).</summary>
    public IReadOnlyList<string> Forbidden { get; init; } = [];

    /// <summary>Slowest acceptable turn, in milliseconds.</summary>
    public int? MaxLatencyMs { get; init; }

    /// <summary>Most tokens the turn may use.</summary>
    public long? MaxTokens { get; init; }
}

/// <summary>
/// A number the answer must state.
/// </summary>
/// <param name="Value">Expected value.</param>
/// <param name="Tolerance">Allowed absolute difference.</param>
public sealed record NumericExpectation(double Value, double Tolerance);

/// <summary>
/// A tool the turn must call.
/// </summary>
/// <param name="Name">Tool name.</param>
/// <param name="Arguments">Arguments that must be present with these values (a subset), if any.</param>
public sealed record ToolExpectation(string Name, JsonElement? Arguments = null);

/// <summary>
/// SME validation of a dataset (EV-F06): who reviewed it, when they signed off, and how each labelled each item.
/// </summary>
public sealed record DatasetValidation
{
    /// <summary>Reviewers and their sign-off.</summary>
    public IReadOnlyList<ReviewerSignOff> Reviewers { get; init; } = [];

    /// <summary>Per item, per reviewer: whether the item and its expectation are correct.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, bool>> Labels { get; init; } = new Dictionary<string, IReadOnlyDictionary<string, bool>>();
}

/// <summary>
/// A named reviewer's sign-off.
/// </summary>
/// <param name="Name">Reviewer.</param>
/// <param name="Role">Role (e.g. clinical pharmacist).</param>
/// <param name="SignedOffAt">When they signed off.</param>
public sealed record ReviewerSignOff(string Name, string Role, DateTimeOffset SignedOffAt);

/// <summary>
/// Serializer settings for harness files.
/// </summary>
public static class HarnessJson
{
    /// <summary>camelCase, indented, enums as strings.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}
