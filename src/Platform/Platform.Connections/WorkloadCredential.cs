using Azure.Core;
using Azure.Identity;

namespace Platform.Connections;

/// <summary>
/// The process's Azure credential for data-plane connections: workload identity in AKS, the developer's sign-in
/// locally. One instance, so tokens are cached across connections.
/// </summary>
public static class WorkloadCredential
{
    private static readonly Lazy<TokenCredential> Instance = new(() => new DefaultAzureCredential());

    /// <summary>The shared credential.</summary>
    public static TokenCredential Shared => Instance.Value;
}
