# ADR-0021: Agent SDK and Reference Agent

**Status:** Accepted and built.
**Date:** 2026-11-07

## Context

The stack needs one approved agent stack (AR-F01) with an SDK that implements the agent-side primitives once (AR-F04):

- token acquisition;
- dual-token propagation;
- next-call deny;
- structured denial handling;
- human handoff.

Around those primitives it also needs:

- a bounded loop (AR-F07);
- state that is sealed, scoped and deletable (AR-F06, AR-05);
- prompts from the store (AR-I02);
- telemetry (AR-I01);
- an evaluation entry point (AR-I03);
- a reference template with tests and pipelines (AR-F05).

The SDK's model client must target only the LLM gateway, and its tool client only the MCP gateway (AR-F03).

The owner chose .NET 10, the platform's stack, as for the MCP server SDK (ADR-0020). The rest was decided during
unattended work, under the standing instruction to choose the most secure option that stays easy to maintain.

## Decision

### 1. One stack: `Agent.Sdk`, and an agent that is configuration

- **Packages:**
  - `src/Agent/Agent.Sdk` is the SDK.
  - `Agent.Sdk.Testing` is the test kit.
  - `templates/agent` is the reference agent (`ClaimsAssistant`).
- **Approved stack:** `config/approved-stack.yaml` lists one agent SDK, `gatewaygovernance-agent-sdk`.
  - Agents on other SDKs are legacy until the sunset date, then fail (AR-O03).
  - A new agent on anything else needs a deviation ADR (AR-A01, AR-G01).
- **An agent is short:**
  - `builder.AddGovernedAgent()`;
  - `app.MapGovernedAgent()`;
  - configuration: the model, the system prompt's name, the loop bounds and the handoff routes.

  The reference agent has no other code.
- **Packaging:** the agent is an API service (AR-F02) with a turn endpoint, whole or streamed (AR-N03). Its process
  holds no state: conversations live in the platform state store (AR-N02).

### 2. Identity: the agent's own, and the person's, never mixed

- **The agent's token (AR-01, AR-F04):**
  - It comes from workload identity federation: the platform projects a signed workload token into the pod, and the
    identity provider exchanges it for an access token. This is client credentials with a JWT client assertion
    (RFC 7523), which Entra, Keycloak and others support.
  - There is no setting for a key, a client secret or a password.
  - Tokens are cached in memory only, until two minutes before they expire.
  - *Reason:* vendor neutral, nothing to leak, and rotation is the platform's job.
- **The person's token:**
  - It is validated on every call to the agent's API: trusted issuers for people (HI-04), the agent's audience, the
    API scope (EB-02) and a persona.
  - It is then forwarded unchanged to both gateways in `X-Subject-Token` (HI-02).
  - The gateways must accept the agent's audience for subject tokens.
- **Only built-in identity provider types:** no plugins, and no controls that could weaken validation.
  `AddTrustedIssuers` in Platform.Identity is shared with the MCP server SDK.

### 3. Two gateway clients, and nothing else

- **`LlmGatewayClient`:** OpenAI-compatible chat completions at the LLM gateway.
  - It sends the agent's token, the person's token and `X-Prompt-Version`.
  - **Streaming:** text passes through as the gateway releases it. A refusal before or during the stream becomes a
    structured `GatewayRefusal`.
  - **Retries:** the standard resilience policies retry failures only, never a refusal or a rate limit. The turn
    reports when to retry instead.
- **`McpGatewayClient`:** an MCP session per turn through the MCP gateway, with both tokens.
  - A handler turns the gateway's JSON-RPC refusals (`data.reason`, `data.class`) into `GatewayRefusal`.
  - It has a timeout and no retries, because a tool call may write.
- **No other route:** neither client can be pointed anywhere but its gateway.
  - The release-gate scan fails an agent that references a model provider SDK, a second agent framework, its own MCP
    client, a vector store, a database client or a credential library (AR-F03, AR-G01, AR-F09, AR-01).
  - Network policy limits egress to the two gateways, the identity authority, the prompt store, the state store and
    the handoff channel (AR-02).
  - The endpoint guardrail workflow stays in the template (MG-01).
