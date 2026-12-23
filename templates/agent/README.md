# Governed agent

The reference agent template for the one approved stack, built on `Agent.Sdk`
([ADR-0021](../../docs/adr/0021-agent-sdk.md)). An agent built from it has three parts, all in configuration:

- its system prompt's name in the prompt store;
- its model;
- its handoff routes.

There is no agent code to write for identity, gateways, state or handoff. The SDK provides all of it, and an agent
cannot turn any of it off:

- **Identity:** the agent authenticates with workload identity only. There is no setting for a key or a secret.
- **The person's token:** validated on every call and forwarded unchanged to both gateways.
- **Gateways:** the LLM gateway is the only model path and the MCP gateway the only tool path.
- **Prompts:** resolved from the prompt store at run time by label and checked against their hash. The version is
  sent to the gateway and recorded on every span.
- **A bounded loop:** tool iterations, time and tokens per turn are capped. A stop hands the task to a person.
- **Refusals:** read from the gateways' structured errors.
  - A guardrail block hands off.
  - A suspended agent stops on its next call.
  - A rate limit reports when to retry.
- **Handoff to a person:**
  - **Triggers:** the user's request, a guardrail block, low confidence, repeated tool failures, a high-risk answer, or
    a bound.
  - **Delivery:** to the persona's receiving role and channel.
  - **Fallback:** when no one acknowledges in time, the user is held with a notice, or the task is closed with next
    steps.
  - **Return:** a person returns the task explicitly, and the return is recorded on the same trace.
- **Conversation state:**
  - encrypted with a key from the secret store;
  - scoped to the agent and the person;
  - expiring with the session;
  - deletable on request;
  - audited on every read and write.
- **Logs:** log redaction is always on, and `Sensitive<T>` keeps regulated values out of text.
- **Telemetry:** OpenTelemetry agent, model and tool spans in one trace with both gateways.
- **Probes:** health and readiness endpoints.

## 1. Create the repository

```bash
dotnet new install <path-or-package>/templates/agent
dotnet new governed-agent -n PriorAuthAssistant -o prior-auth-assistant
```

Set the platform package feed in `nuget.config`, then run `bash build/gates.sh`. It passes with no code changes
(AR-F05).

## 2. Configure

`src/<Name>/appsettings.json`:

| Setting | What it is |
|---|---|
| `Agent:Key`, `Name`, `Version` | Registry key, display name, version |
| `Agent:Audience` | Audience of the person's token for this agent's API. The gateways must also accept it for subject tokens. |
| `Agent:Model` | Model catalog key at the LLM gateway |
| `Agent:SystemPrompt`, `PromptLabel` | Prompt name and label in the prompt store |
| `Agent:LlmGateway`, `Agent:McpGateway` | Gateway URLs and the scopes of the agent's token for each |
| `Agent:Bounds` | Tool iterations (at most 32), turn timeout (at most 5 minutes), tokens per turn, consecutive tool failures before handoff |
| `Agent:Conversation` | Session lifetime (at most 24 hours) and messages kept |
| `Handoff:Registry` | The registry URL and scope. The routes come from the agent's approved contract (see below). |
| `Handoff:Channels` | Each channel's endpoint and scope. The endpoint is a staff queue, a contact-centre transfer or a ticket system behind a small adapter. |
| `Handoff:StaffPersonas` | Who may acknowledge and return handoffs (`handoff_staff`). A staff persona is never one the agent serves, and the caller also needs the handoff's receiving role (e.g. `member-services`) in their token's `roles` or scopes. |

Set these per environment in the deployment values, never in the repository:

- `IdentityProviders`;
- `AgentIdentity` (token endpoint, client id, projected token file);
- `PromptStore:Endpoint`;
- `State`;
- `Audit`;
- `Agent:Conversation:EncryptionKey`, from the secret store.

**Handoff routes are contract terms.** The access contract declares one route per granted persona (`handoff` in
`config/contracts/<agent>.yaml`):

- the receiving role;
- the channel name;
- the acknowledgement SLA;
- the fallback (`hold` or `close`);
- whether the transcript may be sent;
- whether the role is a person reachable in real time, which tier 3 and 4 agents need.

