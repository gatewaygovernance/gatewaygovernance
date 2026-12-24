using System.Security.Cryptography.X509Certificates;

namespace Gateway.Routing.Backend;

/// <summary>
/// Creates the primary HTTP handler for backend calls, attaching the gateway's mTLS client certificate.
/// </summary>
public static class BackendHttpHandlerFactory
{
    /// <summary>
    /// Builds the handler.
    /// </summary>
    /// <param name="options">Backend options.</param>
    /// <param name="requireMutualTls">Whether backend-mtls is enforced (present the client certificate).</param>
    /// <returns>The handler.</returns>
    public static HttpMessageHandler Create(BackendOptions options, bool requireMutualTls)
    {
        options.Validate(requireMutualTls);
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AllowAutoRedirect = false,
            AutomaticDecompression = System.Net.DecompressionMethods.None,
        };

        if (requireMutualTls)
        {
            var password = Environment.GetEnvironmentVariable(options.ClientCertificatePasswordVariable);
            var certificate = X509CertificateLoader.LoadPkcs12FromFile(options.ClientCertificatePath!, password);
            handler.SslOptions.ClientCertificates = [certificate];
        }

        return handler;
    }
}
