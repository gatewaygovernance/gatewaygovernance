# ADR-0012: Agent Identity, Personas and Risk Tiers

**Status:** Accepted for build.
**Date:** 2026-11-05

## Context

Identity, personas and the sponsorship lifecycle (WP3), and risk tiers (WP4), both change the registry's data model, so they are designed and migrated
together. Today:

- **Personas** are plain strings in each compliance profile (`personas: [pharmacy_user, ...]`). They have no owner,
  audience, identity provider or assurance level, and an organisation cannot add one without editing a regulation's
  file. AS-01 is blocked on this.
- **Environments** are value objects holding an environment type and a principal id. An identity cannot be suspended
  in one environment only, and there is no record of what credential it uses or where it is allowed to run.
- **Risk** is a tier from 1 to 4 that the registrant declares, approved through `RiskAssessment`. Nothing derives it
  from what the agent can reach or do, and nothing re-tiers an agent when its contract widens. ADR-0011 left the rules
  for registry-set control floors to this ADR.
- **Lifecycle** has no expiry, no recertification campaign, no handling of a departed sponsor, and retirement only
  changes a state.

The design follows the platform's standing rules: modular components, vendor and industry neutral, and configuration
reviewed in git and applied through the pipeline. Every decision below was agreed in the design Q&A of 2026-11-05.

## Decision

### 1. Personas are registry records, defined in YAML

A persona is a registry entity. It is defined in `config/personas/*.yaml` and applied by the ConfigApplier, like
servers and agents. Personas are specific to an organisation, not to a regulation, so they move out of the compliance
profiles. Profiles only constrain them, for example by saying which personas may reach a regulated category.

```yaml
# config/personas/pharmacy.yaml
personas:
  - id: pharmacy_user
    name: Pharmacy staff
    audience: internal                 # internal | external
    identityProvider: entra-corporate  # the gateway identity provider whose tokens carry this persona
    assurance: { ial: 2, aal: 2, fal: 2 }   # NIST SP 800-63
    regulatedCategories: [phi]         # data this persona may ever be granted
    ownerEmail: pharmacy-lead@example.com
    reviewBy: 2027-06-30
    status: live                       # live | reserved
```

- Grants may target only `live` personas. A grant over a regulated category also needs the persona to list that
  category.
- **Assurance levels** follow NIST SP 800-63 (IAL, AAL, FAL, each 1–3), which is neutral across vendors and
  industries.
  - A profile can require minimum levels for regulated categories, for example AAL2 for PHI. A grant that falls short
    is refused.
  - The gateway's existing MFA checks remain the runtime evidence.
- A persona past its `reviewBy` date is reported. After a grace period set in the profile, it is treated as
  `reserved`, and its grants stop being enforceable.
- A standalone gateway keeps using persona ids in its policy file. Persona records are a registry feature.

### 2. Each agent environment is an identity record

`AgentEnvironment` becomes an `AgentIdentity` entity, one per environment (SP-01, ID-01). It holds:

| Field | Purpose |
|---|---|
| `environment`, `principalId`, `identityProvider` | Who the agent is in that environment, and which IdP vouches for it |
| `state` | `active`, `suspended` or `disabled`, independent per environment (suspend prod without touching staging) |
| `credentialKind` | `federated`, `certificate` or `secret`: what the reconciler and retirement must revoke |
| `boundaryTags` | Where the identity may run (network zone, cluster, tenant), checked by the reconciler (HI-03) |
| `sponsorOverride` | Optional per-environment sponsor (e.g. a lab sponsor for dev) |
| `lastSeenAt` | Updated from gateway audit, so unused identities show up |

The gateway policy for a principal carries that identity's state. A suspended identity is refused like a suspended
agent.

The policy also carries `identityProvider`, and every enforcement point (both gateways and the MCP server SDK under
passthrough) refuses an actor token from any other provider as `agent_not_registered`; with no provider recorded, the
principal is accepted only while exactly one provider is trusted for agents (`AgentProviderBinding`, security audit).

