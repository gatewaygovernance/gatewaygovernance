namespace McpServer.Sdk.Governance;

/// <summary>
/// De-identification by default (GR-07): the property is a direct identifier of a person (a member id, a name, a date
/// of birth, an address). The connector removes it, at any depth, unless the caller may re-identify: the token carries
/// the connector's PHI-class re-identification scope (<see cref="ConnectorOptions.ReidentificationScope"/>), and the
/// persona's grant acknowledges the identifier's data class, which the tool must declare. A non-PHI agent therefore
/// receives de-identified results without any code in the tool.
/// </summary>
/// <param name="dataClass">The identifier's data class; the tool must list it among its data classes.</param>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
public sealed class IdentifierAttribute(string dataClass) : Attribute
{
    /// <summary>The identifier's data class.</summary>
    public string DataClass { get; } = dataClass;
}
