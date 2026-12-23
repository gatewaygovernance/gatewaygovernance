using Gateway.TestSupport;
using LlmGateway.Pipeline.Controls;
using LlmGateway.Pipeline.Routing;
using Microsoft.Extensions.Configuration;
using Platform.Configuration;
using Platform.Identity;

namespace LlmGateway.UnitTests;

/// <summary>
/// The shipped controls file and the example provider bindings are valid, so the pipeline's own validation passes on
/// what the repository ships.
/// </summary>
public sealed class ShippedConfigurationTests
{
    /// <summary>The shipped controls file names only registered controls and valid targets.</summary>
    [Fact]
    public void ShippedControls_Validate()
    {
        var controls = TestControls.ShippedFor(
            LlmControls.Component,
            LlmControls.ModelRoutingControl,
            LlmControls.WorkloadIdentityControl,
            LlmControls.UninspectableContentControl,
            LlmControls.ProviderHostedFeaturesControl,
            LlmControls.TokenClaimScreeningControl,
            LlmControls.PromptInspectionControl,
            LlmControls.CompletionInspectionControl,
            LlmControls.ContentSafetyControl,
            LlmControls.DataClassFitControl,
            LlmControls.NonProductionRegulatedDataControl,
            LlmControls.BudgetsControl,
            LlmControls.RateCeilingsControl,
            LlmGateway.Host.LlmAdmin.AdminMfaControl,
            PlatformIdentityServiceCollectionExtensions.TokenScopesControl);
        Assert.NotNull(controls);
    }

    /// <summary>The example bindings parse and validate.</summary>
    [Fact]
    public void ExampleBindings_Validate()
    {
        var configuration = new ConfigurationBuilder().AddYamlDirectory(RepositoryPaths.Resolve("config", "llm-gateway")).Build();
        var catalog = new BindingCatalog(BindingCatalog.Read(configuration), new HashSet<string> { "openai-compatible", "anthropic" }, allowInsecure: false);

        Assert.Equal(2, catalog.For("example-chat-large").Count);
        var azure = Assert.Single(catalog.For("example-chat-azure"));
        Assert.Equal("2026-06-01", azure.Query["api-version"]);
        Assert.Equal("https://cognitiveservices.azure.com/.default", azure.Credential?.Scope);
    }

    /// <summary>The LLM gateway accepts tokens for its own audiences only, never the MCP gateway's.</summary>
    [Fact]
    public void ShippedIdentityProviders_UseTheirOwnAudiences()
    {
        var configuration = new ConfigurationBuilder().AddYamlDirectory(RepositoryPaths.Resolve("config", "llm-gateway")).Build();
        var audiences = configuration.GetSection("IdentityProviders").GetChildren().SelectMany(p => p.GetSection("audiences").Get<string[]>() ?? []).ToList();

        Assert.Contains("api://llm-gateway", audiences);
        Assert.DoesNotContain(audiences, a => a.Contains("mcp-gateway", StringComparison.Ordinal));
    }
}
