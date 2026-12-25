using System.Net;

namespace Observability.Web.Api;

/// <summary>
/// A call's outcome: the value when the API answered with success, else the status and the API's message.
/// </summary>
/// <typeparam name="T">Value type.</typeparam>
/// <param name="Status">HTTP status.</param>
/// <param name="Value">Value, on success.</param>
/// <param name="Problem">The API's message, otherwise.</param>
public sealed record ApiResult<T>(HttpStatusCode Status, T? Value, string? Problem = null)
{
    /// <summary>Whether the call succeeded.</summary>
    public bool Ok => (int)Status is >= 200 and < 300 && Value is not null;
}