- **Error class from the LLM gateway:** its error body now carries `class` beside `code` (an additive field), so the
  SDK classifies refusals without depending on gateway code.

### 4. The bounded loop and how it reacts to refusals (AR-F07, AR-F04)

- **A turn:** the system prompt from the store, the conversation, and the person's message. Model calls and tool calls
  follow until the model answers.
- **Bounds:**

  | Bound | Default | Ceiling |
  |---|---|---|
  | Tool rounds | 8 | 32 |
  | Time | 60 s | 5 minutes |
  | Tokens per turn | 32,000 | none |
  | Consecutive tool failures | 2 | none |

  - An agent cannot raise a bound above its ceiling.
  - A stop is a structured result (`handed_off`, with the bound as the reason), carries an
    `agent.turn.stop_reason` span attribute, and raises a handoff.
- **Refusals, by class and reason:**

  | Refusal | What the agent does |
  |---|---|
  | Guardrail block (`content_unsafe`, `completion_blocked`, `prompt_blocked`, `inspection_blocked`) | Hands off (`high_risk_output` or `guardrail_block`) |
  | The agent is barred (`agent_denied`, `agent_suspended`, `deny_all`, `agent_not_active` and similar) | Stops at once with a notice: next-call deny (EP-01) |
  | Rate limit | Returns `refused` with `retryAfterSeconds` |
  | Upstream | Returns `failed` |
  | A refused tool | The model reads a tool error, and the turn goes on |

### 5. Human handoff (AR-F11 to AR-F15)

