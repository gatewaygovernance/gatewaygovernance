using System.Reflection;
using System.Text.Json;
using Platform.Audit;

namespace Platform.UnitTests;

/// <summary>
/// AU-F01: the published audit schema (<c>docs/schemas/audit-event.v1.schema.json</c>) and <see cref="AuditEvent"/>
/// agree, so a property cannot be added, renamed or removed in one without the other, and every event type is listed.
/// </summary>
public sealed class AuditSchemaContractTests
{
    private static readonly JsonElement Schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "audit-event.v1.schema.json"))).RootElement;

    /// <summary>The schema's properties are exactly the event's serialized properties.</summary>
    [Fact]
    public void Properties_Match()
    {
        var code = typeof(AuditEvent).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite)
            .Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name))
            .Order(StringComparer.Ordinal);
        var schema = Schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal);

        Assert.Equal(code, schema);
    }

    /// <summary>The schema version and every event type are published.</summary>
    [Fact]
    public void Versions_AndEventTypes_AreListed()
    {
        var types = typeof(AuditEventTypes).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetValue(null)!).Order(StringComparer.Ordinal);
        var listed = Schema.GetProperty("properties").GetProperty("eventType").GetProperty("enum").EnumerateArray().Select(e => e.GetString()!).Order(StringComparer.Ordinal);

        Assert.Equal(types, listed);
        Assert.Equal(AuditEvent.CurrentSchemaVersion, Schema.GetProperty("properties").GetProperty("schemaVersion").GetProperty("const").GetInt32());
    }
}
