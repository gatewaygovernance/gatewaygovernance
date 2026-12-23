# Credential Lifetimes and Residual Windows (ID-05)

ID-05 has four parts:

- Credentials are short-lived and quickly revocable.
- Federated and interactive credentials expire within one hour.
- Where a mechanism grants longer, effective access is bounded by next-call deny (EP-01), and the remaining exposure
  is written down per credential type, with an owner.
- Every credential is bound to the audience of the one service it calls.

This page is that record. The [credential inventory](credential-inventory.md) lists the platform's own secrets.

## How lifetime is enforced

- **Maximum per issuer.** Every token validator refuses a token whose lifetime (expiry minus issue time) exceeds its
  provider's `maxTokenLifetime`.
  - The default is one hour, and the setting cannot exceed 24 hours.
  - A token without an expiry is refused (`RequireExpirationTime`), so there are no non-expiring sessions.
  - A provider that needs longer sets it in `config/idp/identity-providers.yaml`, and this page records why.
- **Audience.** Every token is validated against its provider's accepted audiences at both gateways and at each
  connector. A connector accepts exactly its own audience (MS-01). A token for another audience is refused.
- **Next-call deny (EP-01).**
  - An enforcement action is read from the enforcement store on every call at both gateways and every connector. A
    suspended or denied agent's next call is refused, whatever its token's remaining lifetime.
  - A registry change to an identity or contract reaches the policy caches within `PolicyCache:RevalidateAfter`
    (30 seconds). If the registry cannot be reached, the change still takes effect within `PolicyCache:HardTtl`
    (5 minutes), after which calls fail closed.
- **Regulated-data scopes** are reachable only through the gateways (EB-08). Token lifetime is defence in depth, not
  the primary revocation control.

## Register

The residual window is how long a revoked credential can still be used, from the moment it is revoked at its source.

| Credential | Issued by | Lifetime | `maxTokenLifetime` | Revoked by | Residual window | Owner |
|---|---|---|---|---|---|---|
| Agent token from a managed identity (actor) | Entra ID | Up to 24 h; the managed identity endpoint caches tokens | 24 h (`entra-corporate`) | Registry suspend or deny (EP-01); identity disabled in Entra | **Next call** at the gateways and connectors. Without EP-01, up to 24 h, which is why EP-01 is the control | Platform identity owner (AI platform team) |
| Agent token from workload identity federation (actor) | Entra ID, from the cluster's projected service account token (1 h) | 60 to 90 min by Entra's default; set a token lifetime policy of 60 min on the agent applications | 1 h (raise to 90 min only until the policy is in place, and record it here) | As above | **Next call**; at most the token lifetime otherwise | Platform identity owner |
| Person token, workforce (staff personas, control-plane UI) | Entra ID | 60 to 90 min by default; set a 60 min token lifetime policy. Continuous access evaluation applies where licensed | 1 h | Account disabled or session revoked in Entra; the agent denied (EP-01) | With continuous access evaluation, minutes. Otherwise up to the token lifetime for the person's other calls, and the next call for the denied agent | Workforce identity owner (IAM team) |
| Person token, members and providers | Keycloak (member portal realm) | 5 min access tokens (realm default) | 1 h | Session revoked in Keycloak; the agent denied (EP-01) | Up to 5 min | Customer identity owner (CIAM team) |
| Person token, SAML assertion (ADFS or SaaS IdP) | ADFS or the SaaS IdP | Assertion lifetime from the IdP | 1 h | Account disabled at the IdP | Up to the assertion lifetime, at most 1 h. Single use is enforced fleet-wide | Workforce identity owner |
| Exchanged (on-behalf-of) token to a connector | Subject IdP, through the gateway's exchange | IdP lifetime; the gateway caches it at most `TokenExchange:MaxCacheTtl` (5 min) | The connector's provider maximum | Any of the above | **Next call** at the gateway (EP-01 runs first). The connector re-checks EP-01 itself | Gateway owner (AI platform team) |
| LLM gateway virtual key (below tier 3 only, workload-identity) | Registry | At most 90 days (`GatewayCredential.MaxLifetimeDays`) | Not a token | Revoked in the registry | Up to 60 s (the key cache `ActiveTtl`) | LLM gateway owner (AI platform team) |
| Injected third-party credential (ID-07) | The third party; held in Key Vault | `rotationDays` in the catalog (1 to 365) | Not a token | Rotated or removed in Key Vault | Up to 1 min (`CredentialInjection:RefreshInterval`), and the agent is denied at once by EP-01 | The server's owner in the catalog |
| Control-plane UI session | The UI (cookie) | Ends with its access token; at most `SessionHours` (8 h) | The workforce token's maximum | Signing out; the token expiring; the account disabled | Up to the access token's remaining lifetime | Control-plane owner (AI platform team) |
| Platform service identities (gateways, registry, control plane) | Entra ID (managed identity) | Up to 24 h | Not validated by the platform | Role assignment removed; identity disabled | Up to 24 h. No agent acts with these, and their rights are least privilege ([inventory](credential-inventory.md)) | Platform identity owner |

## Owners

Each owner is a role. The RACI (ID-I02) names the person who holds each role, and the role holder reviews their rows
quarterly with the [credential inventory](credential-inventory.md):

- confirm the lifetimes the issuers are actually configured with;
- confirm that every `maxTokenLifetime` above one hour is still needed, and recorded here;
- confirm that EP-01 next-call deny still works, with the enforcement runbook's verification step.

A new credential type, or a provider that needs `maxTokenLifetime` above one hour, adds a row here in the same change.
