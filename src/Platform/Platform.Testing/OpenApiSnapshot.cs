using System.Text.Json;
using System.Text.Json.Nodes;

namespace Platform.Testing;

/// <summary>
/// Keeps a service's published OpenAPI description (<c>docs/api/openapi/&lt;service&gt;.json</c>) in step with its code:
/// a test fetches the description the service generates and compares it with the published file. Set
/// <c>UPDATE_OPENAPI=1</c> to rewrite the file after an intended API change, and commit it with the change.
/// </summary>
public static class OpenApiSnapshot
{
    // Relaxed escaping keeps the published files readable (they are documents, not HTML).
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Compares the generated description with the published one, or rewrites it when <c>UPDATE_OPENAPI=1</c>.
    /// </summary>
    /// <param name="client">Client of a service host started with <c>OpenApi:Enabled=true</c>.</param>
    /// <param name="service">Published file name, without the extension.</param>
    /// <returns>A task.</returns>
    /// <exception cref="InvalidOperationException">When the published description is missing or out of date.</exception>
    public static async Task VerifyAsync(HttpClient client, string service)
    {
        var generated = Normalize(await client.GetStringAsync("/openapi/v1.json"));
        var path = Path.Combine(RepositoryRoot(), "docs", "api", "openapi", $"{service}.json");
        if (Environment.GetEnvironmentVariable("UPDATE_OPENAPI") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, generated);
            return;
        }

        if (!File.Exists(path) || Normalize(File.ReadAllText(path)) != generated)
        {
            throw new InvalidOperationException(
                $"docs/api/openapi/{service}.json does not match the {service} API. If the change is intended, run the tests with UPDATE_OPENAPI=1 and commit the file.");
        }
    }

    private static string Normalize(string json) => (JsonNode.Parse(json) ?? new JsonObject()).ToJsonString(Indented).Replace("\r\n", "\n") + "\n";

    /// <summary>
    /// The repository root above the test binaries.
    /// </summary>
    /// <returns>Directory path.</returns>
    /// <exception cref="InvalidOperationException">When the tests run outside a checkout.</exception>
    public static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "McpGateway.slnx"))) return directory.FullName;
        }

        throw new InvalidOperationException("The repository root (McpGateway.slnx) was not found above the test binaries.");
    }
}
