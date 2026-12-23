using System.Reflection;
using McpServer.Sdk.Governance;

namespace McpServer.Sdk.Conformance;

/// <summary>
/// The release gate's scan of a connector assembly (MS-F10, MS-06, MS-G01, MS-I02, MS-I06, MS-14). A connector that
/// writes its own authentication or authorization, validates tokens itself, reaches a database, caches results, brings
/// a second MCP SDK, or leaves a tool without a verification example fails the gate. The scaffold's tests run it, so
/// the pipeline blocks the release.
/// </summary>
public static class ConnectorConformance
{
    /// <summary>Assemblies that mean the connector authenticates callers or validates tokens itself (MS-F10).</summary>
    private static readonly string[] OwnAuthentication =
    [
        "Microsoft.AspNetCore.Authentication.JwtBearer", "Microsoft.AspNetCore.Authentication.OpenIdConnect", "Microsoft.Identity.Web",
        "Microsoft.IdentityModel.JsonWebTokens", "Microsoft.IdentityModel.Tokens", "System.IdentityModel.Tokens.Jwt",
    ];

    /// <summary>Assembly name prefixes that mean direct database access to a system of record (MS-I02).</summary>
    private static readonly string[] DatabaseClients =
    [
        "Npgsql", "Microsoft.Data.SqlClient", "System.Data.SqlClient", "Microsoft.EntityFrameworkCore", "MongoDB.Driver",
        "Oracle.ManagedDataAccess", "MySql.Data", "MySqlConnector", "Dapper", "Microsoft.Azure.Cosmos",
    ];

    /// <summary>Assembly name prefixes that mean the connector caches or persists results (MS-14).</summary>
    private static readonly string[] Caches = ["StackExchange.Redis", "Microsoft.Extensions.Caching.StackExchangeRedis", "Microsoft.Extensions.Caching.SqlServer"];

    /// <summary>Base types and interfaces that mean the connector authenticates or authorizes on its own (MS-F10).</summary>
    private static readonly string[] OwnAuthorizationTypes =
    [
        "Microsoft.AspNetCore.Authentication.AuthenticationHandler`1", "Microsoft.AspNetCore.Authentication.IAuthenticationHandler",
        "Microsoft.AspNetCore.Authorization.IAuthorizationHandler", "Microsoft.AspNetCore.Authorization.IAuthorizationRequirement",
    ];

    /// <summary>
    /// Scans a connector.
    /// </summary>
    /// <param name="connector">The connector's assembly.</param>
    /// <param name="catalog">Its governed tools.</param>
    /// <returns>Violations; empty when the connector conforms.</returns>
    public static IReadOnlyList<string> Check(Assembly connector, ToolCatalog catalog)
    {
        var references = connector.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToList();
        var violations = new List<string>();
        violations.AddRange(references.Where(r => OwnAuthentication.Contains(r, StringComparer.Ordinal))
            .Select(r => $"MS-F10: references {r}; token validation and authorization are SDK primitives."));
        violations.AddRange(references.Where(r => DatabaseClients.Any(d => r.StartsWith(d, StringComparison.Ordinal)))
            .Select(r => $"MS-I02: references {r}; reach domain systems through their service APIs, not their databases."));
        violations.AddRange(references.Where(r => Caches.Any(c => r.StartsWith(c, StringComparison.Ordinal)))
            .Select(r => $"MS-14: references {r}; connectors do not cache tool results."));
        violations.AddRange(references.Where(IsOtherMcpSdk)
            .Select(r => $"MS-G01: references {r}; a second MCP SDK needs a deviation ADR."));

        foreach (var type in Types(connector))
        {
            foreach (var marker in OwnAuthorizationTypes.Where(m => Implements(type, m)))
            {
                violations.Add($"MS-F10: {type.FullName} implements {marker}; authentication, authorization and request handling are SDK primitives.");
            }
        }

        violations.AddRange(catalog.Tools.Where(t => string.IsNullOrWhiteSpace(t.Governance.Example))
            .Select(t => $"MS-I06: tool '{t.Name}' has no Example, so contract verification cannot exercise it."));
        return violations;
    }

    /// <summary>
    /// Returns whether a reference is an MCP SDK other than the approved one.
    /// </summary>
    private static bool IsOtherMcpSdk(string reference) =>
        reference.Contains("Mcp", StringComparison.OrdinalIgnoreCase)
        && !reference.StartsWith("ModelContextProtocol", StringComparison.Ordinal)
        && !reference.StartsWith("McpServer.Sdk", StringComparison.Ordinal);

    /// <summary>
    /// Returns whether a type derives from or implements a named type.
    /// </summary>
    private static bool Implements(Type type, string fullName)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            var name = current.IsGenericType ? current.GetGenericTypeDefinition().FullName : current.FullName;
            if (name == fullName) return true;
        }

        return type.GetInterfaces().Any(i => i.FullName == fullName);
    }

    /// <summary>
    /// Returns the loadable types of an assembly.
    /// </summary>
    private static IEnumerable<Type> Types(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.OfType<Type>();
        }
    }
}
