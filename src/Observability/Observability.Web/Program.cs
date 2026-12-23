using Observability.Web.Hosting;

namespace Observability.Web;

/// <summary>
/// Control-plane UI entry point. A namespaced class rather than top-level statements, so it does not clash with the
/// control-plane API's <c>Program</c> where tests host both.
/// </summary>
internal static class Program
{
    /// <summary>
    /// Runs the UI.
    /// </summary>
    /// <param name="args">Arguments.</param>
    /// <returns>A task.</returns>
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.AddControlPlaneUi();

        var app = builder.Build();
        app.UseControlPlaneUi();
        await app.RunAsync();
    }
}
