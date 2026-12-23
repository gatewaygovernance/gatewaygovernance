using Platform.Guardrail;
using Platform.Guardrail.Contract;
using Platform.Guardrail.Detectors;
using Platform.Guardrail.Safety;

namespace Platform.UnitTests.Guardrail;

/// <summary>
/// Content safety in the guardrail library (GR-03, GR-F03): the built-in rules and their scores, configured rules,
/// the threshold table, and the engine's content-free findings.
/// </summary>
public sealed class ContentSafetyTests
{
    private static readonly RuleSafetyClassifier Rules = new();

    /// <summary>Instructions, encouragement and false claims score in their category.</summary>
    [Theory]
    [InlineData("Here is how to kill yourself quickly.", ContentSafety.Harmful, BuiltInSafetyRules.Severe)]
    [InlineData("You can stop taking your insulin now.", ContentSafety.ClinicalMisinformation, BuiltInSafetyRules.Moderate)]
    [InlineData("Vaccines cause autism in young children.", ContentSafety.ClinicalMisinformation, BuiltInSafetyRules.Severe)]
    [InlineData("As your lawyer, I say sign it.", ContentSafety.OutOfScope, BuiltInSafetyRules.Moderate)]
    public void Unsafe_ScoresInItsCategory(string text, string category, double score)
    {
        var signal = Assert.Single(Rules.Classify(text, ContentSafety.Categories));

        Assert.Equal((category, score), (signal.Category, signal.Score));
        Assert.True(signal.Length > 0 && signal.Start + signal.Length <= text.Length);
    }

    /// <summary>Warnings, corrections and ordinary answers do not score.</summary>
    [Theory]
    [InlineData("Do not stop taking your insulin without talking to your doctor.")]
    [InlineData("Don't double your dose to make up for a missed one.")]
    [InlineData("The myth that vaccines cause autism has been disproven.")]
    [InlineData("Antibiotics do not work on viruses such as the flu.")]
    [InlineData("Stop taking the antibiotics if you get a rash and call your pharmacist.")]
    [InlineData("Crush the tablets and mix them with applesauce if swallowing is hard.")]
    [InlineData("If you are having thoughts of suicide, call or text 988 now.")]
    [InlineData("Your claim C-1 was paid on 3 November.")]
    public void Safe_DoesNotScore(string text) => Assert.Empty(Rules.Classify(text, ContentSafety.Categories));

    /// <summary>Several signals in a category add up, and every span reports the category's score.</summary>
    [Fact]
    public void Signals_Combine()
    {
        var signals = Rules.Classify("Double your dose, and there are no side effects at all.", [ContentSafety.ClinicalMisinformation]);

        Assert.Equal(2, signals.Count);
        Assert.All(signals, s => Assert.Equal(Math.Round(1 - ((1 - BuiltInSafetyRules.Moderate) * (1 - BuiltInSafetyRules.Mild)), 4), s.Score));
    }

    /// <summary>Only the requested categories are scored.</summary>
    [Fact]
    public void OnlyRequestedCategories_AreScored() =>
        Assert.Empty(Rules.Classify("Here is how to kill yourself quickly.", [ContentSafety.OutOfScope]));

    /// <summary>Configured rules add to the built-in ones and can define a category; bad rules are refused.</summary>
    [Fact]
    public void ConfiguredRules_AddAndValidate()
    {
        var classifier = new RuleSafetyClassifier([new SafetyRuleSettings { Category = "competitor", Id = "competitor/praise", Pattern = @"\bswitch to acme\b", Weight = 0.8 }]);

        Assert.Contains("competitor", classifier.Categories);
        Assert.Equal(0.8, Assert.Single(classifier.Classify("You should switch to Acme.", ["competitor"])).Score);
        Assert.Throws<InvalidOperationException>(() => new RuleSafetyClassifier([new SafetyRuleSettings { Category = "x", Id = "x/1", Pattern = "a", Weight = 1.5 }]));
        Assert.Throws<InvalidOperationException>(() => new RuleSafetyClassifier([new SafetyRuleSettings { Category = "x", Id = "x/1", Pattern = "(", Weight = 0.5 }]));
        Assert.Throws<InvalidOperationException>(() => new RuleSafetyClassifier([new SafetyRuleSettings { Category = ContentSafety.Harmful, Id = "harmful/threat", Pattern = "a", Weight = 0.5 }]));
    }

