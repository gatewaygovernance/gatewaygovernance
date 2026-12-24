# ADR-0002: Credential Forwarding: Token Exchange Target, Passthrough + mTLS Fallback

**Status:** Proposed. Requires InfoSec approval as part of HI-04, plus an amendment to MG-03 (see below), by week 3.
**Date:** 2026-10-03 (revised 2026-10-03; Phase 3 findings added 2026-10-03)

## Context

Every agent request carries an actor token (the agent) and a subject token (the human). MG-03 says both are "forwarded to the MCP server unchanged" and that the gateway "does not become the token authority". EP-02 / principle 2 say the gateway never mints tokens.

The MCP authorization specification and its security best practices forbid *token passthrough*. An MCP server must reject tokens not issued for it (audience binding), to prevent confused-deputy attacks and token replay across services.

Forwarding unchanged tokens whose audience is the gateway conflicts with that rule, unless backends are configured to accept the gateway's audience.

## Options considered

1. **Passthrough with gateway audience + mTLS.** Both tokens are forwarded byte-for-byte. Backends accept the gateway audience, but only on an mTLS listener that requires the gateway's client certificate.
   - Meets MG-03 literally.
   - Tokens are shared by every server behind the gateway, so a token leaked from one backend is valid at all of them (they all accept the same audience). The mTLS certificate requirement limits, but does not remove, that exposure.
2. **RFC 8693 token exchange performed by the identity provider.**
   - The gateway presents the subject token and the actor token and receives a short-lived, delegated token (with an `act` claim) whose audience is the single target MCP server, optionally with reduced scope.
   - The identity provider mints the token, not the gateway.
   - Strongest audience binding and least privilege, and it matches the agent-on-behalf-of-human model exactly.
   - Costs: an identity-provider call on cache misses, the identity provider on the request path, and uneven identity-provider support.
3. **Strict passthrough, audience left to HI-04.** Rejected: it leaves the spec conflict open and backends exposed to replayed tokens.

## Decision

Credential forwarding is a **pluggable strategy chosen per MCP server** in the registry catalog. **Token exchange is the target**, and **passthrough + mTLS is the fallback** where exchange is not yet possible. The secure options are the defaults.

| Rule | Detail |
|---|---|
| Strategies | `token-exchange` (RFC 8693, or Entra on-behalf-of for Entra-issued subject tokens) and `passthrough-mtls`. Both are implementations of `ICredentialForwardingStrategy` in `Gateway.Identity`. |
| Default for new servers | `token-exchange`. |
| Regulated data | A server whose tools touch a regulated data category (per the active compliance profiles) may use `passthrough-mtls` only with a registered, time-boxed **forwarding exception**: approver, reason, expiry. The registry rejects the configuration otherwise. |
| mTLS | Required gateway→server for **both** strategies (defense in depth). `passthrough-mtls` is refused on every call (`credential_exchange_failed`) unless MG-01 is `enforce` and the server is HTTPS, and the startup controls report warns while MG-01 is off (security audit). Local development with MG-01 off uses `token-exchange` or `gateway-injected`. |
| Token exchange | The subject token is the RFC 8693 `subject_token`; the actor token is the `actor_token`. `audience` is the server's registered audience, and `scope` is the minimum scope registered for the tool. |
| Who mints | Only the subject's identity provider issues exchanged tokens. The gateway never signs, re-issues or alters a token. |
| Exchanged-token cache | **In-process memory only, never Redis or disk**, so tokens are never at rest. Key: SHA-256 of (subject token, actor token, audience, scope). TTL: min(exchanged token expiry − 30 s skew, 5 min). Entries are evicted on agent deny/suspend events. |
| Failure | Exchange failure or identity-provider unavailability fails closed (`credential_exchange_failed`). The gateway never silently falls back to passthrough. |
| Cross-identity-provider | Keycloak subject + Entra actor has no standard exchange today. Such servers use `passthrough-mtls` under an exception until HI-04 settles a single exchange authority (e.g. Keycloak brokering Entra, or an Entra-issued subject token). |
| Latency | The exchange cache-hit path counts toward the 50 ms p99 budget. Cache-miss latency is measured and reported separately (k6, Phase 3). |

## Requirement amendment requested

MG-03 should read: *"The dual-token (agent + human) is forwarded to the MCP server either unchanged over mutual TLS, or as an audience-bound delegated token obtained by RFC 8693 token exchange from the subject's identity provider. The gateway validates before forwarding and never becomes the token authority."*

