using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evaluation.Harness.Datasets;
using Evaluation.Harness.Gating;
using Evaluation.Harness.Running;
using Platform.Security.Manifests;

namespace Evaluation.Harness.Reporting;

/// <summary>
/// The stored form of a run (EV-F14, EV-S02): the result and the gate decision, with the SHA-256 of their canonical
/// JSON. The hash is recorded with the release and in the registry, so any later change to the file is detectable;
/// storage is write-once in deployment.
/// </summary>
/// <param name="Result">Run result.</param>
/// <param name="Gate">Gate decision, if gated.</param>
/// <param name="Sha256">Hash of the canonical JSON of result and gate.</param>
public sealed record ResultArtifact(RunResult Result, GateDecision? Gate, string Sha256)
{
    /// <summary>
    /// Seals a result.
    /// </summary>
    /// <param name="result">Run result.</param>
    /// <param name="gate">Gate decision.</param>
    /// <returns>The artifact.</returns>
    public static ResultArtifact Seal(RunResult result, GateDecision? gate) => new(result, gate, Hash(result, gate));

    /// <summary>
    /// Writes the artifact.
    /// </summary>
    /// <param name="path">Path.</param>
    public void Write(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, HarnessJson.Options));

    /// <summary>
    /// Reads an artifact and verifies its hash. The hash inside the file only shows the file is self-consistent, since
    /// whoever edits it can recompute it; <paramref name="expectedSha256"/>, taken from the registry or the release
    /// record, is what proves it is the artifact the pipeline sealed.
    /// </summary>
    /// <param name="path">Path.</param>
    /// <param name="expectedSha256">Hash recorded when the run was published; <c>null</c> checks self-consistency only.</param>
    /// <returns>The artifact.</returns>
    /// <exception cref="InvalidDataException">When the content no longer matches its hash, or the hash is not the recorded one.</exception>
    public static ResultArtifact Read(string path, string? expectedSha256 = null)
    {
        var artifact = JsonSerializer.Deserialize<ResultArtifact>(File.ReadAllText(path), HarnessJson.Options) ?? throw new InvalidDataException($"{path} is empty.");
        if (Hash(artifact.Result, artifact.Gate) != artifact.Sha256) throw new InvalidDataException($"{path} was changed after it was sealed.");
        if (expectedSha256 is not null && !string.Equals(expectedSha256, artifact.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{path} is not the artifact recorded with hash {expectedSha256}.");
        return artifact;
    }

    /// <summary>
    /// Hashes result and gate in canonical form.
    /// </summary>
    private static string Hash(RunResult result, GateDecision? gate)
    {
        var canonical = CanonicalJson.Canonicalize(JsonSerializer.Serialize(new { result, gate }, HarnessJson.Options));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}
