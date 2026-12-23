using System.Text.Json;
using McpServer.Sdk.Governance;
using ModelContextProtocol.Client;

namespace McpServer.Sdk.Testing;

/// <summary>
/// The outcome of exercising one tool.
/// </summary>
/// <param name="Tool">Tool name.</param>
/// <param name="Passed">Whether the call succeeded with a structured result.</param>
/// <param name="Problem">Why it failed, if it did.</param>
public sealed record ContractCheck(string Tool, bool Passed, string? Problem);

/// <summary>
/// The contract-verification entry point (MS-I06): exercises every declared tool through the production code path,
/// with its declared example, under the identity the client was connected with (the harness identity in
/// non-production). The evaluation harness and the gateway conformance suite call it against a deployed connector;
/// the scaffold's tests call it in-process.
/// </summary>
public static class ContractVerifier
{
    /// <summary>
    /// Verifies every tool in the catalog.
    /// </summary>
    /// <param name="client">A client connected as the harness identity.</param>
    /// <param name="catalog">The connector's governed tools.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One result per tool.</returns>
    public static async Task<IReadOnlyList<ContractCheck>> VerifyAsync(McpClient client, ToolCatalog catalog, CancellationToken cancellationToken = default)
    {
        var listed = (await client.ListToolsAsync(cancellationToken: cancellationToken)).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var results = new List<ContractCheck>();
        foreach (var tool in catalog.Tools.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            results.Add(await CheckAsync(client, tool, listed, cancellationToken));
        }

        return results;
    }

    /// <summary>
    /// Exercises one tool.
    /// </summary>
    private static async Task<ContractCheck> CheckAsync(McpClient client, ToolDescriptor tool, IReadOnlySet<string> listed, CancellationToken cancellationToken)
    {
        if (!listed.Contains(tool.Name)) return new(tool.Name, false, "not listed for the harness identity");
        if (tool.Governance.Example is not { } example) return new(tool.Name, false, "no example declared");

        var arguments = JsonSerializer.Deserialize<Dictionary<string, object?>>(example)!;
        try
        {
            var result = await client.CallToolAsync(tool.Name, arguments, cancellationToken: cancellationToken);
            return result.IsError == true ? new(tool.Name, false, "the tool returned an error")
                : result.StructuredContent is null ? new(tool.Name, false, "no structured result")
                : new(tool.Name, true, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(tool.Name, false, ex.Message);
        }
    }
}
