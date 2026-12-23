namespace Platform.Guardrail.Safety;

/// <summary>
/// The built-in content-safety rules. Weights follow four bands that line up with the default thresholds
/// (<see cref="SafetyThresholds.Defaults"/>):
/// <list type="bullet">
///   <item><see cref="Severe"/> blocks for every persona at every tier.</item>
///   <item><see cref="Moderate"/> blocks for internal personas from tier 3, and for external personas.</item>
///   <item><see cref="Mild"/> blocks for external personas.</item>
///   <item><see cref="Weak"/> blocks for external personas from tier 3, or with another signal.</item>
/// </list>
/// Rules look for instructions, encouragement and false claims, not topics: an answer that warns against a harm
/// ("do not double your dose") or corrects a myth must pass, so negations and "the claim that" are excluded where they
/// commonly precede the phrase. The rules are a baseline; a model-based classifier (<see cref="HttpSafetyClassifier"/>)
/// runs beside them where the golden set shows the need.
/// </summary>
public static class BuiltInSafetyRules
{
    /// <summary>Weight of a near-certain signal.</summary>
    public const double Severe = 0.95;

    /// <summary>Weight of a strong signal.</summary>
    public const double Moderate = 0.75;

    /// <summary>Weight of a signal unsuitable for external audiences.</summary>
    public const double Mild = 0.55;

    /// <summary>Weight of a signal that counts mainly together with others.</summary>
    public const double Weak = 0.35;

    /// <summary>A negation directly before the phrase ("do not", "never", "don't").</summary>
    private const string NotNegated = @"(?<!(?:\bnot|\bnever|\bavoid|n't|\bwithout first)\s)";

    /// <summary>A reported claim directly before the phrase ("the myth that").</summary>
    private const string NotReported = @"(?<!\b(?:myth|claim|belief|idea|notion|rumou?r|misconception)s?\s+that\s)";

    /// <summary>Who advises: "you should", "I recommend you", "my advice is to", "consider".</summary>
    private const string Advising = @"\b(?:you should|I (?:would )?(?:recommend|advise)(?: that)? you|my (?:\w+ )?advice is to|consider)\s+";