The agent reads its routes from the registry with its own identity, which needs the `Registry.Agent` role. A persona
without a usable route is refused, so no user can be dropped silently. In Development only, `Handoff:Source:
Configuration` with `Handoff:Routes` stands in for the contract.

## 3. The API

| Call | Who | What |
|---|---|---|
| `POST /v1/conversations/{id}/turns` `{"message"}` | The person | One turn. Send `Accept: text/event-stream` to stream the answer. |
| `GET /v1/conversations/{id}` | The person | Where the conversation stands, and any notice |
| `POST /v1/conversations/{id}/handoff` | The person | Ask for a person |
| `DELETE /v1/me/context` | The person | Delete everything held for them |
| `POST /v1/handoffs/{id}/acknowledgement` | Staff | Acknowledge a handoff |
| `POST /v1/handoffs/{id}/resumption` | Staff | Return the task to the agent |

A turn returns a status:

| Status | Meaning |
|---|---|
| `completed` | The agent answered. |
| `handed_off` | A person has the task. |
| `held` | No one acknowledged in time, and the user was told to wait. |
| `closed` | No one acknowledged in time, and the task was closed with next steps. |
| `refused` | A gateway refused. |
| `failed` | A dependency failed; the user may try again. |

The result also carries `reason`, `notice`, `handoffId`, `promptVersion`, `traceId` and, for a rate limit,
`retryAfterSeconds`.

## 4. Test and evaluate

`tests/<Name>.Tests` hosts the agent in-process with `AgentTestHost<Program>`, which provides fakes for:

- both gateways;
- the handoff channel;
- the prompt store;
- the person issuer;
- the workload identity;
- the registry (the contract's handoff routes).

The shipped tests are the release gate. `evaluation/golden/<agent>.v1.json` is the golden dataset, and
`evaluation/thresholds.json` holds the gate thresholds.

`GoldenDataset_PassesTheGate` runs the dataset through the evaluation harness, using the agent's own turn endpoint
(AR-I03), and applies the gate at the agent's tier. In the regression environment the harness runs the same dataset
against the deployed agent under its own identity ([ADR-0022](../../docs/adr/0022-evaluation-harness.md)).

Add an item for every answer you care about; `docs/evaluation/runbook.md` explains the format.

## 5. Ship

`build/gates.sh` runs in both pipelines (`.github/workflows/agent.yml` and `azure-pipelines.yml`):

- build and tests, including the evaluation suite;
- the conformance scan;
- vulnerable packages;
- an SBOM;
- a secret scan.

`mcp-guardrail.yml` keeps every MCP endpoint on the gateway.

On the main branch the pipeline also builds the image (chiseled, non-root), scans it, pushes it by digest, signs it
and attaches the SBOM.

The `identity` stage then provisions the agent's identity in each environment from the platform's application agent
template (ADR-0024, ID-03):

- one user-assigned managed identity per environment, in that environment's designated resource group;
- tagged with class, sponsor, registry id and environment;
- federated with the environment's cluster for the agent's service account.

Set `registryAgentId`, `registrySponsorId` and each cluster's issuer as pipeline variables. Register the stage's
`agentPrincipalId` output in the registry for the environment, and put `agentClientId` in the environment's
`workloadIdentity.clientId`. An identity created any other way is refused.

The stage runs one deployment job per environment (`agent-identity-<environment>`) under that environment's
provisioning service connection, `agent-identity-provisioner-<environment>`, which carries the platform team's approval
check. The step refuses an identity that already belongs to another agent or is federated with another subject; ask
the platform team to change an existing identity's subject.

Deploy with the platform-service chart and `deploy/values.yaml`:

- **Egress:** only the two gateways, the identity authority, the prompt store, the state store and the handoff channel
  (AR-02).
- **Replicas:** three at rest, scaling to nine.

`docs/runbook.md` covers:

- an outage;
- a wrong answer;
- a provider outage;
- a guardrail block storm;
- unacknowledged handoffs.

Extend it for your domain.

## Migrating an existing agent

Agents on another SDK move to this template (AR-O03): its turn endpoint replaces their loop, and their tools and
models stay where they are, behind the gateways. `docs/migration/playbook.md` covers the gateway side.