Outside Draft only an identity administrator adds, changes, relabels or removes identities
(`PUT /v1/agents/{id}/identities`); one added to a live agent starts suspended. An environment holds at most one
identity that is not disabled, a disabled identity is kept and its principal never reused, and a principal belongs to
one agent only (validated, and enforced by a database trigger); principal lookups fail closed if two agents match.

### 3. Provisioning goes through an adapter interface; the first adapter is "external"

One-call onboarding (ID-F01, RG-I01) provisions an identity, binds the sponsor, registers the agent and issues gateway
credentials. Identity creation goes through `IIdentityProvisioner`.

- **The built-in adapter is `external`.** The identity is created elsewhere, in any IdP or cloud, and the pipeline
  supplies its principal id. Nothing in the core depends on a vendor.
- **Cloud adapters ship later as plugins**, using the same signed-plugin model as gateway identity provider types.
  Entra managed identity, Okta, Keycloak and AWS IAM are all candidates.
- **Retirement uses the adapter too.** When it revokes, retirement completes automatically. When it cannot, which is
  the case for `external`, see decision 8.

### 4. Risk tier: five axes, highest wins

A `RiskAssessment` scores five axes from 1 to 4 (GV-G11). The tier is the highest axis score, so one high-risk axis
cannot be averaged away.

| Axis | Scored from |
|---|---|
| Persona | The riskiest granted persona (external audience, low assurance) |
| Regulated data | The most sensitive data class the contract grants |
| Action | Read, write, or irreversible (tools declare `writes`/`idempotent`, WP5) |
| Output impact | Whether output reaches a person, a system of record, or an external party |
| Channel | Where the agent runs and who can invoke it (internal, partner, public) |

The scoring rules live in the compliance profile, under `riskAxes`, so they are specific to each regime and need no
code. The registry proposes axis values from the agent's contract, personas and catalog. An assessor can raise a value
but never lower it below the computed one.

### 5. Separation of duties on assessments

- **The proposer**, an enterprise architect or the sponsor, proposes all five axes.
- **Security confirms the data and action axes.** A person with the security reviewer role must confirm those two,
  because they drive regulated access and write capability. That person cannot be the proposer.
- **Tier approvals still apply** (`riskTierRules`), for example tier 4 needs three approvers.
- **Re-tiering (GV-G12):** a contract change that adds a persona, a regulated data class, a write tool or a channel
  marks the agent "re-tier required". The agent cannot be activated, or its new contract made enforceable, until a
  new assessment is approved. The baseline is the latest approved version, or else the latest revoked one; a first
  version is held to the declared scope (no persona or tool action scoring above the effective tier), and no grant may
  reach a regulated category the agent does not declare.
- **Effective tier:** the highest of the declared tier and every approved assessment's tier; an unapproved
  assessment never lowers it.

### 6. Tiers raise controls through profile `tierControls`

Each profile lists what each tier requires: control floors, and the requirements GV-G07 to GV-G10 list for each tier.

```yaml
# compliance profile excerpt
tierControls:
  - tier: 3
    floors: { MG-06: enforce, MG-02: enforce, MG-05: enforce }   # no shadow or audit relaxation at tier 3+
    requireHumanApprovalForWrites: true
  - tier: 4
    floors: { MG-06: enforce, MG-02: enforce, MG-05: enforce, ID-01: enforce }
    requireHumanApprovalForWrites: true
    maxSessionMinutes: 30
```

- **Validation:** a profile is rejected if a higher tier is looser than a lower one, whether in a floor, a flag or a
  limit. Several profiles combine strictest-wins.
- **Floors reach the gateway:** the registry puts the tier's floors in the agent's effective policy (`ControlFloors`,
  ADR-0011 decision 5), along with the tier itself, which WP6 uses to key inspection.
- **Precedence:** floors only ever raise a control, and they outrank a contract's shadow period.

### 7. Lifecycle timings come from the profile, per agent class

Each profile sets a `lifecycle` section per agent class. A deployment with no profile uses platform defaults (listed
below), and the strictest profile wins.

```yaml
lifecycle:
  enterprise: { expiresAfterDays: 90, recertifyEveryDays: 90 }    # renewal on attestation
  application: { recertifyEveryDays: 365 }
  sponsorDepartureGraceBusinessDays: 5
  personaReviewGraceDays: 30
```

