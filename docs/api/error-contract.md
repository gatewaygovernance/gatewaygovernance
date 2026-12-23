# Gateway Error Contract

MS-F06, [ADR-0014](../adr/0014-gateway-telemetry.md) decision 4. When the gateway refuses or cannot complete a call,
the JSON-RPC error carries a stable machine-readable reason in `error.data.reason`. Every reason belongs to exactly one
class, so a client can decide what to do from the class alone. The class is also the `mcp_gateway.outcome.class` span
attribute and the `outcome` dimension of `mcp_gateway.tool.calls`. A reason not listed here is classed `internal`.

Keep this file in step with `GatewayReasonClasses.cs`. A unit test fails if any reason in `GatewayReasons` is unmapped.

| Class | What the client should do |
|---|---|
| `authorization` | Do not retry. Fix the identity, the grant or the agent's lifecycle state first. |
| `validation` | Do not retry unchanged. Fix the request. |
| `upstream` | Retry later with backoff. The gateway or a dependency failed, and nothing partial was returned. |
| `rate_limit` | Retry after `Retry-After`. |

## `authorization`

| Reason | Meaning |
|---|---|
| `actor_token_missing` | Actor token missing. |
| `subject_token_missing` | Subject token missing. |
| `token_invalid` | A token failed validation. |
| `issuer_not_trusted` | The token issuer is not trusted for the presented role. |
| `token_replayed` | A token was replayed: a single-use assertion presented twice, or a token bound to a different agent. |
| `persona_unknown` | The subject's persona claim is not a recognized persona. |
| `scope_insufficient` | The token does not carry every scope its issuer is required to grant for the gateway (token-scopes). |
| `token_claims_sensitive` | A token claim carries sensitive data, which tokens must never convey (token-claim-screening). |
| `assurance_insufficient` | The subject authenticated below the AAL or IAL its persona requires (persona-assurance). |
| `persona_provider_mismatch` | The subject token comes from an identity provider other than its persona's (persona-assurance). |
| `session_limit_exceeded` | The MCP session, or the person's authentication, is older than the agent's tier allows (session-limit). Re-initialize or re-authenticate. |
| `human_approval_required` | A call to a writing tool lacks a valid, unused approval token from the person (write-approval). `data.authorizationDetails` lists the RFC 9396 entry to obtain from the person's identity provider and send in `X-Approval-Token`. |
| `session_unknown` | Session id unknown or expired. |
| `session_mismatch` | Session presented with a different agent identity or environment. |
| `session_required` | Request without a session id after initialization. |
| `agent_not_registered` | The agent identity is not registered. |
| `environment_mismatch` | The agent is registered for a different environment. |
| `agent_not_active` | The agent is not in the Active lifecycle state. |
| `identity_not_active` | The agent's identity in this environment is suspended or disabled (ADR-0012). |
| `not_granted` | No enforceable grant covers the call. |
| `resource_scope_violation` | A server returned resource contents outside the resource that was read. |
| `policy_unavailable` | Policy could not be obtained and the cache has expired. |
| `agent_denied` | The agent is denied by an enforcement action (EP-01). |
| `deny_all` | All agents are denied (global kill switch). |
| `agent_suspended` | The agent is suspended. |
| `origin_not_allowed` |  |
| `request_state_invalid` |  |

## `validation`

| Reason | Meaning |
|---|---|
| `protocol_version_unsupported` | Unsupported or missing MCP protocol version. |
| `tool_unknown` | The tool is unknown to this agent's view. |
| `prompt_unknown` | The prompt is unknown to this agent's view. |
| `resource_unknown` | No single granted resource covers the requested URI. |
| `schema_violation` | The arguments or result did not match the registered schema. |
| `inspection_blocked` | The result was blocked by sensitive-data or injection inspection. |
| `inspection_unavailable` | Inspection cannot run as the active profiles require (missing settings or detector pack); fail closed. |
| `header_mismatch` | Mirrored MCP request headers are missing, malformed or differ from the body. |
| `request_metadata_invalid` |  |
| `input_request_refused` | A backend asked the agent for input the gateway does not relay (kind, mode or undeclared capability). |
| `input_required` | Audit marker: the call returned an interim multi round-trip result asking the agent for input. |
| `method_unknown` | The JSON-RPC method does not exist in the request's protocol era (audited as a deny, not a backend error). |
| `client_aborted` | Audit marker: the agent closed the connection before the call completed (recorded as an error with the capability). |

