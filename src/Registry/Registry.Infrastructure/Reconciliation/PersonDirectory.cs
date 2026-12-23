using Azure.Core;
using Microsoft.Graph;
using Microsoft.Graph.Models.ODataErrors;

namespace Registry.Infrastructure.Reconciliation;

/// <summary>
/// A person's account as the directory knows it.
/// </summary>
public enum PersonAccountState
{
    /// <summary>The account exists and can sign in.</summary>
    Enabled,

    /// <summary>The account exists but is disabled.</summary>
    Disabled,

    /// <summary>The directory has no such account (deleted).</summary>
    NotFound,
}

/// <summary>
/// Reads people's accounts from the identity directory, so a sponsor's departure is found even when no deactivation
/// event reached the registry (SP-03).
/// </summary>
public interface IPersonDirectory
{
    /// <summary>
    /// Looks up one account.
    /// </summary>
    /// <param name="subject">The person's id in the directory.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The account's state.</returns>
    Task<PersonAccountState> FindAsync(string subject, CancellationToken cancellationToken);
}

/// <summary>
/// Microsoft Graph person directory: <c>GET /users/{id}</c> (application permission <c>User.Read.All</c>).
/// </summary>
/// <param name="credential">Workload identity credential.</param>
public sealed class GraphPersonDirectory(TokenCredential credential) : IPersonDirectory
{
    /// <inheritdoc />
    public async Task<PersonAccountState> FindAsync(string subject, CancellationToken cancellationToken)
    {
        using var graph = new GraphServiceClient(credential, ["https://graph.microsoft.com/.default"]);
        try
        {
            var user = await graph.Users[subject].GetAsync(request => request.QueryParameters.Select = ["id", "accountEnabled"], cancellationToken);
            return user?.AccountEnabled == true ? PersonAccountState.Enabled : PersonAccountState.Disabled;
        }
        catch (ODataError error) when (error.ResponseStatusCode == 404)
        {
            return PersonAccountState.NotFound;
        }
    }
}
