# Deploying on Azure

The reference deployment for the full stack. `deploy/azure/platform` holds the infrastructure as Bicep; the cluster
install (cert-manager, Kyverno, the collector and the platform services) follows in
[cluster install](cluster-install.md).

## What gets created

| Layer | Resource | Notes |
|---|---|---|
| Network | VNet `10.20.0.0/16`: `aks-nodes` /21, `private-endpoints` /24, `AzureFirewallSubnet` /26 | NSGs on both workload subnets; no default outbound access |
| Egress | Azure Firewall (Standard) with explicit proxy on `:3128` | Nodes route through it (UDR); pods use the proxy. Application rules name every external host |
| DNS | Private DNS zones for every private endpoint, linked to the VNet | |
| Compute | AKS: Entra-only access, Azure RBAC, workload identity, OIDC issuer, Key Vault CSI driver, Cilium network policy, Azure Linux nodes across 3 zones, encryption at host | Private API server by default |
| Images | Azure Container Registry (Premium), Entra auth only | Kubelet pulls (AcrPull); CI pushes with GitHub OIDC (AcrPush) |
| Secrets | Key Vault: RBAC, purge protection, private endpoint | Each service reads only its own secrets |
| Database | PostgreSQL Flexible Server: `registry`, `observability`, `llm_budgets` | Entra authentication only; zone-redundant HA in production |
| State | Azure Managed Redis, TLS on `:10000`, no eviction | Entra authentication only (access keys off) |
| Messaging | Service Bus Premium: one topic per integration event, one subscription per subscriber | Local (SAS) auth off |
| Audit | Event Hubs, Data Explorer, immutable (WORM) archive storage, Key Vault access log | `deploy/azure/audit`, deployed as a module |
| Models | Azure OpenAI, one deployment (`chat`) | Local (key) auth off; the LLM gateway's identity is the only caller |
| Monitoring | Log Analytics (control-plane audit, firewall, Key Vault, NSG logs); Azure Monitor workspace (managed Prometheus) | Platform traces go to the observability control plane |
| Identity | A managed identity per workload, federated to its Kubernetes service account | `mcp-gateway`, `llm-gateway`, `registry`, `observability`, `control-plane-ui`, `guardrail`, `otel-collector`, `db-bootstrap` |
| Entra | App registrations with app roles for every API; service-to-service role grants | `entra.bicep` (Microsoft Graph Bicep extension) |

No connection string, key or client secret is created for a data service: every service authenticates with its
workload identity. Key Vault holds only key material the services use themselves (the telemetry pseudonym key, the
request-state sealing key, the backend client certificate, the UI key-ring certificate).

## Prerequisites

- An Azure subscription where you are **Owner** (or Contributor plus User Access Administrator).
- **Application Administrator** in the Entra tenant, for the app registrations.
- Azure CLI 2.67 or later with Bicep, `jq`, `kubectl`, `kubelogin` and `helm` 3.16 or later.
- Quota for the node size in the region (default `Standard_D4ds_v5`, 2 nodes for `dev`, 3 to 9 for `prod`) and an
  Azure OpenAI model available in the region (`openAiLocation` can differ from the platform region).

## Deploy

```bash
az login
deploy/azure/platform/scripts/deploy.sh dev rg-gatewaygovernance-dev eastus2 https://<ui-host>/signin-oidc
```

The script registers the resource providers (and the `EncryptionAtHost` feature), deploys `main.bicep` with
`dev.bicepparam`, approves the audit store's managed private endpoint to its archive, deploys `entra.bicep`, and writes
every output to `deploy/azure/platform/out/dev/outputs.json` (git-ignored). Expect 30 to 60 minutes; AKS, the firewall
and Data Explorer take longest.

`dev` is the production design at test sizes: a public API server limited to your address, burstable PostgreSQL
without HA, the smallest Managed Redis, a single-node (no SLA) Data Explorer, and registry pushes over the public
endpoint for GitHub-hosted runners. `prod` keeps the `main.bicep` defaults: private API server, zone-redundant data
services, geo-redundant backups.

## Sizing and cost

An indicative pay-as-you-go cost for `dev` is about **US$3 to 4 per hour** (about US$80 per day) before model tokens
and log ingestion. The largest items are Service Bus Premium (about $0.93/h), Azure Firewall Standard ($1.25/h), the
two AKS nodes and the Data Explorer dev cluster.

