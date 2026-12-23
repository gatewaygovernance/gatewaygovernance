# Credential Inventory and Self-Protection (credential-protection, EB-06, admin-mfa)

Plan item 6.11. Every credential the platform uses is listed here with its type, store, rotation and owner. Token lifetimes, revocation and residual windows per credential type are in [credential-lifetimes.md](credential-lifetimes.md) (ID-05). The default is managed identity, with no secret at all. A secret is used only where the counterpart cannot accept Entra tokens.

| # | Credential | Used by | Type | Stored in | Rotation | Notes |
|---|---|---|---|---|---|---|
| 1 | Gateway workload identity | Gateway pods | Entra managed identity (workload identity federation) | None (projected service account token) | Automatic (short-lived tokens) | Event Hubs Data Sender, Service Bus send/receive, Key Vault secrets get, Redis Entra auth |
| 2 | Registry workload identity | Registry pods | Entra managed identity | None | Automatic | PostgreSQL Entra auth, Service Bus, Event Hubs sender, ADX viewer, Graph Application.Read.All (reconciliation) and User.Read.All (departure poll), gateway admin `Gateway.Reconciler` role. The directory log forwarder calls the registry with the `Registry.DirectoryWebhook` app role |
| 3 | Backend mTLS client certificate | Gateway → MCP servers | X.509 client certificate | Key Vault (certificate), mounted by CSI | Auto-renewed 30 days before expiry, then rolling restart | Servers trust only this issuer, so only the gateway can reach them (ADR-0002) |
| 4 | Token-exchange client credentials | Gateway → subject IdPs | Federated assertion (preferred) or client secret | Assertion: projected token file. Secret: Key Vault. | Assertion: automatic. Secret: 90 days. | One per subject IdP (`TokenExchange:Clients`) |
| 5 | Redis access | Gateway | Entra auth (preferred) or access key | Key Vault (`State__RedisConnectionString`) | Key: 90 days, alternating primary and secondary | Private endpoint only |
| 6 | Registry database | Registry | Entra auth (preferred) or password | Key Vault (`ConnectionStrings__Registry`) | Password: 90 days | Application role has INSERT/SELECT only on audit tables |
| 7 | Plugin signing key | Release pipeline | ECDSA P-256 private key | Key Vault HSM-backed key (never exported) | Annual; old public key kept until plugins re-signed | Public key in `IdentityPlugins:TrustedSigningKeys` |
| 8 | Image signing | Release pipeline | Sigstore keyless (GitHub OIDC) | None | Per signature | Admission policy verifies the signature and identity |
| 9 | SIEM webhook token | Gateway SIEM sink (if HTTP) | Bearer or API key | Key Vault (`Siem__HttpAuthValue`) | 90 days | Prefer the Event Hubs consumer group (no secret) |
| 10 | Admin plane users | Operators | Entra users with `Gateway.Admin` / `Registry.Admin` | Entra | PIM just-in-time activation, maximum 4 hours | MFA required (`amr`), enforced by the gateway |
| 11 | Round-trip state key | Gateway (all replicas) | Random 256-bit AES-GCM key (base64) | Key Vault (`Gateway__Mrtr__StateKey`, object `mrtr-state-key`) | 90 days; during rotation in-flight round trips fail closed and the agent restarts the call | Seals `requestState` relayed to agents (ADR-0009). Without it each replica uses a random key, so retries landing on another replica are refused |
| 12 | Injected third-party credentials (ID-07) | Gateway → third-party MCP servers on `gateway-injected` forwarding | API key or static bearer | Key Vault, mounted key-per-file at `CredentialInjection:SecretsDirectory` (one file per `secretRef`) | Per credential (`rotationDays` in the registry, 1–365); the gateway re-reads each file every `RefreshInterval` (default 1 minute), so no restart | One row per server in the registry catalog: secret reference, owner, rotation schedule, approved ID-02 deviation. Agents never see the value. A missing file fails closed (`credential_injection_failed`) |

## Controls

- **No standing admin access.** `Gateway.Admin`, `Registry.Admin` and Key Vault administrators are PIM-eligible only, with approval and a justification. Activation is audited in Entra.
- **Separate admin plane.**
  - The gateway admin API runs on its own port and ClusterIP service, reachable only from the operations network (NetworkPolicy).
  - Changes require the admin role plus MFA.
  - The reconciler role is read-only and app-only.
- **Least privilege per identity.** Role assignments are in IaC (`deploy/azure/audit/main.bicep` for the audit pipeline). Nothing is granted at subscription scope.
- **Network.** Default-deny NetworkPolicies with explicit egress allowlists (`deploy/helm/values/*.yaml`). Azure services use private endpoints only. There is no public network access on Event Hubs, Storage, ADX, Key Vault, Redis or PostgreSQL. Traffic between pods is TLS terminated by each service; until the chart serves it, that is a deployment prerequisite ([in-cluster-transport.md](in-cluster-transport.md)).
- **Containers.**
  - Chiseled images: no shell, no package manager.
  - Non-root (UID 1654), read-only root filesystem, all capabilities dropped, `RuntimeDefault` seccomp.
  - No Kubernetes API token: `automountServiceAccountToken: false` on every service account and pod, since no service calls the API. Workload identity still works, because its webhook projects its own token for the token-exchange audience.
  - Images are signed and admitted only when the signature and SBOM attestation verify (`deploy/admission/verify-platform-images.yaml`).
- **Secrets never in git or images.** Secrets come from Key Vault via the CSI driver (key-per-file). CI fails on vulnerable dependencies and disallowed licenses (`build/supply-chain.sh`).

## Secret access (SC-03)

Every vault in this table sends its access log to the audit store (`deploy/azure/audit/keyvault-diagnostics.bicep`,
ADR-0025). `SecretAccessCorrelation()` lists each read with its caller and, for credentials the gateway injects, the
agents and trace ids of the calls that used them. `AgentSecretAccess(<agent id>)` answers for one agent. A row whose
`CallerKind` is `agent` is an ID-02 finding: agents hold no secrets.

## Review

Quarterly:

- Run `SecretAccessCorrelation(90d)` and check every caller against this table. Any `agent` caller is a finding.

- Reconcile this table against Key Vault, Entra app registrations and role assignments. The reconciliation job covers agent principals; this review covers platform credentials.
- For row 12, list catalog servers with `forwarding: gateway-injected` and confirm each credential's last rotation is within its `rotationDays` and its deviation is still approved.
- Rotate anything older than its period.
- Record the review in the operations log.
