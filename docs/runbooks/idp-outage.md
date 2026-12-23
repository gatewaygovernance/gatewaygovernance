# Identity Provider Outage

**Signal.** One of:

- `/readyz` reports `identity-providers` unhealthy.
- Agents or users of one IdP get `issuer_metadata_unavailable` (503).
- A partner reports its IdP is down.

**Impact.** Each issuer fails closed independently (plan item 3.10):

- **Up to `MaxMetadataAge` (default 24 h):** the gateway keeps validating that issuer's tokens with cached keys while refreshing in the background.
- **Past that age:** the issuer's tokens are refused. Other issuers are unaffected.
- **Token exchange:** against a down IdP it fails closed (`credential_exchange_failed`). It never falls back to passthrough.

## Diagnose

1. Which issuer? Readiness details list each provider's status and metadata age.
2. From a gateway pod's network (egress proxy), check the IdP's `/.well-known/openid-configuration` and JWKS. For SAML, check the metadata URL.
3. Check egress rules (NetworkPolicy, proxy allowlist) if only the gateway cannot reach it.

## Act

- **IdP outage:** wait for recovery. The gateway refreshes on its own (failed fetches are retried every 30 s). Inform the agents' sponsors if the cache age will exceed `MaxMetadataAge`.
- **Egress blocked:** fix the proxy or NetworkPolicy in git.
- **Key rollover problem:** the IdP rotated keys but tokens with the new key id fail. The gateway refreshes on an unknown key id, at most every 30 s. Confirm the new key is published in the JWKS.
- **Never** lower validation settings, add issuers ad hoc, or allow HTTP metadata to restore service. Identity configuration changes go through `config/idp` in git.

## Verify

The provider is healthy in `/readyz`, and calls from that IdP's agents or users succeed.

## Escalate

The IdP owner (Entra: identity team; Keycloak: platform IAM; partners: partner contact list).
