# LG-N01 Evidence: LLM Gateway Latency Budget

**Requirement:** The LLM gateway adds at most 50 ms at p99 per call, excluding model and guardrail time; time to first
token overhead is measured for streaming.
**Date:** 2026-11-07
**Result:** **PASS.** p99 1.61 ms at a constant 300 calls/s, against the 50 ms budget. Prompt and completion
inspection in library mode are included.

## Method

- **Harness:** [tools/LlmGateway.LoadHarness](../../tools/LlmGateway.LoadHarness). It runs the real pipeline and
  replaces only the external dependencies:
  - **Real pipeline:** workload-token validation (EB-02 scopes), policy from a policy file, enforcement, request
    validation, routing with the LG-02 model check, PL-03 rate ceilings (set high, still evaluated), budgets,
    prompt and completion inspection, audit and telemetry, masked JSON logs.
  - **Replaced dependencies:** the IdP (stub OIDC metadata and JWKS) and the model provider (an instant in-process
    responder). Budgets and shared state are in memory, so the environment is `staging`; Postgres and Redis latency
    are the dependencies' own, measured with them.
- **Load:** [tests/load/llm-gateway-latency.js](../../tests/load/llm-gateway-latency.js) in k6, a constant 300
  chat completions/s for 60 s (17,993 calls). k6 shares the harness container's network namespace, so Docker Desktop's
  port forwarding is not in the measurement.
- **Threshold:** `http_req_duration{kind:call}` p(99) < 50 ms, with checks passing on > 99.9 % of calls.
- **Host:** a developer workstation (Windows 11, Docker Desktop, 8 vCPU to the container), Release build, .NET 10.

## Results

| Scenario | p50 | p95 | p99 | max | Failed checks | Summary |
|---|---|---|---|---|---|---|
| Library guardrail, memory budgets and state | 0.48 ms | 0.95 ms | **1.61 ms** | 258 ms | 0 | [json](lg-n01-k6-summary-library.json) |

The harness also reports the server-side view (`/harness/requests`): p50 0.24 ms, p95 0.59 ms, p99 1.11 ms. Per stage,
`/harness/stages` showed identity (token validation) as the largest cost at about 0.2–0.3 ms, then prompt inspection at
about 0.1 ms. The max is JIT warm-up in the first seconds.

## Defect found and fixed

The first runs failed: p99 1.8 s, and throughput stalled near 180 calls/s with the CPU idle. The cause was in both
gateways. ASP.NET makes a lone authentication scheme the default, and each gateway's only scheme is its admin JWT. So
the authentication middleware validated every agent request against the admin issuer, and every call queued behind
that issuer's metadata fetch. In production that is wasted work on every call, and an outage of the admin IdP would
have slowed all agent traffic. The fix (`AdminSchemes.KeepOffTheDataPlane`) suppresses the automatic default. Admin
endpoints still authenticate through their policy's scheme. `AdminScheme_IsNotTheDefault` guards both gateways.

## Not measured here

- **Streaming time to first token:** the instant provider answers whole. The span records `llm_gateway.duration.ttft_ms`
  per call, so TTFT overhead is read from real traffic.
- **Guardrail service mode:** adds one network hop to the guardrail service, outside the budget by the requirement's
  definition.
