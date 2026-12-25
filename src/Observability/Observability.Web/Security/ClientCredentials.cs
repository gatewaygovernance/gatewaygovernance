using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Observability.Web.Hosting;

namespace Observability.Web.Security;

/// <summary>
/// How the UI proves itself at the token endpoint without a client secret: the workload identity's signed assertion.
/// </summary>
public static class ClientCredentials
{
    /// <summary>
    /// Adds the client assertion, re-read each time because the platform rotates it. Does nothing with a client secret.
    /// </summary>
    /// <param name="request">Token request.</param>
    /// <param name="ui">UI settings.</param>
    public static void AddAssertion(OpenIdConnectMessage request, UiOptions ui)
    {
        if (ui.ClientAssertionFile is not { Length: > 0 } file) return;
        request.ClientAssertionType = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";
        request.ClientAssertion = File.ReadAllText(file).Trim();
    }
}
