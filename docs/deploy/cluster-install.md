# Installing the platform on the cluster

After [the infrastructure](azure.md) is deployed, three scripts in `deploy/azure/platform/scripts` install the
platform. Each one is idempotent: re-run it to upgrade or repair.

```bash
deploy/azure/platform/scripts/deploy.sh dev rg-gatewaygovernance-dev eastus2   # infrastructure (azure.md)
deploy/azure/platform/scripts/bootstrap-secrets.sh dev                          # Key Vault material and grants
deploy/azure/platform/scripts/install-cluster.sh dev                            # everything in the cluster
```

## Before you start

- **Tools:** `az` 2.67 or later, logged in as the operator `deploy.sh` ran as. Also `kubectl`, `kubelogin`, `helm`
  3.16 or later, `jq` and `openssl`.
- **Platform images in the registry.** CI builds, scans, signs and attests every image on each push to `main`
  (`.github/workflows/ci.yml`, job `images`). To point CI at the new registry, set the repository variables:
  - `AZURE_CLIENT_ID`: the deployment's `ciClientId` output;
  - `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID`;
  - `ACR_NAME`: the registry name, without `.azurecr.io`.

  Then re-run the workflow on `main`. `install-cluster.sh` installs the images tagged with the current commit
  (`--tag` to choose another).
- **A network path to the API server.** `dev` uses a public API server limited to your address. For a private
  cluster (`prod`), run the scripts from a host in the VNet or a self-hosted runner.

## What each script does

### bootstrap-secrets.sh

Creates the vault's key material and connection strings, then lets each workload read only its own secrets. It grants
Key Vault Secrets User on each secret, never on the vault.

| Secret | Contents | Readers |
|---|---|---|
| `telemetry-subject-hmac` | 384-bit key that pseudonymizes subjects in telemetry | MCP gateway, LLM gateway |
| `mrtr-state-key` | 256-bit key sealing multi-round-trip request state | MCP gateway |
| `backend-client-cert` | Client certificate for mTLS to MCP servers (EC P-256, auto-renewed) | MCP gateway |
| `control-plane-ui-keyring-certificate` | Certificate encrypting the UI's key ring in Redis (RSA 3072) | Control-plane UI |
| `*-db-connection`, `llm-budgets-connection`, `*redis-connection` | Host and user only; **no password** (Entra authentication) | The owning service |
| `model-vendor-key` | Only when `MODEL_VENDOR_KEY` is set, for a vendor binding | LLM gateway |

The certificates are self-signed, which suits a test. For production, issue them from your CA (a Key Vault
certificate issuer). Rotate everything with `bootstrap-secrets.sh <env> --rotate`. Services re-read mounted secrets
within two minutes.

### install-cluster.sh

1. **Credentials:** `az aks get-credentials` and `kubelogin` (Entra sign-in; the cluster has no local accounts).
2. **Mirrors** the third-party images pinned in `deploy/versions.env` into the registry. The firewall allows no
   public registry, and the stack health scanner checks these images too.
3. **cert-manager** and the **internal CA** (`deploy/cluster/internal-ca.yaml`): the `platform-internal-ca`
   ClusterIssuer that every chart's certificates come from.
4. **Kyverno** and the two image admission policies. Platform namespaces admit only digest-pinned images from the
   registry, signed by this repository's CI on `main`, with an SBOM attestation. `--admission audit` only records
   violations, as `PolicyViolation` events. Use it for a first test, before CI has signed into the new registry.
   On a cluster that still has the policy as a `ClusterPolicy` (Kyverno 1.19), the script applies the new policies,
   deletes the old one, then upgrades Kyverno, so enforcement never lapses. The upgrade stops if other legacy
   `kyverno.io` policies exist: Kyverno 1.20 does not enforce them, so migrate them first.
5. **Namespaces** with the restricted Pod Security Standard.
6. **Database roles:** `bootstrap-databases.sh`. A Job, running as the server's Entra administrator identity, creates
   one role per service for its workload identity and makes it the owner of its database.
7. **Values** for each service (`out/<env>/values/`). They hold the deployment's identities, the Entra audiences
   (application ids), Service Bus, Event Hubs, Data Explorer, the egress proxy, and the rendered identity provider
   and model binding files (`environments/templates`).
8. **Services**, in dependency order: registry, guardrail, control plane, MCP gateway, LLM gateway, UI. Each install
   waits until its pods are ready.
9. **Registry content.** A Job applies `config/` (agents, contracts, servers, models, personas) through the registry
   API, as the `config-applier` identity holding `Registry.Pipeline`, the way the GitOps pipeline would. Skip it
   with `--no-seed`.
10. **Collector and stack health:** installs the OpenTelemetry collector (TLS receivers, workload identity), the
    stack health CronJob, and a first scan.

## Checking the installation

```bash
kubectl get pods -A | grep -vE "Running|Completed"                       # anything not running
kubectl -n mcp-registry logs deploy/registry | tail
kubectl get certificate -A                                              # every certificate Ready
kubectl get validatingpolicy,imagevalidatingpolicy                     # both policies Ready
```

- **Readiness:** every service exposes `/readyz`. It reports the dependencies the service needs: database, Redis, the
  audit sink and the identity providers.
- **Control-plane UI:** run `kubectl -n mcp-observability port-forward svc/control-plane-ui 8443:8080`, then open
  `https://localhost:8443`. Your account needs `Observability.Reader` or `Observability.Operator`; `entra.bicep`'s
  `platformAdminGroupObjectId` grants the operator roles to a group. Anyone else needs the role on both the UI's and the
  control-plane API's app registration, and a registry role such as `Registry.Reader` for the registry pages.

## Troubleshooting

| Symptom | Likely cause |
|---|---|
| Pods stuck in `ContainerCreating` with a secrets mount error | The secret does not exist or the identity lacks access: re-run `bootstrap-secrets.sh` |
| Pods refused at admission (`gatewaygovernance-verify-platform-images`) | The image is not signed by CI for this registry: let CI build `--tag`, or install with `--admission audit`. "failed to get imagedata" means Kyverno cannot read the registry |
| Pods refused at admission (`gatewaygovernance-platform-images-only`) | The image is from another registry, or named by tag: use the platform registry and `@sha256:` |
| `Certificate` not ready | cert-manager or the internal CA is not ready: `kubectl -n cert-manager get certificate,pods` |
| 401 from a service | The token's `aud` is not the API's application id, or the caller lacks the app role (see [API reference](../api/README.md)) |
| Timeouts to Entra or a model vendor | The host is not in the firewall's allowlist: add it to `extraAllowedFqdns` and redeploy |
| Registry pod restarts on first start | Migrations run on startup in `dev` (`Registry__ApplyMigrationsOnStartup`); check the database role Job's log |