`dev.bicepparam` sets a monthly budget of US$300 on the resource group (`monthlyBudget`). Alerts go to the operator
who runs `deploy.sh` (or to `budgetContactEmails`) at 50, 80 and 100 percent of actual spend, and when the month's
forecast passes 100 percent, which an environment left running reaches within a day. A budget only alerts; it never
stops anything. `prod.bicepparam` leaves the budget at 0 (none): set it to your expected spend.

## Teardown

```bash
deploy/azure/platform/scripts/teardown.sh dev
```

Deleting the resource group alone leaves the Entra app registrations behind, and soft-deleted resources keep their
names. The script asks you to type the resource group name, then:

1. stops if the audit archive's immutability policy is locked (`lock-immutability.sh`): a locked archive cannot be
   deleted until its retention ends, by design. An unlocked policy (every test environment) is removed;
2. deletes the app registrations and purges them from the directory's deleted items, which frees their `api://`
   identifiers for the next deployment;
3. deletes the resource group;
4. purges the soft-deleted Azure OpenAI account, which otherwise holds its name and model quota for 48 hours.

Key Vault keeps purge protection on, so the vault's name stays reserved for 90 days. Every globally unique name
carries a suffix derived from the resource group, so a new resource group never collides, and `deploy.sh` recovers
the deleted vault when you deploy into the same resource group again.

## Network design

```
                 +--------------------- VNet 10.20.0.0/16 ----------------------+
 operators ----> | AKS API (private, or public limited to operatorIpRanges)      |
                 |                                                               |
                 |  aks-nodes 10.20.0.0/21 ---- UDR 0.0.0.0/0 ----> Azure Firewall 10.20.9.4
                 |   pods (overlay 192.168.0.0/16)                   explicit proxy :3128
                 |     |  default-deny NetworkPolicy                 FQDN allowlist only
                 |     v                                                         |
                 |  private-endpoints 10.20.8.0/24                               |
                 |   ACR  Key Vault  PostgreSQL  Redis  Service Bus              |
                 |   Event Hubs  Data Explorer  Azure OpenAI                     |
                 +---------------------------------------------------------------+
```

The chart's network policies allow pods only DNS, the private endpoint subnet, their named peers and the proxy
(`10.20.9.4:3128`). The firewall allows the AKS required hosts (the `AzureKubernetesService` FQDN tag), Entra ID,
Microsoft Graph, Azure Resource Manager, Azure Monitor ingestion and Sigstore. Add model vendors or partner identity
providers with `extraAllowedFqdns`.

## Changing the defaults

| Parameter | Default | Change it when |
|---|---|---|
| `privateCluster` | `true` | You install from outside the VNet; a public API server is limited to `operatorIpRanges` |
| `aksMinNodes` / `aksMaxNodes` | 3 / 9 | Load testing (MG-N03 scales each gateway to 9 replicas) |
| `postgresZoneRedundant`, `postgresGeoBackup` | `true` | Test environments |
| `openAiDeployments` | `chat`: `gpt-4.1-mini` | A different model or capacity; `sku: Standard` keeps processing in-region |
| `firewallSku` | `Standard` | `Premium` for TLS inspection and IDPS |
| `extraAllowedFqdns` | none | A vendor model API, a partner IdP, a remote MCP server |
| `githubRepository` | this repository | A fork: CI's federated credential trusts `repo:<owner/name>:ref:refs/heads/main` |
| `auditRetentionYears` | 6 | Must be at least the strictest active compliance profile's retention |

## Partial deployments

Every component can be deployed alone (ADR-0011). The Bicep modules are independent, so a partial deployment can
reuse them:

- **MCP gateway only, static policy:** network, AKS, ACR, Key Vault, Redis, and the audit module; set
  `Integrations__Policy: file` in the gateway's values.
- **LLM gateway only:** add PostgreSQL (budgets) and Azure OpenAI; no Service Bus when policy is a file.
- **Audit store only:** `deploy/azure/audit/main.bicep` on its own.
- **Agent identities only:** `deploy/azure/identity` (see [ADR-0024](../adr/0024-agent-identity-templates.md)).

## Validating the templates

CI builds every template and parameter file. Locally:

```bash
az bicep build --file deploy/azure/platform/main.bicep --stdout > /dev/null
az bicep build-params --file deploy/azure/platform/dev.bicepparam --stdout > /dev/null
az deployment group what-if --resource-group <rg> --template-file deploy/azure/platform/main.bicep --parameters deploy/azure/platform/dev.bicepparam
```
