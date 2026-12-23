using Registry.Contracts.People;
using Registry.Contracts.Personas;

namespace Registry.ConfigApplier;

/// <summary>
/// Applies <c>config/personas/*.yaml</c> (ADR-0012 decision 1): each persona is upserted by id; owners are resolved by
/// e-mail to registered people. Personas are applied before contracts, which target them.
/// </summary>
/// <param name="client">Registry client.</param>
/// <param name="options">Applier options.</param>
internal sealed class PersonaConfigApplier(RegistryClient client, ApplierOptions options)
{
    /// <summary>
    /// Applies every persona file.
    /// </summary>
    /// <param name="files">Parsed files by name.</param>
    /// <param name="log">Progress output.</param>
    /// <returns>A task that completes when every persona is applied.</returns>
    public async Task ApplyAsync(IReadOnlyList<(string Name, PersonaFileDocument Document)> files, TextWriter log)
    {
        var personas = files.SelectMany(f => f.Document.Personas.Select(p => (File: f.Name, Persona: p))).ToList();
        foreach (var duplicate in personas.GroupBy(p => p.Persona.Id).Where(g => g.Count() > 1))
        {
            throw new InvalidOperationException($"Persona '{duplicate.Key}' is defined in more than one place: {string.Join(", ", duplicate.Select(d => $"personas/{d.File}.yaml"))}.");
        }

        List<PersonResponse> people = options.DryRun ? [] : await client.SendAsync<List<PersonResponse>>(HttpMethod.Get, "/v1/persons");
        foreach (var (_, persona) in personas)
        {
            if (options.DryRun)
            {
                log.WriteLine($"[plan] define persona '{persona.Id}' ({persona.Audience}, {persona.Status})");
                continue;
            }

            var owner = persona.OwnerEmail is null
                ? null
                : people.FirstOrDefault(p => string.Equals(p.Email, persona.OwnerEmail, StringComparison.OrdinalIgnoreCase))
                  ?? throw new InvalidOperationException($"Owner '{persona.OwnerEmail}' of persona '{persona.Id}' is not registered.");
            var request = new PersonaRequest(
                persona.Name,
                persona.Audience,
                persona.IdentityProvider,
                persona.Assurance is { } a ? new AssuranceDto(a.Ial, a.Aal, a.Fal) : null,
                persona.RegulatedCategories,
                owner?.Id,
                persona.ReviewBy is null ? null : DateOnly.ParseExact(persona.ReviewBy, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                persona.Status);
            var result = await client.SendAsync<PersonaResponse>(HttpMethod.Put, $"/v1/personas/{persona.Id}", request);
            log.WriteLine($"[applied] persona '{result.Id}' {result.Status}{(result.Usable ? string.Empty : " (not usable)")}");
        }
    }
}
