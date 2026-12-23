# ADR-0024: Agent Identity Templates and the Identity Boundary

**Status:** Accepted and built.
**Date:** 2026-11-08

## Context

ID-03 asks that agent identities come only from an approved template, never hand-crafted. There must be at least two
templates, application agent and enterprise agent. Each must:

- provision one identity per environment, as that environment is deployed;
- place it in the designated administrative boundary (HI-03);
- stamp agent class, sponsor, registry id and environment as tags.

On Azure the identities are user-assigned managed identities in the environment's designated resource group. The test
is that creating one outside the template path fails.

The registry already assigns class by creation path (ID-04), records one identity per environment (ID-01), and
reconciles directory tags against its records (HI-03, LC-04). The missing piece was the cloud side: the templates,
and what stops a person from creating an identity some other way.

The work was done unattended, under the standing instruction to choose the most secure option that stays easy to
maintain.

## Decision

### 1. Two templates over one module

Everything is in `deploy/azure/identity/`:

- **The module:** `modules/agent-identity.bicep` creates one user-assigned managed identity, named
  `id-agent-<key>-<environment>`.
  - **Tags:** `mcp-class`, `mcp-sponsor`, `mcp-registry-id`, `mcp-environment` and `mcp-template`. These are the
    governance tags the reconciler already checks (`Reconciliation:TagPrefix`).
  - **Federation:** a federated credential for each given subject, from one issuer, for the token-exchange audience
    only.
  - **No secrets:** a managed identity has no client secret or certificate to create (ID-02).
- **The templates:**
  - `application-agent.bicep` federates with the environment's cluster, for the agent's service account.
  - `enterprise-agent.bicep` federates with the approved low-code platform (AR-F10), for the one agent's subject.

  The class comes from which template is used, never from a parameter (ID-04).
- **The contract:** `identity-contract.json` holds the tag names, the name prefix, the audience and the template
  versions. The module reads it, the boundary deployment reads it, and the policy check reads it, so they cannot
  drift apart.

### 2. The boundary refuses everything else

`boundary.bicep`, at subscription scope, creates:

- **The resource groups:** one per environment, `rg-agent-identities-<environment>`, the designated boundary
  (HI-03).
- **The policies,** all with effect `deny`:

  | Policy | Assigned to | Refuses |
  |---|---|---|
  | `gg-agent-identity-boundary` | The subscription | An identity with an agent tag or the agent name prefix outside the boundary resource groups |
  | `gg-agent-identity-template` | Each boundary group | An identity whose name, class, template, sponsor, registry id or environment tag is missing or wrong, a class whose template does not match it, or an identity for another environment |
  | `gg-agent-identity-federation` | Each boundary group | A federated credential from an issuer not approved for that environment, or for any other audience. A production identity therefore cannot federate with non-production compute (ID-01) |

- **Write access:** `Managed Identity Contributor` on each boundary group for that environment's own provisioning
  service connection (`agent-identity-provisioner-<environment>`, set per environment in `boundary.parameters.json`),
  and for no one else.

`deploy-boundary.sh` deploys the boundary as a subscription deployment stack. Its deny settings (`denyWriteAndDelete`,
applied to child scopes) exclude only the provisioning service connections. Policies alone would still let someone copy
a valid set of tags; the deny assignment stops even a subscription owner from writing into the boundary. Only the
template path, run by the provisioner, creates agent identities.

### 3. One identity per environment, as the environment is deployed

- **The step:** `build/agent-identity-task.yml` is the Azure DevOps step that deploys `application-agent.bicep` into
  the environment's boundary group under the provisioning service connection.
- **Outputs:**
  - the principal id, which the registry records for that environment;
  - the client id, which the environment's values set for workload identity.
- **The reference agent:** its pipeline has an `identity` stage that runs the step for each environment.
- **Enterprise agents:** the low-code onboarding runs `enterprise-agent.bicep` the same way, once the platform is
  chosen (AR-F10).
- **No takeover (security audit 2026-11):** an ARM PUT replaces an existing identity's tags and federated subject, so
  a pipeline holding a provisioning connection could otherwise re-point another agent's identity at its own service
  account. The step therefore:
  - passes every parameter to `build/agent-identity-provision.sh` as an environment variable, never inlined into the
    script, and validates it (keys and namespaces `^[a-z0-9-]{3,40}$`, GUID registry and sponsor ids, an https
    issuer, environment `dev`, `staging` or `prod`);
  - refuses to deploy when the identity exists with another `mcp-registry-id` or `mcp-sponsor` tag, or with any
    federated credential for another issuer or subject. Changing an existing identity's subject is a platform-team
    change.
