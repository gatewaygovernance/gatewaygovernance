# MG-N01 Evidence: Gateway Latency Budget

**Requirement:** The gateway adds at most 50 ms at p99 per call, excluding guardrail inspection.
**Date:** 2026-10-03
**Commit:** Phase 2 milestone (see git log)
**Result:** **PASS.** p99 against the 50 ms budget:

- 2.1 ms with in-memory state
- 3.8 ms with Redis state
- 2.2 ms with token exchange (cache hit)
- 2.3 ms with inspection (flag) and audit
- 2.5 ms with fan-out across three servers
- 2.9 ms on the stateless MCP 2026-07-28 path (2.0 ms on the session path after dual-era support)

## Method

- **Harness:** [tools/Gateway.LoadHarness](../../tools/Gateway.LoadHarness). It runs the real gateway pipeline and replaces only the external dependencies:
  - **Real pipeline:** dual-token JWT validation, session binding, policy cache, enforcement check, tool authorization, distributed rate limiting, routing and credential forwarding.
  - **Replaced dependencies:** the IdPs (stub OIDC metadata and JWKS), the registry (fake policy source) and the backend (an instant in-process responder).
  - **What the numbers mean:** the measured latency is gateway processing plus loopback HTTP, which matches MG-N01's "excluding backend" framing.
- **Load:** [tests/load/gateway-latency.js](../../tests/load/gateway-latency.js) runs in k6 (`grafana/k6` container), with a constant 300 requests/s of authorized `tools/call` for 60 s (18,004 requests).
- **Threshold:** `http_req_duration{kind:call}` p(99) < 50 ms, with checks passing on > 99.9% of calls.
- **Host:** a developer workstation (Windows 11, Docker Desktop), using a Release build of .NET 10.0.401.

## Results

| State store | p50 | p95 | p99 | max | Failed checks | Summary |
|---|---|---|---|---|---|---|
| In-memory | 1.07 ms | 1.71 ms | **2.10 ms** | 55.8 ms | 0 | [json](mg-n01-k6-summary-inmemory.json) |
| Redis 7 (container) | 1.96 ms | 3.05 ms | **3.83 ms** | 61.2 ms | 0 | [json](mg-n01-k6-summary-redis.json) |

The max values come from JIT warm-up in the first seconds of the run, and they are outside the p99.

## Token exchange (plan item 3.15)

Same harness and load, with the server set to `credentialForwarding: token-exchange`, so every call goes through `TokenExchangeForwardingStrategy` and the in-process exchanged-token cache (ADR-0002). The stub IdP token endpoint runs in process. The cache-miss runs disable the cache (`TokenExchange:MaxCacheTtl=0`), so every call performs an exchange.

| Scenario | p50 | p95 | p99 | max | Failed checks | Summary |
|---|---|---|---|---|---|---|
| Exchange, cache hit (in-memory state) | 1.05 ms | 1.69 ms | **2.18 ms** | 69.2 ms | 0 | [json](mg-n01-k6-summary-exchange-hit.json) |
| Exchange, cache miss, instant IdP | 1.10 ms | 1.70 ms | **2.10 ms** | 64.8 ms | 0 | [json](mg-n01-k6-summary-exchange-miss-0.json) |
| Exchange, cache miss, IdP delay 25 ms | 30.88 ms | 39.37 ms | **41.21 ms** | 147.3 ms | 0 | [json](mg-n01-k6-summary-exchange-miss-25.json) |

- **Cache hit:** within the 50 ms budget with a wide margin. The cache adds no measurable cost over passthrough (2.10 ms).
- **Cache miss:** the gateway's own exchange overhead is also negligible. Total latency is dominated by the IdP's token endpoint. Windows timer resolution rounds the 25 ms delay up to about 31 ms.
- **Production implication:** cache-miss p99 depends on the IdP. It is reported separately, as ADR-0002 requires, and is not part of the gateway budget. Each agent session needs one exchange per (subject token, actor token, audience, scope), and later calls are cache hits, so misses are a small fraction of traffic.

## Inspection and audit (Phase 4 exit gate)

Same harness and load, with response-path inspection and auditing active:

- **Inspection:** the healthcare profile set's detector packs (`health-record` block, `common-pii` flag) plus the prompt-injection scanner.
- **Audit:** one audit event per request through the fail-closed sink.
- **Workload:** the backend's result contains an e-mail address, so every call takes the **flag** path. Each call is inspected, flagged, alerted (deduplicated) and audited.

| Scenario | p50 | p95 | p99 | max | Failed checks | Summary |
|---|---|---|---|---|---|---|
| Inspection (flag) + audit, in-memory state | 1.11 ms | 1.75 ms | **2.33 ms** | 102.3 ms | 0 | [json](mg-n01-k6-summary-inspection-flag.json) |

Inspection plus audit adds about 0.2 ms at p99 over the Phase 2 baseline (2.10 ms), within plan item 4.8's 1 ms allowance for audit. The gate stays green with `flag` mode, as the Phase 4 exit gate requires.

## Fan-out (plan item 5.9)

The harness grants three tools on three different servers (`HARNESS_FANOUT=1`), and k6 rotates calls across them (`TOOLS=claims_lookup,formulary_search,member_contact`). Every call runs:

- manifest verification (one `tools/list` per server per verification period)
- input schema validation
- inspection
- audit
- routing to that server's backend session

| Scenario | p50 | p95 | p99 | max | Failed checks | Summary |
|---|---|---|---|---|---|---|
| Fan-out across 3 servers, in-memory state | 1.14 ms | 1.82 ms | **2.48 ms** | 282.4 ms | 0 | [json](mg-n01-k6-summary-fanout.json) |

The max value comes from first-session setup: one backend `initialize` and one manifest verification per server, at warm-up.

## MCP 2026-07-28 (plan item 1.17, 2026-10-04)

`PROTOCOL=stateless` makes k6 send stateless requests. Each request carries the per-request `_meta` fields and the
mirrored headers (`MCP-Protocol-Version`, `Mcp-Method`, `Mcp-Name`, `Mcp-Param-ClaimId`). Every request is validated,
authenticated and authorized on its own, with no session. The gateway calls the instant backend statelessly too, after
one `server/discover` probe. The session path was re-measured on the same build.

| Scenario | p50 | p95 | p99 | max | Failed checks | Summary |
|---|---|---|---|---|---|---|
| Stateless (2026-07-28), in-memory state | 1.07 ms | 1.74 ms | **2.91 ms** | 881.3 ms | 0 | [json](mg-n01-k6-summary-stateless.json) |
| Session (2025-11-25), dual-era build, in-memory state | 1.01 ms | 1.59 ms | **1.98 ms** | 896.0 ms | 0 | [json](mg-n01-k6-summary-session-dual-era.json) |

- **The stateless overhead** (about 0.9 ms at p99) is per-request metadata and header validation and the result
  shaping, in place of the session lookup.
- **The max values** come from warm-up in the first seconds of each run (JIT, plus the backend protocol probe on the
  stateless run) and lie outside the p99.

## Defect found and fixed

The first run (in-memory state) had 1 failed request out of 18,003. The cause was concurrent requests on the same session mutating a shared session object in `InMemorySessionStore`; the Redis store was never affected. The fix makes the in-memory store save and return serialized copies, matching Redis semantics. The rerun recorded zero failures.

## Gate

The script is the CI regression gate from Phase 2 onward. k6 exits non-zero when the threshold is crossed. Production sign-off should repeat the run on AKS against Azure Cache for Redis, with Kong in path, at target RPS.