## `upstream`

| Reason | Meaning |
|---|---|
| `issuer_metadata_unavailable` | The issuer's metadata or signing keys are unreachable or older than the allowed age (fail closed). |
| `credential_exchange_failed` | Credential exchange for the backend failed. |
| `credential_injection_failed` | The third-party credential the gateway injects for the backend is unavailable (ID-07, fail closed). |
| `backend_unavailable` | The backend failed or timed out. |
| `upstream_bound_exceeded` | The backend's reply exceeded a bound (size or item count, MS-F09); nothing partial is returned. |
| `manifest_mismatch` | The backend advertised a tool definition that differs from the pinned manifest. |
| `audit_unavailable` | Audit could not be recorded, so the call is refused. |
| `backend_error` | The backend returned a JSON-RPC error without a gateway reason. |

## `rate_limit`

| Reason | Meaning |
|---|---|
| `rate_limited` | A rate ceiling was exceeded. |
| `subscription_limit` |  |

## LLM gateway

[ADR-0017](../adr/0017-llm-gateway.md) decision 2. The LLM gateway uses the same four classes. Its refusals use the
provider-compatible error body: for the OpenAI shape, `{"error": {"type", "code", "message", "class"}}`, with the
reason in `code` and its class in `class`. The class is the `llm_gateway.outcome.class` span attribute and the `outcome` dimension of
`llm_gateway.requests`. Shared identity reasons (`token_invalid`, `issuer_not_trusted`, `token_replayed`,
`persona_unknown`, `scope_insufficient`, `environment_mismatch`, `assurance_insufficient`, `persona_provider_mismatch`, `session_limit_exceeded`) keep their classes above. Keep this section in step
with `LlmReasonClasses.cs`; a unit test fails if any reason in `LlmReasons` is unmapped.

| Class | Reasons |
|---|---|
| `authorization` | `credential_missing`, `credential_invalid`, `token_claims_sensitive`, `workload_identity_required`, `agent_not_registered`, `agent_not_active`, `identity_not_active`, `agent_denied`, `agent_suspended`, `deny_all`, `model_not_allowed` |
| `validation` | `request_invalid`, `request_too_large`, `method_unknown`, `feature_refused`, `modality_refused`, `model_unbound`, `output_limit_exceeded`, `prompt_blocked`, `completion_blocked`, `content_unsafe`, `data_class_mismatch`, `regulated_data_outside_production`, `budget_currency_unpriced`, `client_aborted` (audit only: the agent closed the connection) |
| `upstream` | `credential_unavailable`, `audit_unavailable`, `policy_unavailable`, `budget_unavailable`, `upstream_unavailable`, `upstream_error`, `upstream_timeout` |
| `rate_limit` | `rate_limited`, `budget_exhausted` (both with `Retry-After`) |

## MCP servers on the SDK

[ADR-0020](../adr/0020-mcp-server-sdk.md). A connector built on `McpServer.Sdk` refuses with a JSON-RPC error whose
`data` holds `reason` and `class`, the gateway's error codes and the matching HTTP status:

- a 401 carries a `WWW-Authenticate` challenge naming the protected-resource metadata;
- a 429 carries `Retry-After`.

The gateway relays the error to the agent, so a refusal reads the same whichever hop made it. The class is the
`mcp_server.outcome.class` span attribute and the `outcome.class` dimension of `mcp_server.tool.calls`.

Keep this section in step with `McpServerReasonClasses.cs`; a unit test fails if any reason in `McpServerReasons` is
unmapped. A tool that fails on its own is `tool_failed`, classed `internal`.

| Class | Reasons |
|---|---|
| `authorization` | `gateway_channel_required` (the request did not come over the gateway's mutual-TLS channel), `actor_token_missing`, `subject_token_missing`, `token_invalid`, `audience_mismatch`, `issuer_not_trusted`, `token_replayed`, `persona_unknown`, `persona_missing`, `scope_insufficient`, `agent_not_registered`, `environment_mismatch`, `agent_not_active`, `identity_not_active`, `agent_denied`, `not_granted` |
| `validation` | `request_invalid`, `tool_unknown` |
| `upstream` | `manifest_mismatch` (the running tool differs from its registration; register it again), `policy_unavailable`, `issuer_metadata_unavailable`, `audit_unavailable`, `upstream_unavailable` (the domain system failed) |
| `rate_limit` | `rate_limited` (the tool's own limit per agent) |
