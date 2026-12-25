# Registry API

The AI registry is the system of record for agents, MCP servers, tools, models, access contracts, assessments and
identities ([ADR-0004](../adr/0004-registry-system-of-record.md)). It also serves the effective policies the gateways
enforce. The full reference is [`openapi/registry.json`](openapi/registry.json).

- **Audience:** `api://mcp-registry` (Entra), or the audience configured in `Authentication`.
- **Writes are audited:** every write lands in the hash-chained, append-only registry trail
  ([audit schema](audit-schema.md)), with the caller, the before and after state, and the trace id.
- **Configuration is pipeline-owned:** while control pipeline-only-config is enforced (the default), agents, contracts, servers and
  other configuration-owned entities are written only by the GitOps pipeline (`tools/Registry.ConfigApplier`). The
  `registry.config-write` policy refuses everyone else.

## Policies and roles

Every operation names its policy in the reference. Most operations need `registry.read` plus one more policy.
Policies marked MFA also require a multi-factor `amr` claim on the token.

| Policy | Roles | MFA | Used for |
|---|---|---|---|
| `registry.read` | Reader, Editor, Approver, Admin, ComplianceReviewer, SecurityReviewer, IdentityAdmin, SponsorAssigner, DetectionOwner, Pipeline | | Reading anything |
| `registry.write` | Editor, Admin | Yes | Drafts, assessments, imports, evaluations |
| `registry.config-write` | Pipeline (Editor and Admin only when pipeline-only-config is off) | Yes | Agents, contracts, servers, models, personas |
| `registry.approve` | Approver | Yes | Approving assessments, attestations, lifecycle changes, break-glass |
| `registry.review` | ComplianceReviewer | Yes | Compliance review of access contracts |
| `registry.security-review` | SecurityReviewer | Yes | The data and action axes of risk assessments |
| `registry.identity-admin` | IdentityAdmin | Yes | Suspending, resuming and disabling agent identities; confirming revocations |
| `registry.sponsor-assign` | SponsorAssigner | Yes | Reassigning sponsors |
| `registry.people-write` | Editor, Admin, Pipeline, IdentityAdmin | Yes | People records |
| `registry.people-sync` | Pipeline, IdentityAdmin | Yes | Directory synchronization |
| `registry.directory-events` | DirectoryWebhook, Pipeline | Yes | The directory's audit-log forwarder |
| `registry.audit-read` | Admin, ComplianceReviewer | Yes | Reading the registry trail and the audit store |
| `registry.admin` | Admin | Yes | Retirement and administrative actions |
| `registry.gateway` | Gateway | | Effective policies, the catalog, enforcement state |
| `registry.agent-self` | Agent | | An agent reading its own contract terms, never another agent's |

Separation of duties is enforced on top of roles, in the domain model and in the database. For example, the person
who drafts an assessment or a contract cannot approve it, and a sponsor cannot approve their own break-glass request.
A refused transition answers with problem details that name each failed guard.

## Areas

| Tag | What it covers |
|---|---|
| Agents, Lifecycle | Registration, onboarding, sponsors, lifecycle (draft, approved, active, suspended, retired), evaluations |
| Risk, Attestations | Five-axis risk assessments and identity attestations, each with an approval workflow |
| Contracts | Versioned access contracts: what an agent may call, for which personas, with which limits; `/v1/contracts/pending` lists those that wait for a review or an approval |
| Catalog, Models | MCP servers, their tools, prompts and resources, pinned manifests, the model catalog |
| Personas, People, Themes, Vendors | Reference data the contracts and assessments use |
| Compliance, Controls, Control exceptions | Active compliance profiles, the effective controls report, time-boxed exceptions |
| Enforcement, Break-glass | Graduated enforcement (throttle, suspend, deny) and audited emergency access |
| Gateway | What the gateways read: effective policy per agent, the catalog, enforcement state |
| Reconciliation | Drift between the registry, the directory and the gateways |
| Audit, Reports | The registry trail, audited queries over the audit store, inventory and governance reports |
| Import | Bulk import of an existing inventory |

## Example

```bash
token=$(az account get-access-token --scope api://mcp-registry/.default --query accessToken -o tsv)
curl -s https://registry.example/v1/agents -H "Authorization: Bearer $token"
```