## Consequences

- Servers handling PHI, cardholder data or NPI get per-server audience-bound tokens, or carry a visible, expiring exception.
- The gateway's identity layer needs exchange clients for Keycloak (standard token exchange, Keycloak 26.2+) and Entra (on-behalf-of). Both are config-driven per identity provider (Phase 3).
- Backends that do their own row-level authorization must read the human identity from the exchanged token's `sub` and the agent from `act.sub`. This is checked per server at onboarding.
- If InfoSec rejects exchange outright, every server runs `passthrough-mtls`. No code change is needed; only the catalog configuration and the exception policy change.

## Phase 3 findings (implementation)

Building and testing the `token-exchange` strategy against Keycloak 26.3 and the Entra on-behalf-of protocol showed:

1. **Neither IdP issues an `act` claim for a separate workload identity.**
   - Keycloak standard token exchange (V2) does not accept `actor_token`. Delegation is only in the legacy V1 preview.
   - Entra on-behalf-of tokens identify the *requesting application* (the gateway) in `azp`/`appid`, not the agent.
   - So "`act.sub` = the agent" cannot come from today's IdPs.
2. **Agent identity is delivered in `X-Agent-Principal` over mTLS.**
   - Neither original token is forwarded.
   - The header carries the agent principal that the gateway validated. It is authenticated by the mTLS channel: only the gateway's client certificate can reach the backend.
   - This header is not a token. The gateway still never mints or signs credentials.
   - For an IdP that supports RFC 8693 delegation, `TokenExchange:Clients:n:SendActorToken=true` sends the actor token. The IdP's `act` claim then carries the agent as well.
3. **Downscoping works with client scopes.**
   - The tool's minimum scope (e.g. `claims_lookup.read`) is a Keycloak client scope, optional on the gateway client, that grants the server's audience.
   - The exchanged token has `aud` = the server only, `azp` = the gateway, the human's `sub`, and the tool scope.
   - This is verified by `KeycloakTokenExchangeTests` against a real Keycloak container, using [deploy/keycloak/realm-members.json](../../deploy/keycloak/realm-members.json).
4. **Latency:** with an exchange on every call (cache hit), p99 is 2.2 ms. See [MG-N01 evidence](../evidence/mcp-gateway-latency.md).

Backends on `token-exchange` must therefore read the human from the token's `sub` and the agent from `X-Agent-Principal`. They must accept that header only on their mTLS listener. This is checked per server at onboarding (amends the last consequence above).

## Amendment (2026-11-05): `gateway-injected` for third-party targets (ID-07)

Some third-party targets cannot accept a federated or workload-identity token at all; they take an API key or a static bearer. ID-07 requires that the agent never holds such a credential, and makes the enforcement point the default holder.

| Rule | Detail |
|---|---|
| Strategy | `gateway-injected` (`GatewayInjectedForwardingStrategy`). The gateway reads the credential from its mounted secret store and sends it in the registered header, with an optional scheme. |
| What is not sent | Neither caller token, and not `X-Agent-Principal`. A third party has no use for internal identities. |
| Registration | The catalog records only a reference: `secretRef`, `headerName`, `scheme`, owner, `rotationDays` (1–365) and the approved ID-02 deviation. The value never enters the registry, a policy, a log or an audit event. |
| Secret store | One file per `secretRef` under `CredentialInjection:SecretsDirectory`, mounted from Key Vault by the cluster's secret sync. There is no Key Vault SDK in the image (SC-N01). Files are re-read every `RefreshInterval`, so rotation (SC-02) needs no restart. |
| Regulated data | Same rule as passthrough: a server touching a regulated category needs an unexpired forwarding exception (`catalog.injected_requires_exception`). The target cannot see which human the call is for. |
| Failure | A missing, empty or unreadable secret fails closed with `credential_injection_failed` (503). |
| Attribution | Each injection is logged with the secret reference, agent, server and trace ID (SC-03). The value is never logged. |

Config-as-code shape (`config/servers/{key}.yaml`):

```yaml
forwarding: gateway-injected
injectedCredential:
  secretRef: saas-crm-api-key
  headerName: X-Api-Key        # default Authorization
  scheme: null                 # e.g. Bearer
  ownerEmail: dana.sponsor@example.test
  rotationDays: 90
  deviationReference: DL-0042
```
