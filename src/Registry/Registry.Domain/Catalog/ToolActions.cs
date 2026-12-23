namespace Registry.Domain.Catalog;

/// <summary>
/// Action values for the risk action axis, from the strongest action a tool can take (ADR-0012 decision 4, ADR-0013).
/// </summary>
public static class ToolActions
{
    /// <summary>Reads only.</summary>
    public const string Read = "read";

    /// <summary>Changes state, safely repeatable.</summary>
    public const string Write = "write";

    /// <summary>Changes state and may not be safely repeated or undone, or undeclared.</summary>
    public const string Irreversible = "irreversible";
}
