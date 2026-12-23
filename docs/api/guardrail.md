# Guardrail API

The guardrail service runs the platform's content inspection in one place, shared by both gateways
([ADR-0015](../adr/0015-guardrail-component.md), service mode). The gateways can also run the same engine in
process (library mode); the findings are identical either way. The reference is
[`openapi/guardrail.json`](openapi/guardrail.json).

- **Audience:** `api://mcp-guardrail`. Callers need the `Guardrail.Inspect` role. In the reference deployment, only
  the two gateways' workload identities hold it.
- **No content leaves the service:** findings carry positions and kinds, never the matched text. The service does
  not log or store request content.

## Request and response

```json
POST /v1/inspect
{
  "traceId": "4bf92f3577b34da6a3ce929d0e0e4736",
  "packs": ["phi", "pci", "secrets"],
  "segments": [ { "index": 0, "text": "Member 00123456 asked about claim C-1" } ],
  "context": { "agent": "claims-assistant", "persona": "member", "tool": "claims_lookup", "riskTier": 2, "hook": "tool-result" }
}
```

```json
200 OK
{
  "findings": [ { "source": "phi", "kind": "member_id", "segment": 0, "start": 7, "length": 8, "action": "redact" } ],
  "unknownPacks": []
}
```

| Field | Meaning |
|---|---|
| `traceId` | The caller's trace, so the decision correlates with the call |
| `packs` | Detector packs to run; omitted runs the service's defaults. An unknown pack is listed in `unknownPacks` |
| `scanInjection` | Whether to scan for prompt injection (default on) |
| `safetyCategories` | Content-safety categories to score; omitted scores none |
| `segments` | Text to inspect, each with an index the findings refer to |
| `context` | Who and what the content belongs to; used for content-safety rules and for the decision event |
| `findings[].action` | `block`, `redact`, `flag` or `sample`, as configured for that kind |
| `findings[].score` | Model-based content-safety score, when a classifier is configured ([ADR-0019](../adr/0019-content-safety.md)) |

The gateway that called applies the actions: it blocks the call, redacts the spans, or flags the call in audit. The
guardrail service itself decides nothing beyond reporting findings.
