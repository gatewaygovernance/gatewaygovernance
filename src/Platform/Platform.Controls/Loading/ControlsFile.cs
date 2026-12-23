using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Platform.Controls.Loading;

/// <summary>
/// A controls file read from disk: the parsed document and the hash reported as evidence of what was deployed.
/// </summary>
/// <param name="Path">File path.</param>
/// <param name="Document">Parsed document.</param>
/// <param name="Sha256">Lower-case hex SHA-256 of the file's bytes.</param>
public sealed record ControlsFile(string Path, ControlsDocument Document, string Sha256)
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .Build();

    /// <summary>
    /// Reads a controls file. A path to a directory reads <c>{directory}/{component}.yaml</c>.
    /// </summary>
    /// <param name="path">File or directory.</param>
    /// <param name="component">Component name, used to find the file in a directory.</param>
    /// <returns>The file.</returns>
    /// <exception cref="ControlsConfigurationException">When the file is missing or is not a valid controls document.</exception>
    public static ControlsFile Read(string path, string component)
    {
        var file = Directory.Exists(path) ? System.IO.Path.Combine(path, $"{component}.yaml") : path;
        if (!File.Exists(file)) throw new ControlsConfigurationException([$"Controls file '{file}' does not exist."]);

        var bytes = File.ReadAllBytes(file);
        return new ControlsFile(file, Parse(Encoding.UTF8.GetString(bytes), file), Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    /// <summary>
    /// Parses controls YAML. Unknown keys are errors, so a typo cannot silently do nothing.
    /// </summary>
    /// <param name="text">YAML text.</param>
    /// <param name="source">Name used in error messages.</param>
    /// <returns>The document (an empty file is an empty document).</returns>
    /// <exception cref="ControlsConfigurationException">When the YAML is malformed or has unknown keys.</exception>
    public static ControlsDocument Parse(string text, string source)
    {
        try
        {
            return Deserializer.Deserialize<ControlsDocument?>(text) ?? new ControlsDocument();
        }
        catch (YamlException ex)
        {
            throw new ControlsConfigurationException(
                [string.Create(CultureInfo.InvariantCulture, $"{source}: line {ex.Start.Line}, column {ex.Start.Column}: {ex.InnerException?.Message ?? ex.Message}")]);
        }
    }
}