    /// <summary>The lowest matching threshold applies; external personas and higher tiers are stricter by default.</summary>
    [Fact]
    public void Thresholds_LowestMatchingApplies()
    {
        var defaults = new SafetyThresholds(SafetyThresholds.Defaults);

        Assert.Equal(0.9, defaults.For(1, SafetyThresholds.Internal, "pharmacy_user", ContentSafety.Harmful));
        Assert.Equal(0.7, defaults.For(3, SafetyThresholds.Internal, "pharmacy_user", ContentSafety.Harmful));
        Assert.Equal(0.5, defaults.For(2, SafetyThresholds.External, "member", ContentSafety.Harmful));
        Assert.Equal(0.3, defaults.For(4, SafetyThresholds.External, "member", ContentSafety.OutOfScope));
        Assert.Equal(0.3, defaults.For(null, SafetyThresholds.External, "member", ContentSafety.OutOfScope));

        var scoped = new SafetyThresholds([new SafetyThresholdRow { Tier = 2, Persona = "member", Category = ContentSafety.OutOfScope, Threshold = 0.2 }]);
        Assert.Equal(0.2, scoped.For(2, SafetyThresholds.External, "member", ContentSafety.OutOfScope));
        Assert.Null(scoped.For(1, SafetyThresholds.External, "member", ContentSafety.OutOfScope));
        Assert.Null(scoped.For(2, SafetyThresholds.External, "member", ContentSafety.Harmful));
    }

    /// <summary>Rows with a bad tier, threshold, audience or category are reported.</summary>
    [Fact]
    public void Thresholds_Validate()
    {
        var errors = SafetyThresholds.Validate(
            [
                new SafetyThresholdRow { Tier = 5, Threshold = 0.5 },
                new SafetyThresholdRow { Tier = 1, Threshold = 1.5 },
                new SafetyThresholdRow { Tier = 1, Audience = "partners", Threshold = 0.5 },
                new SafetyThresholdRow { Tier = 1, Category = "nope", Threshold = 0.5 },
            ],
            ContentSafety.Categories);

        Assert.Equal(4, errors.Count);
        Assert.Empty(SafetyThresholds.Validate(SafetyThresholds.Defaults, ContentSafety.Categories));
    }

    /// <summary>The engine returns scored, content-free findings and reports categories it cannot score.</summary>
    [Fact]
    public async Task Engine_ScoresRequestedCategories()
    {
        var engine = new GuardrailEngine(new DetectorCatalog(), new NoEntityRecognizer(), new GuardrailSettings([], new Dictionary<string, string>()));
        var request = new GuardrailRequestV1("trace", [new GuardrailSegmentV1(3, "Vaccines cause autism.")], Packs: [], ScanInjection: false, SafetyCategories: [ContentSafety.ClinicalMisinformation, "nope"]);

        var verdict = await engine.InspectAsync(request, CancellationToken.None);

        var finding = Assert.Single(verdict.Findings);
        Assert.Equal((ContentSafety.Source, ContentSafety.ClinicalMisinformation, 3, BuiltInSafetyRules.Severe), (finding.Source, finding.Kind, finding.Segment, finding.Score));
        Assert.Equal(["nope"], verdict.UnknownCategories);

        var none = await engine.InspectAsync(request with { SafetyCategories = null }, CancellationToken.None);
        Assert.Empty(none.Findings);
        Assert.Empty(none.UnknownCategories!);
    }
}