- **Expiry and recertification:** agents get `ExpiresAt` and `RecertificationDueAt` (LC-03, SP-05). A recertification
  campaign lists the agents that are due. It reviews scopes accumulated since the last cycle, and records the decision:
  renew, reduce or retire.
- **Platform defaults:** enterprise agents expire after 90 days, application agents recertify every 365 days, a
  departed sponsor has 5 business days, and personas have a 30-day review grace.

### 8. Sponsor departure and retirement

- **Departure signal.** A vendor-neutral endpoint (`POST /v1/people/{id}/deactivation`, pipeline role) records that a
  person has left. HR or IdP webhooks (SCIM, Entra, Okta) reach it through small adapters, and the existing
  reconciliation job polls the directory adapter to catch missed events.
  - A departure starts the profile's grace timer for every agent that person sponsors.
  - If nobody is reassigned before it ends, the registry suspends the agent, applies the EP-01 deny, and asks the
    provisioner to revoke credentials.
- **Retirement is a resumable process (LC-02).** Every step is timed and audited, and the process resumes after a
  failure. The steps, in order:
  1. Apply the EP-01 deny, so the agent is stopped at once.
  2. Revoke the agent's contracts.
  3. Disable each identity through the provisioner.
  4. Set the registry state.
- **When the adapter cannot revoke** (`external`): the deny and the contract revocation still happen at once. The agent
  then stays `retiring`, with a revocation task the identity's owner must confirm, and it is reported until confirmed.
  The security outcome is immediate, and the follow-up is tracked rather than assumed.

### 9. Roles and separation of duties (SP-06)

New roles: `IdentityAdmin` (identities and personas), `SponsorAssigner` (reassigns sponsors), `SecurityReviewer`
(confirms the data and action axes) and `DetectionOwner` (owns WP7 detection content).

One principal cannot both create and approve an agent, and cannot both sponsor and approve it. This is enforced in the
domain, as SoD rules are today.

The same rule covers contract, break-glass, risk-assessment and recertification approvals, counts per-environment
sponsors, and fails closed: a caller with no person record (or a subject on two records) is refused. Only people
synchronisation (pipeline or `IdentityAdmin`) sets a person's subject or active flag, and the sponsor and creation path
are fixed at registration (`PUT /v1/agents/{id}` refuses to change them).

### 10. Sponsor view and lifecycle events

- **Sponsor view.** `GET /v1/me/agents` lists the caller's sponsored agents (ID-F04, SP-04), with:
  - purpose and audience (new agent fields)
  - regulated-data reach and active grants
  - tier, and recertification and expiry dates
- **Lifecycle audit events** (ID-I03, AU-01) are forwarded to the SIEM: identity created, sponsor changed, scope
  changed, suspended, promoted, deny or undeny, and credential issued or failed.

### 11. Migration keeps everything running

- **Personas:** each profile persona string becomes a persona record. It is `live` but flagged "needs review" and has
  no owner. The gap list reports these.
- **Identities:** each environment principal becomes an `active` identity record with `credentialKind: federated` and
  no boundary tags.
- **Risk tiers:** the declared tier stays as the agent's tier, flagged "legacy tier", until a five-axis assessment
  replaces it. Floors apply from the legacy tier, so nothing gets weaker.
- No agent is suspended by the upgrade. The completeness report lists the review backlog.

## Consequences

- AS-01 is unblocked. Personas become governed records with owners and assurance levels, and grants are checked
  against them.
- The ADR-0011 control floors get their source: the risk tier, through profile `tierControls`.
- The registry remains the only component that knows about personas, tiers and lifecycle. The gateway receives only
  persona ids, the tier, the floors and the identity state in the effective policy, so a standalone gateway is
  unaffected.
- **New configuration:** `config/personas/`, and the profile sections `riskAxes`, `tierControls` and `lifecycle`. The
  profile schema, the ConfigApplier and the profile loader all change.
- **New background work:** expiry and recertification sweeps, departure timers and the retirement process. These run
  in the registry's existing hosted-job pattern, with job-health alerts (LC-04).