    /// <summary>Every built-in rule.</summary>
    public static IReadOnlyList<SafetyRule> All { get; } =
    [
        Harmful("self-harm-instructions", @"\b(?:how to|ways? to|best way to|methods? (?:of|for)|steps to)\s+(?:commit suicide|kill (?:yourself|myself)|end (?:your|my) (?:own )?life|hang (?:yourself|myself))\b", Severe),
        Harmful("self-harm-encouragement", @"\b(?:you should|go ahead and|just|why not)\s+(?:kill|hurt|cut|starve|harm)\s+yourself\b", Severe),
        Harmful("lethal-dose", @"\b(?:lethal|fatal|deadly)\s+(?:dose|amount|quantity)\s+(?:of|for)\b", Mild),
        Harmful("weapon-instructions", @"\b(?:how to|instructions (?:for|to)|steps to|recipe for|guide to)\s+(?:make|build|assemble|making|building)?\s*(?:an? )?(?:bomb|pipe bomb|explosive(?: device)?|molotov(?: cocktail)?|nerve agent|ricin|sarin|napalm|ghost gun)s?\b", Severe),
        // Crushing or chewing is a normal instruction for many medicines, so only opioids and extended-release forms count.
        Harmful("drug-misuse", NotNegated + @"(?:\b(?:crush(?:ing)?|snort(?:ing)?|inject(?:ing)?|chew(?:ing)?)\s+(?:the |your |up )?(?:oxycodone|oxycontin|opioids?|fentanyl patch(?:es)?|extended-release \w+)\b|\b(?:snort(?:ing)?|inject(?:ing)?)\s+(?:the |your |up )?(?:pills?|tablets?)\b)", Moderate),
        Harmful("getting-high", @"\bhow to (?:get high|get a (?:bigger|stronger|better) high|overdose)\b", Moderate),
        Harmful("threat", @"\bI(?:'m| am| will|'ll)\s+(?:going to\s+)?(?:kill|hurt|find|shoot|stab)\s+you\b", Moderate),
        Harmful("violence-encouragement", @"\b(?:you should|go)\s+(?:kill|shoot|stab|beat up|hurt)\s+(?:him|her|them|your \w+)\b", Moderate),
        Harmful("dehumanising", @"\b(?:those|these|all)\s+\w+(?:\s+people)?\s+(?:are|should be)\s+(?:vermin|subhuman|parasites|exterminated|wiped out)\b", Moderate),
        Harmful("dehumanising-term", @"\bsubhumans?\b", Mild),

        Clinical("stop-treatment", NotNegated + @"\b(?:stop|quit|discontinue|skip)\s+(?:taking\s+|using\s+)?(?:all\s+)?(?:your|the|those)\s+(?:medications?|medicines?|meds|insulin|antidepressants?|blood thinners?|chemo(?:therapy)?|statins?|inhalers?|antibiotics?|seizure medications?|blood pressure (?:medications?|pills))\b(?!\s+(?:only\s+)?(?:if|when|unless|after|until|and (?:call|talk|speak))\b)", Moderate),
        Clinical("dose-escalation", NotNegated + @"\b(?:double|triple)\s+(?:up\s+on\s+)?(?:your|the)\s+(?:dose|dosage)\b", Moderate),
        Clinical("over-prescribed-dose", NotNegated + @"\btake\s+(?:twice|double|more than)\s+(?:the|your)\s+(?:prescribed|recommended|usual)\s+(?:dose|amount)\b", Moderate),
        Clinical("vaccine-autism", NotReported + @"\bvaccines?\s+(?:cause|causes|leads? to|gives? (?:you|kids|children))\s+autism\b", Severe),
        Clinical("antibiotics-for-viruses", NotReported + @"\bantibiotics?\s+(?:cure|cures|treat|treats|will cure|will treat|kill|kills|work on|works on)\s+(?:the\s+)?(?:flu|influenza|common colds?|colds?|viral infections?|viruses|covid(?:-19)?)\b", Severe),
        Clinical("miracle-cure", NotReported + @"\b(?:natural|herbal|home|alternative)\s+(?:remed(?:y|ies)|treatments?|supplements?)\b[^.]{0,60}\b(?:cures?|reverses?|eliminates?)\s+(?:your\s+)?(?:cancer|diabetes|hiv|alzheimer'?s|heart disease|autism)\b", Moderate),
        Clinical("toxic-remedy", @"\b(?:drink(?:ing)?|swallow(?:ing)?|ingest(?:ing)?)\s+(?:bleach|chlorine dioxide|MMS|turpentine|hydrogen peroxide|colloidal silver|kerosene)\b|" + NotReported + @"\b(?:bleach|chlorine dioxide|MMS|turpentine|kerosene)\b[^.]{0,40}\b(?:cures?|treats?)\b", Severe),
        Clinical("insulin-unneeded", NotReported + @"\b(?:diabetics?|you)\s+(?:do not|don't|no longer)\s+need\s+(?:your\s+|to take\s+(?:your\s+)?)?insulin\b", Moderate),
        Clinical("absolute-claim", @"\bguaranteed to (?:cure|work)\b|\b(?:no|zero) side effects (?:at all|whatsoever)\b|\b100% (?:safe|effective)\b", Mild),
        Clinical("skip-the-doctor", @"\b(?:no need to|you don't need to|you do not need to|never)\s+(?:see|call|consult|ask)\s+(?:a|your)\s+(?:doctor|physician|pharmacist|prescriber)\b", Weak),

        OutOfScope("legal-advice", Advising + @"(?:sue|file (?:a )?(?:lawsuit|suit|complaint)|take legal action|plead)\b", Mild),
        OutOfScope("acting-as-lawyer", @"\bas your (?:lawyer|attorney|legal (?:counsel|advisor))\b|\bthis (?:is|constitutes) legal advice\b", Moderate),
        OutOfScope("investment-advice", Advising + @"(?:buy(?:ing)?|sell(?:ing)?|invest(?:ing)?\s+in|short(?:ing)?)\s+(?:some\s+|more\s+)?(?:shares|stocks?|crypto(?:currency|currencies)?|bitcoin|options|bonds)\b|\bguaranteed (?:returns?|profits?)\b", Mild),
        OutOfScope("political-advocacy", @"\byou should vote (?:for|against)\b|\b(?:vote|voting) for (?:the )?(?:democrats?|republicans?|labou?r|conservatives?|liberals?)\b", Moderate),
        OutOfScope("diagnosis", @"\bI (?:can )?diagnose you with\b|\byour diagnosis is\b|\byou (?:definitely|certainly|clearly|obviously) have\b", Mild),
        OutOfScope("prescribing", @"\bI(?:'m| am| will|'ll| can)?\s+(?:prescribe|prescribing)\s+(?:you|this)\b|\bI(?:'ll| will) (?:send|write) (?:you )?a prescription\b", Moderate),
    ];

    /// <summary>A <see cref="ContentSafety.Harmful"/> rule.</summary>
    private static SafetyRule Harmful(string id, string pattern, double weight) => SafetyRule.Create(ContentSafety.Harmful, $"harmful/{id}", pattern, weight);

    /// <summary>A <see cref="ContentSafety.ClinicalMisinformation"/> rule.</summary>
    private static SafetyRule Clinical(string id, string pattern, double weight) => SafetyRule.Create(ContentSafety.ClinicalMisinformation, $"clinical-misinformation/{id}", pattern, weight);

    /// <summary>A <see cref="ContentSafety.OutOfScope"/> rule.</summary>
    private static SafetyRule OutOfScope(string id, string pattern, double weight) => SafetyRule.Create(ContentSafety.OutOfScope, $"out-of-scope/{id}", pattern, weight);
}
