# MCP Specification Watch (MG-F03)

MG-F03 requires the gateway to track MCP specification revisions within one release cycle. This log records each revision, its impact assessment, and its adoption status.

**Process:**
1. The spec owner (gateway tech lead) checks for new revisions at every sprint start.
2. An impact assessment is due within 2 weeks of a new revision.
3. The revision is adopted within one release cycle.
4. The conformance suite (`tests/Gateway.IntegrationTests/SdkConformanceTests.cs`) pins each supported revision.

| Revision | Detected | Supported by gateway | Status |
|---|---|---|---|
| 2025-06-18 | baseline | Yes | Supported (previous) |
| 2025-11-25 | baseline | Yes | Supported (current default) |
| 2026-07-28 | 2026-10-03 | Yes | **Supported (preferred by modern clients); adopted 2026-10-04, [ADR-0009](adr/0009-mcp-2026-07-28.md)** |

## 2026-07-28: adoption (2026-10-04)

The revision was confirmed against the published specification and changelog before implementation. The decisions are
in [ADR-0009](adr/0009-mcp-2026-07-28.md). The published revision goes beyond the SDK-based assessment below.

**Additions found in the published revision:**

- **Results:** `resultType` on every result, and caching hints `ttlMs` / `cacheScope` on list results (SEP-2549).
- **Multi round-trip requests** (`input_required`, `inputRequests`, `requestState`) replace server-initiated requests.
- **Removed:**
  - `ping` and `logging/setLevel`;
  - the GET stream, replaced by `subscriptions/listen`;
  - SSE resumability.
- **Tool parameter headers:** `Mcp-Param-*` headers for parameters annotated `x-mcp-header`, validated against the
  body.
- **Error codes:** HeaderMismatch is `-32020`. The gateway's own codes were moved out of the reserved range
  `-32020..-32099`.
- **Origin validation** is a MUST, and is now enforced.

**Verification:**

- `ModernProtocolTests`, `MrtrTests`, `SubscriptionTests` and unit tests cover the new behavior.
- `SdkConformanceTests` pins the SDK client to 2026-07-28, 2025-11-25 and 2025-06-18, plus its default, which is now
  2026-07-28. It also covers an SDK-driven elicitation round trip.
- The k6 latency gate has a stateless mode, with p99 of 2.9 ms.

## 2026-07-28: impact assessment (2026-10-03, superseded by the adoption above)

**Source:** this assessment was inferred from the official C# SDK (`ModelContextProtocol` 2.2.0) documentation. Confirm it against the published specification before implementation starts.

**Key changes:**
- **SEP-2575, stateless protocol.** The `initialize` handshake and the session are removed. Every request instead carries `_meta` with `io.modelcontextprotocol/protocolVersion`, client info and client capabilities. `server/discover` replaces capability discovery, and an unsupported version returns error `-32022`.
- **`subscriptions/listen`** replaces `resources/subscribe`, and per-request log levels replace `logging/setLevel`.
- **Standard request headers:** `Mcp-Method` and `Mcp-Name`, with a header-mismatch error.
- **SEP-2106:** `outputSchema` may be any JSON Schema 2020-12 document. Earlier revisions required `type: object`.
- **SEP-2322 (MRTR):** multi-round-trip requests (input-required / handler suspension).

**Gateway impact:**

| Area | Impact | Plan |
|---|---|---|
| Transport | Accept requests without a session when `_meta` names a 2026-07-28+ version. Implement `server/discover`. Validate that `Mcp-Method`/`Mcp-Name` match the body. | New `DiscoverHandler`. `SessionStage` routes by protocol era. |
| Session binding (session-binding) | Stateless requests have no session to bind. Every request is still fully authenticated (dual token), which is the stronger control. | No session for 2026-07-28 clients. The binding test applies only to session-based revisions. |
| Backend client | Prefer `server/discover` with backends and fall back to `initialize`. | Mirror the SDK's probe-and-fallback behavior in `McpBackendClient`. |
| Policy / audit | Unchanged: the policy unit is still the agent identity and the tool. | None |
| Schema validation (Phase 5) | Must accept non-object output schemas. | The JSON Schema validator already handles any 2020-12 schema. |
| Registry catalog | `McpTool` currently requires object schemas. | Relax output-schema validation to "valid JSON Schema" when 2026-07-28 support lands. |

**Current interoperability:** verified by `SdkConformanceTests`. SDK 2.2 clients probe `server/discover`, get `Method not found` from the gateway, and fall back to `initialize` (2025-11-25), so existing agents keep working until adoption.

**Adoption target:** next release cycle, tracked as plan item 1.17 (done).
