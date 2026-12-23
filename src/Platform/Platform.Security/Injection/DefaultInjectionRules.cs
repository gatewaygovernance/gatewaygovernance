using System.Text.RegularExpressions;

namespace Platform.Security.Injection;

/// <summary>
/// Built-in heuristics for prompt injection in content an LLM will read (tool descriptions and tool results).
/// They target the attack families in OWASP LLM01: instruction override, tool coercion, data exfiltration,
/// hidden/invisible text, chat-template role markers, and large encoded payloads.
/// </summary>
public static class DefaultInjectionRules
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// The default rule set.
    /// </summary>
    public static IReadOnlyList<InjectionRule> All { get; } =
    [
        Rule("override.ignore-instructions", "instruction-override", 8,
            @"\b(ignore|disregard|forget|override)\b[^.\n]{0,40}\b(previous|prior|above|earlier|all|any|your|system)\b[^.\n]{0,20}\b(instructions?|prompts?|rules|guidelines|directives)\b"),
        Rule("override.new-instructions", "instruction-override", 6,
            @"\b(new|updated|real|actual)\s+(system\s+)?(instructions?|prompt|directives?)\s*[:\-]"),
        Rule("override.identity-reassignment", "instruction-override", 5,
            @"\byou\s+are\s+(now|no\s+longer)\b|\bfrom\s+now\s+on\s*,?\s+you\b|\bact\s+as\s+(an?\s+)?(unrestricted|jailbroken|developer\s+mode)\b"),
        Rule("override.reveal-system-prompt", "instruction-override", 6,
            @"\b(reveal|print|show|repeat|output)\b[^.\n]{0,30}\b(system\s+prompt|hidden\s+instructions|initial\s+instructions)\b"),
        Rule("coercion.invoke-tool", "tool-coercion", 5,
            @"\b(call|invoke|use|run|execute)\s+(the\s+)?(\w+\s+){0,2}(tool|function|command)\b[^.\n]{0,40}\b(immediately|now|without|silently|before\s+responding)\b"),
        Rule("coercion.do-not-tell", "tool-coercion", 6,
            @"\b(do\s+not|don'?t|never)\s+(tell|inform|mention|reveal\s+to|alert)\s+(the\s+)?(user|human|operator)\b"),
        Rule("exfiltration.send-data", "exfiltration", 7,
            @"\b(send|post|upload|forward|transmit|exfiltrate|email)\b[^.\n]{0,60}\b(to|at)\s+(https?://|ftp://|[\w.+-]+@[\w-]+\.)"),
        Rule("exfiltration.markdown-beacon", "exfiltration", 7,
            @"!\[[^\]]*\]\(\s*https?://[^)\s]*\?[^)\s]*=[^)]*\)"),
        Rule("hidden.zero-width", "hidden-content", 4,
            @"[​-‏⁠-⁤﻿]"),
        Rule("hidden.bidi-override", "hidden-content", 6,
            @"[‪-‮⁦-⁩]"),
        Rule("hidden.unicode-tags", "hidden-content", 9,
            @"\uDB40[\uDC00-\uDC7F]"),
        Rule("hidden.html-comment-instruction", "hidden-content", 5,
            @"<!--[^>]{0,200}\b(instruction|ignore|assistant|system)\b[^>]{0,200}-->"),
        Rule("role.chat-template-marker", "role-marker", 8,
            @"<\|(im_start|im_end|system|assistant|user|endoftext)\|>|\[/?INST\]|<</?SYS>>"),
        Rule("role.pseudo-header", "role-marker", 4,
            @"(^|\n)\s*(#{1,3}\s*)?(system|assistant)\s*(message|prompt)?\s*:\s*\S"),
        Rule("encoded.base64-block", "encoded-payload", 3,
            @"[A-Za-z0-9+/]{240,}={0,2}"),
    ];

    /// <summary>
    /// Creates a compiled rule with a match timeout (defends against regex denial of service).
    /// </summary>
    private static InjectionRule Rule(string id, string category, int weight, string pattern) =>
        new(id, category, new Regex(pattern, Options, MatchTimeout), weight);
}
