# ADR-0028: OCSF for the SIEM Stream

**Status:** Accepted and built.
**Date:** 2026-11-12

## Context

- Audit events use the platform's own schema, `audit-event.v1` ([audit schema](../api/audit-schema.md)). It is
  versioned and published, but no SIEM knows it, so each adopter has to write a parser before a SIEM can normalize it.
- ADR-0006 left the SIEM format open. The original scope named CEF or LEEF for one SIEM; the detection pack already
  maps LLM gateway events to OCSF classes, but only as a table.
- The stack is vendor-neutral: the format should not tie adopters to one SIEM.

## Decision

1. **The SIEM sink can write OCSF 1.9.0.** `Siem:Format` is `Native` (default) or `Ocsf`. With `Ocsf`, each event the
   sink sends (Event Hubs or the HTTPS webhook) is one OCSF event (`Platform.Audit.Ocsf.OcsfEvent`).
2. **The audit record stays native.** A fail-closed sink refuses any other format: the audit store, its archive, the
   KQL detections and `GET /v1/audit/invocations` keep using `audit-event.v1`. OCSF is a view for the SIEM, not a
   second system of record.
3. **One audit event, one OCSF event, in the class that describes it best:**

   | Audit event | OCSF class |
   |---|---|
   | A refused credential (`token_invalid`, `issuer_not_trusted`, `credential_invalid`, ...) | Authentication (3002), Logon, Unauthorized |
   | A guardrail decision, an inspection outcome other than passed, a blocked prompt or completion, data sent outside its classification | Detection Finding (2004) |
   | `registry.change`, `identity.lifecycle` | Entity Management (3004): Create, Update or Delete |
   | Everything else (tool and model calls, server calls, context and control-plane access, controls) | API Activity (6003) |

   Every event carries the `security_control` profile (action and disposition). Model calls and agents use
   `ai_operation` (`ai_agent`, `ai_model`), and API Activity carries the trace id in `trace` (profile `trace`) as well
   as in `metadata.correlation_uid`.
4. **Nothing is lost, nothing is added.** Fields with no OCSF attribute stay under `unmapped` with their
   `audit-event.v1` names (data classes, persona, token usage, cost, inspection counts, chain hash, ...). The event is
   as content-free as the audit record.
5. **Conformance is tested against the official schema.** The JSON Schemas of the four classes, exported from
   schema.ocsf.io for 1.9.0 with the three profiles, are vendored with the unit tests. Every event type and decision
   path is validated against them in CI.
6. **Not CEF or LEEF.** Both are flat key=value formats that lose lists and maps (data classes, inspection counts).
   A collector that accepts only one of them can convert OCSF; the platform does not emit them.

## Consequences

- A SIEM that normalizes to OCSF (for example Amazon Security Lake through a forwarder) needs no parser. Microsoft
  Sentinel normalizes to ASIM instead, and on Azure it can query the audit store directly with KQL, so `Native` stays
  the right choice there.
- A new audit field appears in `unmapped` automatically. Giving it a real OCSF attribute is a change to the mapper and
  its tests.
- Moving to a later OCSF version means re-exporting the schemas and updating `OcsfEvent.SchemaVersion`.