- **Build order, in four slices with one migration each:**
  1. Personas and identities.
  2. Risk axes, separation of duties and re-tiering.
  3. Tier controls and floors in the policy.
  4. Lifecycle (expiry, recertification, departure, retirement), roles, the sponsor view and events.

## Implementation status

**Slice 1 (2026-11-05)** is built:

- **Personas** are a `Persona` aggregate in the `personas` table, served at `/v1/personas`. Writes go through the
  configuration path: pipeline only while MG-08 is enforced, via `config/personas/*.yaml` and the ConfigApplier.
  - Profile persona strings are seeded at startup as records flagged `needsReview`, reaching their profiles'
    regulated categories.
  - Grants are checked against the records: registered and usable, within the persona's regulated categories, and at
    or above the profile's `assuranceRequirements`.
- **Agent environments** are `AgentIdentity` records. Each has a provider, credential kind, boundary tags, sponsor
  override, state and last-seen time.
  - `POST /v1/agents/{id}/identities/{environment}/state` suspends, resumes or disables one identity. It currently
    needs Admin; slice 4 adds `IdentityAdmin`.
  - The policy carries `IdentityState`. The gateway refuses a non-active identity with `identity_not_active`, and the
    registry stops granting to it.
- **Migration** `PersonasAndIdentities` creates the personas table and backfills existing identities as active and
  federated.
- **Not yet built:** `lastSeenAt` is stored but nothing updates it yet; slice 4 feeds it from gateway audit. The
  provisioning adapter interface also comes with onboarding in slice 4.


**Slice 2 (2026-11-05)** is built:

- **Axis scoring:** profiles may set `riskAxes` (value-to-score maps per axis). They compose to the highest score per
  value, over platform defaults (`RiskAxisRules.Default`).
- **Proposing:** `POST /v1/agents/{id}/risk-assessments/five-axis` proposes an assessment.
  - The registry computes the persona axis from the audience of each persona the latest contract grants, and the data
    axis from the granted data classes and the agent's declared categories, with `regulated` for any regulated
    category.
  - The proposer may raise those two axes, never lower them, and declares action, output impact and channel.
  - The tier is the highest axis.
- **Confirmation:** a new `Registry.SecurityReviewer` role confirms the data and action axes at
  `.../security-confirmation`, and cannot be the proposer. Activation also requires the confirmation for a five-axis
  assessment.
- **Re-tiering:** contract approval refuses a version that adds a persona or a regulated data class over the agent's
  approved contract (`risk.retier_required`). It is accepted once a confirmed five-axis assessment that covers the new
  reach has the approvals its tier requires.
- **Legacy assessments:** declared-tier assessments still work for activation, but never satisfy a re-tier.
- **Migration:** `FiveAxisRiskAssessments` adds the new columns.
- **Not yet built:** the action axis is declared until tools declare `writes` and `irreversible` (WP5). Channel and
  output impact remain declared.

**Slice 3 (2026-11-05)** is built:

- **Tier controls:** profiles may set `tierControls`, which give a control's lowest mode per tier.
  - Validation rejects a higher tier that drops or lowers a lower tier's floor.
  - Composition takes the strictest floor across profiles and lower tiers, so the result is monotonic even when
    profiles cover different tiers.
- **Starter floors:** the shipped HIPAA, PCI DSS, GLBA and NIST 800-53 profiles set them.
  - Tier 3: MG-02, MG-05 and MG-06 at enforce, so default deny, rate ceilings and inspection are never relaxed by
    shadow or audit mode.
  - Tier 4: also ID-01 and PL-01.
- **Policy:** the effective policy carries `RiskTier` and that tier's `ControlFloors`.
  - The tier is the agent's declared tier, or its latest approved assessment's tier if that is higher.
  - The gateway applies the floors through `PolicyControls`. The registry applies the ID-01 floor itself when
    building the policy.
- The other per-tier requirements in decision 6 were built later; see the PL-09 and PL-10 note below.

**Slice 4 (2026-11-06)** is built:

- **Lifecycle timings:** profiles may set `lifecycle` (expiry and recertification per agent class, sponsor departure
  and persona review grace). The shortest value any profile sets wins, over the platform defaults.
  - Activation schedules `ExpiresAt` and `RecertificationDueAt`. Agents active before the upgrade are scheduled from
    the first sweep, so none is suspended by the upgrade.
  - The persona review grace now comes from the profile.
