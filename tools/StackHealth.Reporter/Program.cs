using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Core;
using Observability.Core.Health;
using Platform.Connections;

// Builds a stack health report from a directory of scanner output (docs/operations/stack-health.md).
//
//   report --input <dir> --source <name> [--commit <sha>] [--output <report.json>] [--summary <summary.md>]
//          [--post <control-plane base URL> --scope <api scope>] [--fail-on failing|degraded|never]
//   scan --images <file> --input <dir> [--trivy <path>] [--ignore <.trivyignore.yaml>] ...report options
//
// scan first runs Trivy on every image in the file (lines of <component>=<image reference>) into the input directory,
// then reports; the in-cluster scanner (deploy/helm/stack-health) uses it, so its image needs no shell.
// --post sends the report to POST /v1/health/reports with a token for --scope from the workload identity (the
// identity needs the Observability.HealthReporter app role). The exit code is 1 when the report's state is at or past
// --fail-on (default failing), so CI can gate on it; 4 when an image could not be scanned.

var options = Parse(args);
if (options is null)
{
    Console.Error.WriteLine("usage: report|scan --input <dir> --source <name> [--images <file>] [--trivy <path>] [--commit <sha>] [--output <file>] [--summary <file>] [--post <url> --scope <scope>] [--fail-on failing|degraded|never]");
    return 2;
}

// A scan that fails for one image still reports the others; the exit code then says the report is incomplete.
var scanFailures = args[0] == "scan" ? Scan(options) : 0;

var now = DateTimeOffset.UtcNow;
var report = ScanDirectory.Read(options["input"], options["source"], options.GetValueOrDefault("commit"), now);
var problems = HealthReportRules.Problems(report, now).ToList();
if (problems.Count > 0)
{
    foreach (var problem in problems) Console.Error.WriteLine(problem);
    return 2;
}

var json = JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
if (options.TryGetValue("output", out var output)) File.WriteAllText(output, json);
var summary = ScanDirectory.Markdown(report, now);
if (options.TryGetValue("summary", out var summaryFile)) File.WriteAllText(summaryFile, summary);
Console.WriteLine(summary);

if (options.TryGetValue("post", out var endpoint))
{
    var scope = options.GetValueOrDefault("scope") ?? throw new InvalidOperationException("--post needs --scope.");
    var token = await WorkloadCredential.Shared.GetTokenAsync(new TokenRequestContext([scope]), CancellationToken.None);
    using var http = new HttpClient { BaseAddress = new Uri(endpoint.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(60) };
    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
    using var response = await http.PostAsJsonAsync("v1/health/reports", report, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    if (!response.IsSuccessStatusCode)
    {
        Console.Error.WriteLine($"The control plane refused the report: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return 3;
    }

    Console.WriteLine($"Reported to {endpoint}.");
}

var state = HealthReportRules.StateOf(report, now);
if (scanFailures > 0) return 4;
return options.GetValueOrDefault("fail-on", "failing") switch
{
    "never" => 0,
    "degraded" => state is HealthState.Degraded or HealthState.Failing ? 1 : 0,
    _ => state == HealthState.Failing ? 1 : 0,
};

// Runs Trivy on each listed image; returns how many scans failed.
static int Scan(Dictionary<string, string> options)
{
    var failed = 0;
    Directory.CreateDirectory(options["input"]);
    foreach (var line in File.ReadAllLines(options["images"]).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')))
    {
        var (name, reference) = line.Split('=', 2) is [var n, var r] ? (n.Trim(), r.Trim()) : throw new InvalidOperationException($"'{line}' is not <component>=<image>.");
        var output = Path.Combine(options["input"], $"{HealthKinds.Image}{ScanDirectory.Separator}{name}.json");
        var start = new System.Diagnostics.ProcessStartInfo(options.GetValueOrDefault("trivy", "trivy"))
        {
            ArgumentList = { "image", "--quiet", "--format", "json", "--output", output },
        };
        if (options.TryGetValue("ignore", out var ignore)) { start.ArgumentList.Add("--ignorefile"); start.ArgumentList.Add(ignore); }
        start.ArgumentList.Add(reference);
        using var trivy = System.Diagnostics.Process.Start(start)!;
        trivy.WaitForExit();
        if (trivy.ExitCode != 0) Console.Error.WriteLine($"Trivy could not scan {name} ({reference}): exit {trivy.ExitCode}.");
        failed += trivy.ExitCode == 0 ? 0 : 1;
    }

    return failed;
}

// Parses "<command> --name value ..."; null when the command or a required option is missing.
static Dictionary<string, string>? Parse(string[] args)
{
    if (args is not [("report" or "scan") and var command, .. var rest] || rest.Length % 2 != 0) return null;
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (var i = 0; i < rest.Length; i += 2)
    {
        if (!rest[i].StartsWith("--", StringComparison.Ordinal)) return null;
        options[rest[i][2..]] = rest[i + 1];
    }

    return options.ContainsKey("input") && options.ContainsKey("source") && (command == "report" || options.ContainsKey("images")) ? options : null;
}
