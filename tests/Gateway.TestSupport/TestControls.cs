using Microsoft.Extensions.Configuration;
using Platform.Controls;
using Platform.Controls.Loading;
using Platform.Controls.Model;

namespace Gateway.TestSupport;

/// <summary>
/// Builds a gateway <see cref="IControls"/> from controls-file YAML, as the host would at startup.
/// </summary>
public static class TestControls
{
    /// <summary>
    /// Validates YAML for the gateway and returns the controls; fails the test on any error.
    /// </summary>
    /// <param name="yaml">Controls file body (without the <c>component</c> line).</param>
    /// <param name="definitions">Controls under test.</param>
    /// <returns>The controls.</returns>
    public static IControls From(string yaml, params ControlDefinition[] definitions) =>
        Build("mcp-gateway", new ControlsFile("mcp-gateway.yaml", ControlsFile.Parse("component: mcp-gateway\n" + yaml, "mcp-gateway.yaml"), "test"), definitions);

    /// <summary>
    /// Validates the gateway's shipped controls file (<c>config/controls/mcp-gateway.yaml</c>).
    /// </summary>
    /// <param name="definitions">Controls under test.</param>
    /// <returns>The controls.</returns>
    public static IControls Shipped(params ControlDefinition[] definitions) => ShippedFor("mcp-gateway", definitions);

    /// <summary>
    /// Validates a component's shipped controls file (<c>config/controls/{component}.yaml</c>).
    /// </summary>
    /// <param name="component">Component name.</param>
    /// <param name="definitions">Controls under test.</param>
    /// <returns>The controls.</returns>
    public static IControls ShippedFor(string component, params ControlDefinition[] definitions) =>
        Build(component, ControlsFile.Read(RepositoryPaths.Resolve("config", "controls"), component), definitions);

    /// <summary>
    /// Validates a controls file as a production gateway would.
    /// </summary>
    private static IControls Build(string component, ControlsFile file, ControlDefinition[] definitions)
    {
        var input = new ControlsInput(
            component, "test", "Production", false, definitions, file, new ConfigurationBuilder().Build(), ProfileControlRules.None, 90, DateTimeOffset.UtcNow);
        var result = ControlSetBuilder.Build(input, TimeProvider.System);
        return result.Set ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Errors));
    }
}