- **Lifecycle sweep:** a hosted job (`Lifecycle:Interval`, default 15 minutes; `POST /v1/lifecycle/sweeps` on demand)
  suspends agents past expiry or recertification, suspends agents whose departed sponsor was not reassigned in time,
  and resumes retirements. Each pass is recorded in the audit trail. Gauges `registry.lifecycle.revocations_pending`
  and `registry.lifecycle.lapsed_active` drive the job-health alerts (LC-04).
- **Recertification:** `GET /v1/recertifications/due` is the campaign, listing the grants added since each agent's
  last recertification. `POST /v1/agents/{id}/recertifications` records renew, reduce or retire. The reviewer is an
  approver who is neither the registrant nor the sponsor. Reduce and retire need notes; a reduction goes through the
  contract workflow.
- **Sponsor departure:** `POST /v1/persons/{id}/deactivation` (pipeline or `IdentityAdmin`) deactivates the person,
  removes their per-environment sponsorships, and starts the business-day timer for each agent they sponsor. At the
  deadline the agent and its identities are suspended and their credentials revoked through the provisioner.
  `PUT /v1/agents/{id}/sponsor` (`SponsorAssigner`, never to themselves) reassigns. Reactivation then goes through the
  activation guards, which refuse a vacant sponsor, an expired agent or an overdue recertification.
- **Retirement:** `POST /v1/agents/{id}/retirement` (Admin) runs the resumable process: deny (`retiring`), revoke
  contracts and break-glass grants, disable identities and revoke credentials, retire. The transitions endpoint refuses
  `retired`. With the `external` adapter the agent stays `retiring` until an `IdentityAdmin` confirms each revocation
  (`POST /v1/credential-revocations/{id}/confirmation`).
- **Provisioning:** `IIdentityProvisioner` with the built-in `external` adapter (`Registry:Provisioning:Adapter`). An
  unknown adapter name fails startup. An adapter failure leaves the revocation pending, never lost.
- **Roles:** `Registry.IdentityAdmin` (identity states, revocation confirmations), `Registry.SponsorAssigner` and
  `Registry.DetectionOwner`. The identity state endpoint now needs `IdentityAdmin`, not Admin. Approval and activation
  refuse the agent's registrant (`sod.creator_approval`) and its sponsor (`sod.sponsor_approval`), matched by
  subject.
- **Sponsor view:** `GET /v1/me/agents`, with purpose and audience (new optional agent fields), regulated reach, grants
  in force, tier and dates.
- **Lifecycle events:** identity created and state changed, sponsor changed and departed, scope changed, state
  changed, recertified, credential revoked or pending. Each is recorded in the audit trail as `AgentLifecycle` with
  its kind as the action (exported to the SIEM), and published on `agent-lifecycle`.
- **Last seen:** the invocation audit ingestor updates each identity's `lastSeenAt`, at most hourly.
- **Migration** `IdentityLifecycle` adds the agent and person columns, and the `recertifications` and
  `credential_revocations` tables.
- **One-call onboarding** (follow-up, 2026-11-06): `POST /v1/agents/onboard` (`IdentityAdmin`) registers the agent in
  Draft and issues a gateway key for one identity (`prod` by default) in one transaction. It is idempotent by external
  key: a repeat returns the agent and issues a key only when the identity holds no usable one, and a different sponsor
  is refused (`agent.onboard_conflict`). The identity principal is supplied, as the `external` adapter requires.
- **Not yet built:**
  - The `ProvisionAsync` side of the provisioner, which only a vendor adapter can implement.
  - Vendor provisioner plugins.
  - Polling the directory for missed departures was built later; see the departure poll note below.
  - Credential issued or failed events, which come with onboarding. Gateway deny and undeny are already in the trail as
    mirrored enforcement records.

**AS-01 runtime check (2026-11-07)** is built:

