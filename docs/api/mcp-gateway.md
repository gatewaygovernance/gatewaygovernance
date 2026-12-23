# MCP gateway

The MCP gateway is the one path from agents to MCP servers. It speaks the Model Context Protocol over Streamable
HTTP at `/mcp`, and enforces identity, policy, inspection, rate limits and audit on every message. The HTTP surface is
described in [`openapi/mcp-gateway.json`](openapi/mcp-gateway.json). The protocol itself is JSON-RPC, described here.

## Calling the gateway

```http
POST /mcp HTTP/1.1
Authorization: Bearer <agent workload token, audience api://mcp-gateway, role Mcp.Invoke>
X-Subject-Token: <the signed-in person's token>
MCP-Protocol-Version: 2026-07-28
Content-Type: application/json
Accept: application/json, text/event-stream

{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"claims_lookup","arguments":{"claimId":"C-1"}}}
```

- **Two tokens.** The agent's own token goes in `Authorization`. The person it acts for goes in `X-Subject-Token`.
  Both are validated against the trusted identity providers (`config/idp`). Both must carry the scopes their provider
  requires (control token-scopes). The person's persona decides which tools are visible
  ([ADR-0002](../adr/0002-token-forwarding-and-mtls.md), [ADR-0012](../adr/0012-identity-personas-and-risk-tiers.md)).
- **Protocol versions.** The gateway speaks both protocol eras ([ADR-0009](../adr/0009-mcp-2026-07-28.md)):

  | Revision | Shape | What the client sends |
  |---|---|---|
  | `2026-07-28` | Stateless; `server/discover` | `MCP-Protocol-Version` on every request. It must equal `_meta.io.modelcontextprotocol/protocolVersion` in the body, or the gateway answers 400 `header_mismatch` |
  | `2025-11-25`, `2025-06-18` | Sessions | `initialize`, then `Mcp-Session-Id` and `MCP-Protocol-Version` on every request |

- **Responses.** A response is `application/json`, or `text/event-stream` when the call streams progress. Progress
  messages pass inspection like results do.
- **Discovery.** `GET /.well-known/oauth-protected-resource` returns the RFC 9728 metadata: the issuers and scopes
  the gateway accepts.

## What the gateway does to each call

1. **Identity:** validates both tokens; checks token lifetime, audience, issuer and replay. Screens claims (token-claim-screening).
2. **Policy:** loads the agent's effective policy from the registry (cached, fail closed). It checks that the access
   contract grants the tool to the person's persona.
3. **Enforcement and limits:** applies graduated enforcement (EP-01: a suspended agent is denied on its next call),
   then rate limits per agent, per tool and per person.
4. **Inspection:** detector packs from the active compliance profiles run on arguments and results (block, redact,
   flag). Prompt-injection screening runs on tool output.
5. **Routing:** sends the call to the registered server over mutual TLS, or with an exchanged token. Fan-out across
   servers has per-server circuit breakers.
6. **Manifest pinning:** a tool whose definition differs from its pinned hash is withdrawn fleet-wide (rug-pull
   defense, [ADR-0007](../adr/0007-tool-composition.md)).
7. **Audit:** writes a content-free `mcp.request` event. If the audit sink cannot accept it, the call fails (fail
   closed).

## Errors

A refusal is a JSON-RPC error with `data.reason` (for example `not_granted`, `rate_limited`, `agent_suspended`,
`inspection_blocked`, `manifest_mismatch`). The full list, with HTTP status and JSON-RPC codes, is in the
[error contract](error-contract.md). The gateway never echoes refused content.

## Admin plane

The admin endpoints (`/admin/v1/...`, tag *Admin*) answer only on port 8081. They need a token for
`api://mcp-gateway-admin`:

| Policy | Role | Operations |
|---|---|---|
| `gateway-admin-read` | `Gateway.Admin` or `Gateway.Reconciler` | Read enforcement state and the effective controls report |
| `gateway-admin` | `Gateway.Admin`, with MFA (admin-mfa) | Change enforcement (per agent, or deny-all), flush the policy cache |

Every admin change is audited, and the registry's reconciliation job compares it with the registry's state.
