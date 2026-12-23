# ADR-0014: Gateway Telemetry in the Control-Plane Schema

**Status:** Accepted for build.
**Date:** 2026-11-06

## Context

This decision covers OB-F03, OB-F04, OB-I02, MG-I02, AU-02, OB-F06, OB-O02
and MS-F06. Today:

- **Spans:** the gateway emits one span per pipeline stage (`gateway.<Stage>`). Nothing records which agent, persona,
  server or tool a call was for, so a trace cannot answer "what did this agent do".
- **Metrics:** decisions and duration are counted, with the agent as the only dimension. There is no per-agent tool
  failure rate and no guardrail block rate.
- **Sampling:** every span is sampled or none is. Nothing guarantees that a denied call keeps its trace.
- **Errors:** reason codes exist in `GatewayErrorCodes.cs`, but no published contract groups them for clients.

This ADR was written during unattended work, under the standing instruction to choose the most secure option that
stays easy to maintain.

## Decision

### 1. One call span, named and attributed per the OTel conventions

The audit stage's span, which already encloses the whole request, becomes the call span. It is renamed
`{mcp.method.name} {target}`, for example `tools/call claims_lookup`.

| Attribute | Value |
|---|---|
| `mcp.method.name`, `mcp.session.id`, `mcp.protocol.version`, `jsonrpc.request.id` | OTel MCP conventions |
| `gen_ai.operation.name`, `gen_ai.tool.name` | `execute_tool` and the tool, on tool calls |
| `mcp_gateway.agent.id`, `.agent.environment`, `.persona` | From the effective policy and the subject token |
| `mcp_gateway.subject.pseudonym` | Keyed HMAC-SHA256 of the subject (decision 2) |
| `mcp_gateway.server.key`, `.server.version`, `.tool.schema_hash` | The pinned manifest hash |
| `mcp_gateway.data_classes` | The granted data classes of the capability |
| `mcp_gateway.decision`, `.reason`, `.outcome.class` | The audit decision, reason and its class (decision 4) |
| `mcp_gateway.inspection.outcome` | The result inspection outcome |
| `mcp_gateway.duration.gateway_ms`, `.duration.upstream_ms` | Time in the gateway and in backends |

*Reason:* one span carrying everything is cheaper to store and query than attributes spread over stage spans. The
stage spans stay for latency breakdown.

### 2. Subjects are pseudonymous, or absent

The subject is recorded only as a keyed HMAC-SHA256, truncated to 16 bytes of hex. The key comes from
`Telemetry:SubjectHmacKey`, a secret at least 32 bytes long that is mounted like other secrets.

- **Without a key the attribute is omitted.** The gateway logs a warning at startup.
- **The raw subject never appears in telemetry.** The audit event, which has its own retention and access controls,
  is unchanged.
- *Reason:* telemetry backends are broadly readable, and a stable pseudonym still lets operators correlate one user's
  calls.

### 3. Sampling keeps every audit-relevant and denied call

A gateway sampler records data-access calls (`tools/call`, `prompts/get`, `resources/read`) in full. Every other call
is sampled at `Telemetry:SampleRatio` (default 1.0).

- **Unsampled spans are still recorded.** They are recorded as `RecordOnly`, so the audit stage can upgrade a denied,
  throttled or failed call to sampled before it ends.
- **Lowering the ratio therefore never loses a denial.**

### 4. Error contract with four classes (MS-F06)

Every reason code belongs to exactly one class:

| Class | Meaning |
|---|---|
| `authorization` | Identity, grant, lifecycle, enforcement |
| `validation` | Request shape, schema, headers, inspection |
| `upstream` | Backend, credentials, manifests, bounds |
| `rate_limit` | Ceilings and subscription limits |

`GatewayReasonClasses` defines the mapping, and a test fails if any reason is unmapped.
[docs/api/error-contract.md](../api/error-contract.md) publishes it.

### 5. Per-agent metrics (OB-F06)

- `mcp_gateway.tool.calls` counts tool calls by agent, server, tool and outcome class, which gives the tool failure
  rate per agent.
- `mcp_gateway.guardrail.blocks` counts inspection blocks by agent and server.

## Consequences

- Traces and metrics can answer per-agent questions without reading the audit store.
- New configuration:
  - `Telemetry:SubjectHmacKey`, a secret.
  - `Telemetry:SampleRatio`.
- Dashboards and alerts can be keyed by outcome class instead of individual reasons.

## Implementation status

**Built (2026-11-06):**

- **Call span:** `CallTelemetry` (Gateway.Audit) writes the attributes onto the audit stage's span and renames it.
  `mcp.session.id` carries the session's hash, never the raw id.
- **Upstream time:** `BackendTransport` accumulates backend time in `GatewayTelemetry.UpstreamElapsedItem`.
- **Subject pseudonym:** `SubjectPseudonymizer` scopes pseudonyms per identity provider. A configured key shorter than
  32 bytes fails startup.
- **Sampling:** `GatewaySampler` (Gateway.Host) records unsampled traces as `RecordOnly`. `CallTelemetry` marks
  data-access, denied and failed calls, and their in-process ancestors, as sampled.
- **Error classes:** `GatewayReasonClasses`, with `TelemetryContractTests` checking that every reason is mapped.
- **Metrics:** `mcp_gateway.tool.calls` and `mcp_gateway.guardrail.blocks`.