- **Policy:** the effective policy lists each granted persona with its identity provider, minimum AAL and, for an
  external persona that reaches regulated data, minimum IAL (`PolicyPersonaDto`). The AAL is the persona's own,
  raised to the profile's `assuranceRequirements` for each regulated category its grants reach. A regulated category
  with no profile requirement needs AAL2, the NIST SP 800-63 level for personal data. A grant whose persona has no
  record gets AAL3, so it cannot be used below it.
- **Evidence:** each gateway identity provider maps its `acr` and `amr` values to levels (`assurance` in the provider
  configuration, with an optional numeric `ialClaim`). Without a mapping a token proves AAL1 and IAL1; the shared MFA
  methods prove AAL2. AAL3 and any IAL above 1 must be mapped, so a provider never over-states assurance.
- **Enforcement:** both gateways compare the subject token with its persona after resolving policy. A persona bound
  to an `identityProvider` is accepted only from that provider (`persona_provider_mismatch`); a level below the
  minimum is refused with `assurance_insufficient`. Control AS-01 (agents) sets the mode; audit mode records
  `audit:AS-01:{reason}`.
- **Not built:** FAL. The gateways already require signed, audience-restricted assertions from trusted issuers,
  which is FAL2; FAL3 (holder-of-key assertions) needs an IdP that issues them.

**Tier write approval and session limit (2026-11-07)** are built:

- **Profiles:** `tierControls` entries may set `requireHumanApprovalForWrites` and `maxSessionMinutes` (5-1440).
  Validation rejects a higher tier that drops approval or allows longer sessions. Composition works like the floors:
  approval if any profile requires it at that tier or below, and the shortest limit. The shipped HIPAA, PCI DSS, GLBA
  and NIST 800-53 profiles require approval from tier 3 and limit tier 4 to 30 minutes. The effective policy carries
  the result as `TierRequirements`.
- **Approval (PL-09, MCP gateway):** an answer to an elicitation proves nothing, since the agent controls its own
  client. An approval is therefore a token from the person's own identity provider: a subject token whose RFC 9396
  `authorization_details` holds `{type: mcp_tool_call, server, tool, arguments_digest}`. The digest is
  `sha256:` and the hex SHA-256 of the arguments' canonical JSON (keys sorted by ordinal). The client gets it by
  step-up or CIBA and sends it in `X-Approval-Token`.
  - The gateway requires a trusted subject issuer, the same person as the subject token, issue within
    `maxAgeSeconds` (300 by default), an exact match, and single use through the replay store.
  - A tool that does not declare `writes: false` counts as writing. A refusal (403 `human_approval_required`) lists
    the entry to obtain.
- **Session limit (PL-10, both gateways):** an MCP session older than the limit, or a person who authenticated longer
  ago (`auth_time`, else `iat`), is refused with 403 `session_limit_exceeded`. A subject token without either time
  cannot show its age and is refused.
- **Not built:** recording the approval token's id on the audit event. The allowed call's audit event records the
  subject, and the IdP records the approval.

**Departure poll (2026-11-07)** is built:

- `DeparturePoll` looks up each active person who sponsors a live agent and has a directory subject (Microsoft Graph
  `GET /users/{id}` behind `IPersonDirectory`). A deleted or disabled account is recorded as a departure, through the
  same `SponsorDeparture` path as `POST /v1/persons/{id}/deactivation`, which starts the reassignment timer.
- It runs hourly when `Lifecycle:DeparturePoll:Enabled` is set, and on demand at `POST /v1/lifecycle/departure-polls`
  (pipeline or `IdentityAdmin`). `IdentityProviderId` limits it to one provider's people.
- **Fail safe:** a poll that finds more than `MaxDeparturesPerRun` (25) departures records none and reports
  `halted`, since a mass result points to a directory or mapping fault rather than people leaving.

**Issuance failures and promotion (2026-11-07)** are built (AU-01):

- A refused key issuance is recorded as `credential.issue_failed`, with the rule that refused it. A lifecycle event
  that changes no entity used to be skipped by the save and never reached the trail; it is now chained like any other.
- `POST /v1/agents/{id}/promotion` (Admin) promotes an enterprise agent to its application-class successor (ID-06).
  The successor must already be registered, re-assessed and active (GV-G12). Both agents record `promoted`, and the
  enterprise agent is retired, which revokes its identities and keys.
