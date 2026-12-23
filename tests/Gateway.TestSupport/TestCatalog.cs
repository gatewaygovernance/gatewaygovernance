using Platform.Security.Manifests;
using Platform.Policy;

namespace Gateway.TestSupport;

/// <summary>
/// The test backend's tools, defined once: the in-process MCP servers advertise exactly these definitions and test
/// policies pin their real manifest hashes, as registration would.
/// </summary>
public static class TestCatalog
{
    /// <summary>Claim lookup. Its <c>claimId</c> is mirrored into the <c>Mcp-Param-ClaimId</c> header on modern revisions.</summary>
    public static CatalogToolDto ClaimsLookup { get; } = Tool("claims_lookup", "Looks up a pharmacy claim by claim number.", "claimId", ["claims"], headerName: "ClaimId");

    /// <summary>Formulary search.</summary>
    public static CatalogToolDto FormularySearch { get; } = Tool("formulary_search", "Returns the formulary tier for a drug code.", "ndc", ["formulary"]);

    /// <summary>Member profile (leaks a date of birth).</summary>
    public static CatalogToolDto MemberProfile { get; } = Tool("member_profile", "Returns a member's eligibility.", "memberId", ["eligibility"]);

    /// <summary>Member contact details.</summary>
    public static CatalogToolDto MemberContact { get; } = Tool("member_contact", "Returns how to reach a member.", "memberId", ["eligibility"]);

    /// <summary>Card transaction (includes a card number).</summary>
    public static CatalogToolDto CardTransaction { get; } = Tool("card_transaction", "Returns a card transaction.", "transactionId", ["card-transaction"]);

    /// <summary>Claim status with a structured result (output schema validation).</summary>
    public static CatalogToolDto ClaimStatus { get; } = Tool(
        "claim_status",
        "Returns a claim's adjudication status.",
        "claimId",
        ["claims"],
        """{"type":"object","properties":{"status":{"type":"string","enum":["paid","denied","pending"]}},"required":["status"],"additionalProperties":false}""");

    /// <summary>Every tool the test backends serve.</summary>
    public static IReadOnlyList<CatalogToolDto> All { get; } = [ClaimsLookup, FormularySearch, MemberProfile, MemberContact, CardTransaction, ClaimStatus];

    /// <summary>A prompt that summarizes a claim (one required argument).</summary>
    public static CatalogPromptDto SummarizeClaim { get; } = Prompt("summarize_claim", "Summarizes a claim for a pharmacist.", ["claims"], new PromptArgumentDto("claimId", "Claim number.", true));

    /// <summary>A prompt drafting member outreach (one optional argument).</summary>
    public static CatalogPromptDto MemberOutreach { get; } = Prompt("member_outreach", "Drafts a note to a member.", ["eligibility"], new PromptArgumentDto("tone", null, false));

    /// <summary>Every prompt the test backends serve.</summary>
    public static IReadOnlyList<CatalogPromptDto> Prompts { get; } = [SummarizeClaim, MemberOutreach];

    /// <summary>Claim records, one per claim number (template).</summary>
    public static CatalogResourceDto ClaimRecord { get; } = Resource("claim_record", null, "claims://claims/{claimId}", ["claims"]);

    /// <summary>The current formulary (static).</summary>
    public static CatalogResourceDto Formulary { get; } = Resource("formulary_current", "formulary://formulary/current", null, ["formulary"]);

    /// <summary>Member records (template; contents include a date of birth).</summary>
    public static CatalogResourceDto MemberRecord { get; } = Resource("member_record", null, "members://members/{memberId}", ["eligibility"]);

    /// <summary>Every resource and template the test backends serve.</summary>
    public static IReadOnlyList<CatalogResourceDto> Resources { get; } = [ClaimRecord, Formulary, MemberRecord];

    /// <summary>
    /// Returns a tool by name.
    /// </summary>
    /// <param name="name">Tool name.</param>
    /// <returns>The tool.</returns>
    public static CatalogToolDto Get(string name) => All.Single(t => t.Name == name);

    /// <summary>
    /// A tool with one required string argument, pinned by its real manifest hash.
    /// </summary>
    /// <param name="name">Name.</param>
    /// <param name="description">Description.</param>
    /// <param name="argument">Argument name.</param>
    /// <param name="dataClasses">Data classes.</param>
    /// <param name="outputSchema">Output schema, if any.</param>
    /// <param name="headerName">When set, the argument is mirrored into <c>Mcp-Param-{headerName}</c> (<c>x-mcp-header</c>).</param>
    /// <returns>The catalog entry.</returns>
    public static CatalogToolDto Tool(string name, string description, string argument, string[] dataClasses, string? outputSchema = null, string? headerName = null)
    {
        var header = headerName is null ? string.Empty : ",\"x-mcp-header\":\"" + headerName + "\"";
        var schema = "{\"type\":\"object\",\"properties\":{\"" + argument + "\":{\"type\":\"string\",\"maxLength\":64" + header + "}},\"required\":[\"" + argument + "\"],\"additionalProperties\":false}";
        return new CatalogToolDto(name, description, schema, outputSchema, dataClasses, dataClasses, $"{name}.read", true, ToolManifestHash.Compute(name, description, schema, outputSchema));
    }

    /// <summary>
    /// A prompt pinned by its real manifest hash.
    /// </summary>
    /// <param name="name">Name.</param>
    /// <param name="description">Description.</param>
    /// <param name="dataClasses">Data classes.</param>
    /// <param name="arguments">Arguments.</param>
    /// <returns>The catalog entry.</returns>
    public static CatalogPromptDto Prompt(string name, string description, string[] dataClasses, params PromptArgumentDto[] arguments) =>
        new(name, description, arguments, dataClasses, dataClasses, $"{name}.read", true,
            PromptManifestHash.Compute(name, description, arguments.Select(a => new PromptArgumentManifest(a.Name, a.Description, a.Required))));

    /// <summary>
    /// A resource or template pinned by its real manifest hash.
    /// </summary>
    /// <param name="name">Name.</param>
    /// <param name="uri">Static URI.</param>
    /// <param name="template">URI template.</param>
    /// <param name="dataClasses">Data classes.</param>
    /// <returns>The catalog entry.</returns>
    public static CatalogResourceDto Resource(string name, string? uri, string? template, string[] dataClasses)
    {
        const string description = "A governed test resource.";
        const string mimeType = "text/plain";
        return new CatalogResourceDto(name, uri, template, description, mimeType, dataClasses, dataClasses, $"{name}.read", true,
            ResourceManifestHash.Compute(name, uri, template, description, mimeType));
    }
}