- **Triggers, always on:**
  - the user asks (a call to the API, or the model's built-in `request_human_handoff` tool);
  - a guardrail block or a regulated-data event;
  - low confidence (the same tool);
  - repeated tool failures;
  - a high-risk answer;
  - a bound.
- **Routing (AR-F12): routes are contract terms.** The agent's access contract declares one route per granted
  persona:
  - the receiving role;
  - the channel name;
  - the acknowledgement SLA;
  - the fallback;
  - whether the transcript may be sent;
  - whether the role is a person reachable in real time.

  The routes go through the same submit, review and approval as the grants, and once any route is declared, every
  granted persona must have one.
  - **Reading them:** the agent reads its own routes and risk tier at `GET /v1/self/handoff` with its workload identity.
    This needs the new `Registry.Agent` role, and the endpoint takes no parameter that could name another agent. The
    agent reuses them for a minute.
  - **Fail closed:** if the routes cannot be read, the turn fails rather than run without a way to a person.
  - **Tier 3 and above:** a route that is not real time is not used, so its persona is not served.
  - **No route, no service:** a persona without a route is not served, so no user can be dropped silently.
  - **Channels:** the agent's deployment resolves a channel name to an HTTP endpoint, called with the agent's token. A
    staff queue, a contact-centre transfer or a ticket system sits behind a small adapter. A channel the deployment
    does not define runs the fallback.
  - **Development only:** routes may come from configuration in Development; startup refuses that anywhere else.
- **Payload (AR-F13):** the handoff id, the receiving role, the persona, the person's reference, the trigger, the trace
  id, the open request and a summary.
  - The summary is redacted with the platform's detectors unless the route allows the transcript.
  - The transcript itself is sent only where the route allows it.
- **Fallback (AR-F14):** the conversation is marked handed off before delivery, so the agent stops whatever the
  channel does.
  - If delivery fails, or no one acknowledges within the SLA, the fallback runs: hold with a notice, or close safely
    with next steps and the reference.
  - A sweeper on every replica runs fallbacks, and is idempotent.
- **Return (AR-F15):** only a staff persona can return the task (`POST /v1/handoffs/{id}/resumption`).
  - Acknowledging or returning also needs the handoff's receiving role among the caller's scopes or roles, and is
    refused to the person the handoff is for. A staff persona is never served: startup refuses a configured route
    for one, and a contract route for one is ignored.
  - The return is audited with that person's identity (AU-01).
  - It continues the handoff's trace.
  - The agent never resumes on its own.
- *Reason for contract terms:* where a person's task goes, and how fast someone must take it, is an access decision
  that compliance reviews, like the grants themselves. Keeping it in the contract also keeps one system of record.

### 6. State, prompts, audit, logs and telemetry

- **Conversation state (AR-F06, AR-05):**
  - **Sealed:** AES-256-GCM with a key from the secret store, with the storage key as associated data, so a blob does
    not decrypt under another person's key.
  - **Keyed without identifiers:** storage keys hold an HMAC-SHA-256 pseudonym of the person and the conversation, never
    an identifier; its key is derived (HKDF) from the secret-store key, so a key cannot be found by hashing guesses.
  - **Bounded:** it expires with the session (8 hours by default, at most 24) and keeps a bounded number of messages.
  - **Deletable:** one call deletes everything held for a person (`DELETE /v1/me/context`). It also anonymizes their
    handoff records (the person and conversation are removed, a waiting one is closed).
  - **Audited:** every read, write and deletion records an `agent.context` event with the person and the trace id.
  - **No memory across sessions:** there is no persistent memory, so no regulated data outlives a session without a
    contract.
  - **Key required:** the key is mandatory outside Development.
- **Prompts (AR-I02):**
  - Resolved at run time by name and label from the control-plane prompt store, through a small vendor-neutral HTTP
    contract.
  - Cached for a minute, so a new version reaches running agents without a deploy.
  - A version whose text does not match its published hash is refused, and the turn fails rather than run on an
    unknown prompt.
  - The hash arrives in the same response as the text, so it detects corruption, not a party that can rewrite the
    response. The store is therefore reached over HTTPS outside Development (as are the handoff channels), and signed
    prompt versions verified against a pinned key are a deferred item.
  - A directory source exists for Development only.
- **Audit (AR-F13 to AR-F15):** handoff steps record an `agent.handoff` event (raised, acknowledged, fallback,
  resumed). A turn is refused while audit is down.
- **Logs (AR-03):** platform log redaction is forced on, and `Sensitive<T>` (now in Platform.Security) keeps regulated
  values out of text.
- **Traces (AR-I01):**
  - Spans: `invoke_agent`, `chat` and `execute_tool`, with the OpenTelemetry GenAI attribute names.
  - The prompt version is on each span.
  - Stop reasons, refusal reasons and handoff triggers are span attributes.
  - The trace continues into both gateways.
- **Metrics:** turns by status, turn duration and handoffs by trigger.

### 7. The test kit, evaluation and the template

- **Test kit:** `AgentTestHost<Program>` hosts the agent as deployed, with:
  - fake LLM and MCP gateways that speak the real wire shapes and refusals;
  - a fake handoff channel;
  - an in-memory prompt store;
  - a test workload identity;
  - a person issuer (shared with the connector kit through Platform.Testing);
  - a manual clock for SLAs.
- **Evaluation (AR-I03):** the evaluation harness ([ADR-0022](0022-evaluation-harness.md)) runs datasets through the
  agent's own turn endpoint, under the identity it is given, so it exercises the production path. The test kit supplies
  the harness tokens, and the template's golden dataset and gate are part of its tests, so they are a release gate
  (AR-I04).
- **Template:** `templates/agent` is a `dotnet new` template (`governed-agent`) with:
  - the reference agent and its tests;
  - `build/gates.sh`, shared by the GitHub workflow and `azure-pipelines.yml`:
    - build and tests, including the evaluation suite;
    - the conformance scan;
    - vulnerable packages;
    - an SBOM;
    - a secret scan.
  - the endpoint guardrail workflow;
  - a chiseled, non-root, signed image;
  - deployment values with workload identity and restricted egress;
  - the inherited runbook (AR-O02);
  - the onboarding guide.

## Consequences

- **New items:**
  - projects: `Agent.Sdk`, `Agent.Sdk.Testing`, `Platform.Testing`, and the reference agent in `templates/agent`;
  - audit events: `agent.context` and `agent.handoff`;
  - the `class` field in the LLM gateway's error body;
  - contract handoff routes (`handoff` in `config/contracts`), carried in the effective policy;
  - the `Registry.Agent` role and `GET /v1/self/handoff`.
- **Replaced:** the previous agent seed (`McpGatewayClient.cs` with `Azure.Identity`) is gone. The scan now refuses
  `Azure.Identity`, because identity is an SDK primitive.
- **Not covered yet:**
  - **The low-code platform for enterprise agents (AR-F10):** a separate selection.
  - **The prompt store itself:** a control-plane component. The SDK consumes its contract.
  - **Adoption rows:** the inventory of existing agents (AR-A02), their migration (AR-O03), and new agents starting on
    the template (AR-A03).
  - **Environment evidence:** SDK overhead under load (AR-N01), a pod-kill test (AR-N02), the egress test (AR-02), and
    a deploy to non-production (AR-F05).

## Verification

| Req | Verification |
|---|---|
| AR-01 | `IdentityStateAndPromptTests.MissingWorkloadIdentity_FailsTheTurn`; `HandoffAndPrimitiveTests.WorkloadCredential_UsesTheProjectedToken`; conformance scan refuses `Azure.Identity` |
| AR-03 | Forced redaction (`ObservabilityExtensions.RequireRedaction`); `ClaimsAssistantTests.GuardrailBlocks_HandOffToAPerson` (redacted summary) |
| AR-05, AR-F06 | `IdentityStateAndPromptTests.State_IsSealedAndAudited`, `SealedState_CannotBeMovedBetweenPeople`, `Conversations_AreScopedPerPerson`; `HandoffAndPrimitiveTests.DeletedContext_AnonymizesHandoffs`; `ClaimsAssistantTests.People_CanDeleteTheirContext` |
| AR-F03, AR-G01, AR-F09 | `ClaimsAssistantTests.Agent_ConformsToTheScaffold`, `Turns_GoThroughBothGatewaysWithBothTokens`; `HandoffAndPrimitiveTests.ConformanceScan_FindsForbiddenReferences` |
| AR-F04 | `LoopTests.BarredAgents_StopAtTheNextCall`, `RateLimits_ReportWhenToRetry`, `RefusedTools_BecomeToolErrors`; `IdentityStateAndPromptTests.UnacceptableCallers_AreRefused` |
| AR-F05, AR-I04 | The template's tests and gates run in CI unchanged; the conformance command runs in CI |
| AR-F07 | `LoopTests.ToolIterations_AreBounded`, `Tokens_AreBounded`, `Time_IsBounded`; `HandoffAndPrimitiveTests.UnsafeOptions_AreRefused` |
| AR-F11, AR-F12 (contract terms) | `ContractHandoffRouteTests`; `HandoffTermsTests` (registry: approved routes reach the policy and the agent's own view, never another agent's); `HandoffAndPrimitiveTests.Routes_ComeFromTheContract`, `HigherTiers_NeedRealTimeRoutes`, `UnreadableRoutes_FailClosed` |
| AR-F11 to AR-F15 | `LoopTests.RepeatedToolFailures_HandOff`, `WithheldStreams_HandOff`; `HandoffAndPrimitiveTests.FailedDeliveries_FallBackAtOnce`, `AcknowledgedHandoffs_DoNotFallBack`, `StaffActions_NeedTheReceivingRole_AndNeverTheSubject`, `StaffPersonas_AreNeverServed`, `Payloads_CarryTheTaskForThePerson`; `ClaimsAssistantTests.UnacknowledgedHandoffs_FallBack`, `OnlyStaff_ReturnTheTask`; `IdentityStateAndPromptTests.PersonasWithoutARoute_AreNotServed` |
| AR-I02 | `IdentityStateAndPromptTests.PromptVersions_ApplyWithoutADeploy`, `TamperedPrompts_AreRefused`; `HandoffAndPrimitiveTests.PlainHttpEndpoints_AreRefusedOutsideDevelopment` |
| AR-I03 | `ClaimsAssistantTests.EvaluationSuite_Passes` |
| AR-N03 | `LoopTests.Answers_Stream`, `WithheldStreams_HandOff` |
