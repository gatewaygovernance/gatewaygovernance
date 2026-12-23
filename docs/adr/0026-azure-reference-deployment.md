# ADR-0026: Azure Reference Deployment, Private and Passwordless

**Status:** Accepted and built (not yet deployed live).
**Date:** 2026-11-09

## Context

The platform was complete in code and charts, but nothing described the Azure resources it runs on, beyond the audit
store (ADR-0006) and the agent identity boundary (ADR-0024). A live test needs the whole environment, reproducibly. An
open-source project also needs an environment that adopters can stand up without inheriting weak defaults.

The services connected to PostgreSQL and Redis with connection strings that carried passwords. The control-plane UI
and the collector used client secrets. Each of these is a credential to issue, store, rotate and leak.

The work was done unattended, under the standing instruction to choose the secure option and best practice.

## Decision

### 1. One Bicep deployment for the platform, one for Entra

- **`deploy/azure/platform/main.bicep`** deploys the network, egress firewall, private DNS, AKS, ACR, Key Vault,
  PostgreSQL, Managed Redis, Service Bus, Azure OpenAI, monitoring and the audit store (as a module), plus one
  user-assigned managed identity per workload, federated to its Kubernetes service account.
- **`entra.bicep`**, a separate deployment through the Microsoft Graph Bicep extension, creates the app
  registrations, app roles and service-to-service grants. It needs directory permissions that the platform
  deployment should not have.
- **Parameter files:** `dev.bicepparam` and `prod.bicepparam` differ only in size and reachability, never in
  controls. `prod` keeps every default.

### 2. Private by default

- **Endpoints:** every data service has public network access disabled and a private endpoint. The only exceptions
  are explicit parameters: the registry's public push for GitHub-hosted runners, and operator addresses for
  bootstrap.
- **Egress:** all egress passes Azure Firewall. Nodes route through it, and pods reach the internet only through
  its explicit proxy, by named host. The chart's network policies allow pods the proxy address alone.
- **Cluster:** the AKS API server is private (public, limited to operator addresses, in `dev`). Local accounts are
  off, and access is Entra with Azure RBAC.

### 3. Passwordless data plane

- **Connections:** `Platform.Connections` authenticates to PostgreSQL and Managed Redis with the workload identity
  whenever a connection string has no password and names an Azure host. Otherwise it uses the string as given, so
  other environments keep working.
- **Disabled auth:** password authentication on PostgreSQL and access keys on Redis are disabled. Database roles
  are created by a job running as the server's Entra administrator identity.
- **Azure OpenAI:** reached with the LLM gateway's token (`credential.scope`). The scope is limited to Azure AI
  scopes and Azure AI hosts, so the gateway's token cannot be sent anywhere else.
- **No client secrets:** the control-plane UI redeems codes with its workload identity token as a client
  assertion (a federated credential on its app registration). The collector uses the `azureauth` extension with
  workload identity.
- **What Key Vault still holds:** only key material the services use themselves: the telemetry pseudonym key, the
  request-state key, two certificates, and an optional vendor key. Each secret is readable only by the workload that
  mounts it.

### 4. The cluster install is a script, not a manual

- **`install-cluster.sh`** mirrors pinned third-party images into the registry, then installs cert-manager with the
  internal CA, Kyverno with the image admission policy, the services, the registry's GitOps content, the collector
  and the stack health scanner.
- **Values:** it renders each service's values from the deployment outputs, so no hand-copied identifier can drift.

### 5. Entra audiences are application ids

Entra v2 access tokens carry the API's application id as `aud`, not its `api://` URI. Services validate the
application id (from `entra.bicep`'s outputs); clients still request `api://<api>/.default`.

## Consequences

- **Cost:** the reference `dev` environment costs about US$3 to 4 per hour. Service Bus Premium and Azure Firewall
  are the largest items, and both are required for private endpoints and named-host egress. A cheaper design would
  weaken controls, so `dev` keeps them.
- **Firewall allowlist:** an adopter who needs another external host (a model vendor, a partner identity provider)
  adds it to `extraAllowedFqdns`. That is a reviewed change, by design.
- **Validation:** the templates are checked by `az bicep build` in CI, but not yet by a live deployment. The
  [live test plan](../deploy/live-test.md) is the acceptance test.
- **AWS:** [AWS](../deploy/aws.md) has a mapping and a list of the code changes needed for parity (RDS IAM
  authentication, a Kinesis audit transport, an AWS secret provider in the chart).
