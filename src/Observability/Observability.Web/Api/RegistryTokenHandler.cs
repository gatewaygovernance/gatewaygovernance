using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication;
using Observability.Web.Security;

namespace Observability.Web.Api;

/// <summary>
/// Adds the signed-in user's registry token to every registry call. A session without one never reaches the registry:
/// the identity provider refused it, usually because the user has no registry role.
/// </summary>
/// <param name="accessor">HTTP context accessor.</param>
public sealed class RegistryTokenHandler(IHttpContextAccessor accessor) : DelegatingHandler
{
    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (accessor.HttpContext is not { } context || await context.GetTokenAsync(RegistryToken.Name) is not { } token)
            return new HttpResponseMessage(HttpStatusCode.Forbidden) { RequestMessage = request };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await base.SendAsync(request, cancellationToken);
    }
}
