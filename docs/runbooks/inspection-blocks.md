# Inspection Block Spike

**Signal.** `InspectionBlockSpike`: more than 5% of tool results are blocked by response-path inspection (result-inspection).

**Impact.** Agents receive `inspection_blocked` instead of results. A spike usually means one of:

- a tool started returning data its grants do not cover (a genuine leak being stopped)
- a detector misfiring on a new data shape
- injected instructions appearing in results (an attack, or poisoned source data)

## Diagnose

1. Audit query: `GET /v1/audit/invocations?decision=deny&from=...`. Look at the blocked events' `inspectionViolations` (hook/kind counts, never content) and the tool and server.
2. Grouping by kind:
   - **`health-record/*`, `payment-card/pan`:** the tool returns sensitive data beyond its grant. Confirm with the server owner.
   - **`prompt-injection/*`:** the content contains instructions aimed at the model. Treat it as a security event.
   - **`*/scan-timeout`, `inspector/size-limit`:** results are pathological or very large.
3. Is it one tool, one server, or everything? Everything suggests a profile or detector change. Check recent config commits.

## Act

- **Genuine leak:** keep blocking. The server owner fixes the tool, or the contract owner widens the grant through the reviewed workflow if the data is legitimately needed.
- **Detector false positive:** add the sample to `tests/Gateway.UnitTests/Inspection/detector-corpus.json`, fix the pattern, and release. **Do not** lower a tool's mode: modes can only be tightened per tool, and lowering a profile mode is a compliance change ([profile-change.md](profile-change.md)).
- **Injection:** open a security incident and identify the source data. Consider retiring the server if it is compromised.

## Verify

The block ratio returns to baseline, and blocked events for the affected tool stop (or continue, if legitimate).

## Escalate

Security on-call for leaks and injection. The detector owner for false positives.
