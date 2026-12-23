namespace Platform.Controls.Model;

/// <summary>
/// A named target a control can be overridden for (ADR-0011 decision 5).
/// </summary>
/// <param name="Kind">Target kind (see <see cref="ControlTargetKinds"/>).</param>
/// <param name="Name">Target name: agent id or principal, server key, identity provider id.</param>
public sealed record ControlTarget(string Kind, string Name)
{
    /// <summary>
    /// An agent target.
    /// </summary>
    /// <param name="name">Agent id or identity principal.</param>
    /// <returns>The target.</returns>
    public static ControlTarget Agent(string name) => new(ControlTargetKinds.Agents, name);

    /// <summary>
    /// An MCP server target.
    /// </summary>
    /// <param name="key">Catalog server key.</param>
    /// <returns>The target.</returns>
    public static ControlTarget Server(string key) => new(ControlTargetKinds.Servers, key);

    /// <summary>
    /// An identity provider target.
    /// </summary>
    /// <param name="id">Identity provider id.</param>
    /// <returns>The target.</returns>
    public static ControlTarget Provider(string id) => new(ControlTargetKinds.Providers, id);

    /// <summary>
    /// A model target.
    /// </summary>
    /// <param name="key">Registry model catalog key.</param>
    /// <returns>The target.</returns>
    public static ControlTarget Model(string key) => new(ControlTargetKinds.Models, key);

    /// <inheritdoc />
    public override string ToString() => $"{Kind}/{Name}";
}

/// <summary>
/// Target kinds as written under <c>overrides</c> in a controls file.
/// </summary>
public static class ControlTargetKinds
{
    /// <summary>Registered agents.</summary>
    public const string Agents = "agents";

    /// <summary>MCP servers in the catalog.</summary>
    public const string Servers = "servers";

    /// <summary>Identity providers.</summary>
    public const string Providers = "providers";

    /// <summary>Models in the registry catalog (ADR-0017).</summary>
    public const string Models = "models";
}
