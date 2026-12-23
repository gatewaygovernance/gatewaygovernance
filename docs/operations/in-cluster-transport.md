# In-Cluster Transport Encryption

Security audit 2026-11. The platform services listened on plain HTTP on their service ports (8080; the gateways'
admin plane on 8081), and nothing in the chart encrypted traffic between pods. Tokens, subject identifiers and tool
results cross the cluster network between the gateways, the guardrail, the registry, the observability API, the
control-plane UI and the collector. The platform treats encryption in transit as required for that traffic (HIPAA transmission
security, 45 CFR 164.312(e)).

## Decision

**Each service terminates TLS itself (Kestrel), on its existing service port, with a certificate from the platform's
internal CA.** Callers use `https://<service>.<namespace>.svc.cluster.local:<port>`.

- *Reason:* the code already assumes TLS. The control-plane UI refuses a non-HTTPS `ApiUrl`, replay targets and the
  SIEM webhook must be HTTPS, the agent SDK refuses non-HTTPS gateway endpoints outside Development, and
  gateway-to-server traffic is application-level mTLS (ADR-0002). A mesh that encrypts plain-HTTP listeners would need
  `http://` URLs, so every one of those checks would have to be relaxed. TLS in the service also keeps working when a
  component is deployed alone (the modular stack), where no mesh can be assumed.
- *Rejected:* a mesh with STRICT mTLS as the only protection. It remains acceptable **in addition**, for workload
  identity at the network layer, but not instead.

## How the chart serves it

The `platform-service` chart serves TLS by default (`tls.enabled: true`):

- **Certificate:** a cert-manager `Certificate` per service, issued by `tls.issuer` (default `ClusterIssuer`
  `platform-internal-ca`, backed by the internal CA or Key Vault). It covers `<service>.<namespace>.svc.cluster.local`
  and `<service>.<namespace>.svc` for every Service the chart creates. It is ECDSA P-256 and lasts 90 days, renewed
  30 days before expiry with a new key each time.
- **Listeners:** every container port becomes a Kestrel HTTPS endpoint (`Kestrel__Endpoints__<port name>__Url`),
  which replaces `ASPNETCORE_HTTP_PORTS`. Nothing listens on plain HTTP. The admin plane keeps its own port
  (`RequireAdminPort`), now over TLS too.
- **Probes:** they use `scheme: HTTPS`.
- **Trust:** the CA from the certificate secret is mounted at `/etc/platform-tls/ca` and added through `SSL_CERT_DIR`
  next to the image's system roots, so calls to Azure and model providers keep their normal trust.
- **Exception:** the MCP server template turns it off (`tls.enabled: false`), because its mesh sidecar terminates the
  gateway's mutual TLS in front of a plain loopback listener (ADR-0020).

## Deployment prerequisites

1. **cert-manager** in the cluster, with a `ClusterIssuer` named as in `tls.issuer`. The issuer is backed by the
   internal CA, for example a CA issuer over a Key Vault-held intermediate. Without it, the `Certificate` never becomes
   ready and the pods do not start, which is the intended fail-closed behaviour.
2. **Callers outside the chart trust the CA:** the OpenTelemetry collector (`ca_file` on its exporters), Kong or the
   ingress controller (backend protocol HTTPS, with the CA as upstream trust), and any job that calls a platform API.
3. A mesh with STRICT mTLS may run in addition, for network-layer workload identity. If a mesh must terminate TLS
   instead, set `tls.enabled: false` and change the service URLs to match.