- **One connection per environment, with approvals:** each environment has its own provisioning service connection,
  holding the role on that environment's group only. Each connection carries an approval check (the platform team for
  `prod`) and is authorized only for agent pipelines on `main`. The step runs in a deployment job for the matching
  Azure DevOps environment. The step's checks guard the template path; the connection's checks are what stop a
  pipeline that runs its own `az` commands.

### 4. The rules are checked in CI

- **`build/check_identity_policy.py`:** evaluates the three policy rules against identities exactly as the module
  creates them, which must be allowed, and against 13 ways around the template, which must be denied:
  - no tags, or a missing sponsor or registry id;
  - an unknown template, a self-declared class, or a class and template that disagree;
  - the wrong environment, or no name prefix;
  - an agent identity outside the boundary;
  - a foreign issuer, the production cluster from dev, or another audience.

  It also checks that the policies and the module use the contract's tag names.
- **CI** runs it, and builds every identity template with Bicep.

### 5. The reconciler reads the identities as resources

Added 2026-11-08.

- **Where it reads:** with `Reconciliation:CheckResources`, each run also reads every user-assigned managed identity
  that carries an agent tag or the `id-agent-` prefix, through Azure Resource Graph. It reads them wherever they are,
  using the registry's identity, which needs Reader on the subscriptions that may hold them.
- **What it reports:**

  | Drift | When |
  |---|---|
  | `identity-outside-boundary` | The identity is not in an agent identity resource group: HI-03's drift alert for an identity created outside the boundary |
  | `untemplated-identity` | It carries no template tag |
  | `unregistered-identity` | The registry does not know its principal |
  | `boundary-mismatch` | It sits in another environment's group, or a governance tag contradicts the registry. As for directory tags, the identity is suspended under LC-04 |
  | `untagged-principal` | A governance tag is missing |

- **Which tags are compared:** only the governance tags. Directory-only boundary tags are not expected on the
  resource.
- *Reason:* the policies stop an identity being created wrongly, and this finds any that got through, or that predate
  the boundary. Both read the same tag vocabulary.

## Consequences

- **Changed:** the reconciler can read agent identities from Azure Resource Graph (decision 5).
- **New items:**
  - `deploy/azure/identity/` (the module, two templates, the boundary, three policies, the contract and the stack
    script);
  - `build/agent-identity-task.yml` and `build/check_identity_policy.py`;
  - the reference agent's `identity` stage.
- **Operations:** the boundary is deployed once per subscription by the platform's infrastructure pipeline, with an
  approval. A new environment adds an entry to `boundary.parameters.json`.
- **Not covered here:**
  - **Live enforcement:** the deny assignment and policy enforcement are Azure's. The check proves the rules, not the
    tenant. Running the test (an identity created outside the template path is refused) needs the deployed boundary.
  - **Choosing the low-code platform (AR-F10):** it is a separate decision. The enterprise template takes the
    platform's issuer and subject once it is chosen.

## Verification

| Req | Verification |
|---|---|
| ID-03, HI-03 | `build/check_identity_policy.py` (template path allowed; 13 bypasses denied; contract consistency); the Bicep build in CI |
| ID-03 (no takeover) | `build/check_agent_identity_provisioning.py`: injected or malformed parameters are refused before any Azure call; an identity of another agent, sponsor, issuer or subject is not redeployed |
| ID-01 | `check_identity_policy.py`: a production identity in the dev boundary, and federation with the production cluster from dev, are denied |
| ID-02 | Managed identities only: the templates create no secret, and the federation policy refuses any other audience |
| HI-03 (drift) | `ResourceIdentityTests.TemplatedIdentities_HaveNoDrift`, `HandCraftedIdentities_AreDrift`, `ResourceTags_AreCheckedAgainstTheRegistry`, `ResourceGraph_IsPagedAndParsed`; `ReconciliationTests.Run_ReportsSeededDrift` |
| ID-04 | The class is fixed by the template; `check_identity_policy.py` denies a self-declared class and a class that disagrees with its template |
