# ADR-0018: Logging and Audit Completeness

**Status:** Accepted and built.
**Date:** 2026-11-07

## Context

The logging requirements span audit and detection (AU, TD), the control plane (CP), agent observability (OB), the LLM
gateway (LG-I03, LG-05, LG-06) and enforcement points (EP-I01). Each requirement that falls on a built component (both gateways, the registry, the guardrail) was
checked against the code. These were the gaps:

| Req | Gap found |
|---|---|
| AU-I01 | `AuditSourceSilent` read `sink="audit"`, but the sink label is `Audit`, so it could never fire. It also covered only the MCP gateway, and nothing noticed the directory's audit feed stopping. |
| AU-01 | Credential issuance failures and class promotion were not identity events. A lifecycle event that changed no entity was skipped by the save and never reached the trail. |
| AU-I02, AU-N01 | No documented archive retrieval or drill. No evidence for the 5-minute, 0.01 % delivery target; ADX batched for up to 5 minutes by default. |
| EP-I01, AU-02 | Trace context reached MCP servers only through the default HTTP handler, which a custom handler drops. |
| OB-F02, OB-F06 | LLM spans lacked sampling parameters, prompt version, fallback flag, cached tokens and cost; there was no fallback metric. |
| LG-06 | Nothing detected a provider changing the model behind a pinned version. |
| OB-O02 | Calls for external personas that touch no data could be sampled out. |
| LG-05, OB-I03, CP-02 | Application logs were written to be content-free, but nothing stopped sensitive data that reached a message (such as a dependency's exception text) from leaving the process. |

## Decision

1. **Mask every application log line.** The guardrail's built-in detector packs mask log messages, string attributes
   and exceptions before export: an OTLP processor ahead of the exporter, and a JSON console formatter for container
   output, with trace and span ids so a log links to its trace (LG-I03, CP-I04). It is always on: since the security
   audit of 2026-11 every platform host refuses `Telemetry:RedactLogs=false`, attributes that are not strings are masked
   through their text, and log scopes are not exported because they cannot be masked. The detectors are validated
   patterns, so ids, statuses and timestamps pass through unchanged.
2. **Audit silence is detected per source.** `AuditSourceSilent` matches either case of the sink label and covers both
   gateways. `DirectoryEventsSilent` fires when the directory forwarder that once called the registry goes quiet for
   24 hours.
3. **Every identity event reaches the trail.** `credential.issue_failed` and `promoted` are lifecycle events, and a
   lifecycle event with no entity change is chained like any other.
4. **Delivery has evidence.** ADX seals batches within 30 seconds. `AuditDeliveryLatency()` and `AuditDeliveryCounts()`
   measure latency and loss against each source's delivered counter. Archive retrieval is documented, with quarterly
   and monthly drills in the [DR guide](../operations/disaster-recovery.md).
5. **Trace context is injected explicitly** on every outbound gateway call (`TraceContextPropagation`), to MCP servers
   and model providers alike.
6. **LLM spans carry the OB-F02 fields.** These are the sampling parameters, cached input tokens, cost, the fallback
   flag (`llm_gateway.fallback`, also `failedOver` on the audit event, with a `llm_gateway.fallbacks` counter), and the
   prompt version the agent declares in `X-Prompt-Version`. The prompt version must be a short identifier, so the
   header cannot carry data.
7. **Silent model changes are a detection.** DET-012 alerts when a binding answers with an `upstreamModel` it has not
   reported in 30 days, or when more than 5 % of a model's calls fall back.
8. **External-persona traffic is always kept.** Policies carry each persona's audience, and the MCP gateway samples
   every call for an external persona.

## Coverage after this change

| Req | Where it is met |
|---|---|
| AU-F01 | One `audit-event.v1` schema for both gateways, the guardrail decisions they emit and the registry trail; contract test. MCP servers adopt it through the SDK (later). |
| AU-I01 | `AuditSourceSilent` (both gateways), `RegistryAuditExportStalled`, `ReconciliationStale`, `DirectoryEventsSilent`, and the detection health query |
| AU-I02 | Write-once archive for the composed retention; retrieval procedure and quarterly drill |
| AU-O01 | `Registry.DetectionOwner` owns the detections and is separate from identity administration (SP-06) |
| AU-N01 | Fail-closed sinks, durable transport, 30-second batching; latency and loss functions, monthly evidence |
| AU-01 | Gateway, guardrail and LLM events; registry trail with every identity event, including issuance failure and promotion |
| AU-02, CP-F01, EP-I01 | One trace id across the LLM gateway, the MCP gateway and MCP servers; model version, upstream model, tools, guardrail decisions and subject on the events |
| AU-03, TD-01 | DET-001 to DET-012 (KQL, with Sigma where it can express them) |
| TD-02, TD-03 | Red-team suite and incident runbooks |
| OB-F02 to OB-F06 | Gateway spans and per-agent metrics (ADR-0014, ADR-0017 and this ADR) |
| OB-I02, OB-I04, OB-A01 | Gateways emit spans without agent changes; audit goes once to the SIEM, and the trace links it by trace id |
| OB-O02 | Data access, denials, failures and external personas are always sampled |
| OB-S01, OB-F05 | Content capture only through the contract workflow, and redacted (ADR-0017 decision 8) |
| LG-05, OB-I03, CP-02 | Prompt and completion inspection, content-free audit, and masked application logs |
| LG-06 | Model version pinned and recorded per request; DET-012 |

**Not in these components:** the observability backend's own rows (OB-F07 to OB-F15, OB-I05, OB-I06, OB-O01, OB-O03,
OB-O04 storage, OB-S02 content-view logging, CP-05 trace access), evaluation and the agent SDK. They
belong to the control plane and come with it. The gateways already emit what those rows consume.

## Consequences

- Log lines that contain card numbers, government ids, health identifiers, emails or phone numbers are masked. A
  support engineer who needs one goes to the system of record, not the logs.
- Console output is JSON. Log shippers that parsed the plain console format need the JSON parser.
- `X-Prompt-Version` values that are not short identifiers are refused with `request_invalid`.
