# ADR-0011: Control Configuration Model for a Modular Stack

**Status:** Accepted for build. Amended by [ADR-0029](0029-control-keys.md): controls have descriptive keys, not requirement IDs.
**Date:** 2026-11-05

## Context

The platform is meant to become an open-source secure AI stack: agent, MCP gateway, MCP server, LLM gateway, LLM, and
logging and monitoring. An adopter may deploy only one component, for example the MCP Gateway without the AI Registry
or the LLM Gateway. Every deployment goes through a pipeline, so configuration is the interface adopters use to
decide which controls run.

Adopters also come from different industries: healthcare, financial services, government, retail, or none that is
regulated. ADR-0005 already keeps regulation out of code. This ADR applies the same rule to controls: no control's
default or behaviour may assume one industry. Industry-specific requirements come only from the compliance profiles
an adopter activates, and a deployment with no profile is a valid deployment.

Today the controls are switched inconsistently:

- Some have switches, but each in its own options section with its own naming: `Registry:RequireMfa`,
  `Admin:RequireMfa`, `Inspection:TokenClaims:Enabled`, `Backend:VerifyManifests`, `Gateway:AllowShadowMode`, and
  the per-provider `AllowUnscopedTokens`.
- Some are hard-coded with no switch: ID-01 (no regulated grants for non-prod identities) and ID-04 (agent class
  from the creation path).
- Some are invariants and should stay that way: token signature validation and fail-closed audit.
- Development escapes sit next to them with nothing to tell them apart: `AllowInMemory`, `AllowInsecureBackends`
  and `RequireHttpsMetadata`.
- Nothing shows which controls are active in a running deployment, which is the first thing an auditor asks.
- The gateway cannot run without the registry: its policy, including compliance settings, comes only from the
  Registry API.

The decisions below come from the architecture Q&A held on 2026-11-05.

## Decision

### 1. One controls file per component

Each component reads its own file: `controls/mcp-gateway.yaml`, `controls/registry.yaml`, and later
`controls/llm-gateway.yaml`. All of them follow one shared schema.

- The keys are requirement IDs from the project's requirement set (EB-02, HI-05, ...). One requirement can appear in
  several component files when several components implement it. For example, EB-02 will apply to both gateways.
- A control's settings sit inline under its entry, so everything about a control is in one place.
- A component reads only its own file. A deployment never carries entries for components it does not run.
- The file is delivered like other configuration: from the GitOps repository, mounted into `ConfigDirectory`
  (`PlatformConfigurationSources`).
- The file is optional. A missing file, or a control not listed in it, takes the control's declared default,
  which is `enforce` for every security control. An adopter therefore starts secure and only writes down what they
  change.
- An unknown control ID or an unknown setting fails validation, so a typo cannot silently do nothing.

```yaml
# controls/mcp-gateway.yaml
component: mcp-gateway
profiles: [pci-dss, glba]          # any mix of profiles, or none

controls:
  EB-02:
    mode: enforce
  HI-05:
    mode: enforce
    settings:
      packs: [payment-card, financial-account, common-pii]   # default: all built-in packs
  MG-01:
    mode: enforce
    allowPolicyOverrides: true      # lets a contract's shadow period lower it to audit (decision 5)

overrides:
  providers:
    legacy-saas:
      EB-02:
        mode: off
        exception: { id: EXC-2026-021, expires: 2027-03-31 }   # SAML assertions carry no scopes
  servers:
    vendor-docs:
      HI-05:
        mode: audit
        exception: { id: EXC-2026-022, expires: 2027-01-31 }
```

### 2. Modes: `enforce`, `audit`, `off`

| Mode | Gateway or proxy control | Registry control |
|---|---|---|
| `enforce` | Deny or block the request | Reject the change |
| `audit` | Allow, and record the would-be denial as an audit event (reason `audit:<control>:<reason>`) and in the SIEM stream | Accept, attach a warning to the response, and record an audit finding |
| `off` | Do not evaluate | Do not evaluate |

- Every control declares whether it supports `audit`. If a control cannot meaningfully allow-and-record, `audit`
  for it fails validation.
- A control's mode is separate from its settings. For example, inspection's `Sample` / `Flag` / `Redact` / `Block`
  is a setting of the inspection control, not its mode.

### 3. Guardrails

**Core invariants are not in the controls file at all.** Making them configurable would turn the component into
something other than a security control point. They are:

- token validation: signature, issuer, audience, expiry and lifetime
- deny-by-default authorization: no grant means no access
- fail-closed audit in any non-development environment
- validation of mirrored headers and `Origin`
- the core rule set for what an agent is allowed to see (`GrantedCapabilities`)

The development escapes (`AllowInMemory`, `AllowInsecureBackends`, `AllowInsecureEndpoints`, `RequireHttpsMetadata`
set to false, `FailClosed` set to false) are also kept out of the controls file. They stay where they are, and the
service refuses to start if any of them is set while `Environment` is `prod`.

**Compliance profiles can require controls.** A profile can now list `requiredControls`:

```yaml
# config/compliance-profiles/pci-dss.yaml (excerpt)
requiredControls:
  - { control: HI-05, minimumMode: enforce, exceptionsAllowed: false }
  - { control: ID-01, minimumMode: enforce, exceptionsAllowed: false }
  - { control: EB-02, minimumMode: enforce, exceptionsAllowed: true }
maxExceptionDays: 30
```

Each profile lists its own requirements. HIPAA, GLBA, SOX and GDPR state theirs the same way, and so would a
government profile (for example NIST 800-53 or CJIS).

- A mode below `minimumMode`, whether as the default or as an override, fails validation.
- That holds with or without an exception when `exceptionsAllowed` is false.
- Several profiles compose strictest-wins, as in ADR-0005.
- A profile can have both kinds of rule because regulations have both. Some rules are absolute, such as no
  sensitive data in tokens. Others have a documented path for deviating, as ID-02 does.

### 4. Each component can run on its own

Modularity is a design rule: no component depends on another optional component. Shared concerns live in
`Platform.*` libraries.

- **`Platform.Controls`** is the new shared library. It holds the schema, file loading, mode resolution, exception
  checks, validation and the startup report. Components reference it. It references no component.
- **The gateway gets its policy from a policy source:**
  - `RegistryPolicySource`, the current behavior, used when the registry is deployed.
  - `FilePolicySource`, which reads static YAML in the same shape as `EffectivePolicyDto`, used when the gateway is
    deployed alone. Approvals, lifecycle, attestation and reconciliation exist only with the registry. The file
    source gives enforcement without governance, and the startup report says so.
- **Each component names its integrations explicitly.** A component never infers from missing settings that it is
  running standalone. For example, an empty `Registry:BaseUrl` must not quietly switch the gateway to a file. That
  inference would let a dropped setting downgrade a governed deployment into an ungoverned one without anyone
  noticing. Instead, each component's appsettings has an `Integrations` section with one entry per optional
  dependency:

  ```yaml
  # mcp-gateway appsettings / values-<env>.yaml
  Integrations:
    Policy: registry          # registry | file
    PolicyFile: /config/policy/effective-policy.yaml   # only with Policy: file
    Siem: event-hubs          # event-hubs | http | none
  ```

  - **Required, with no default.** The service refuses to start if `Integrations:Policy` is missing.
  - **No mixed signals.** It also refuses to start when the settings disagree: `file` together with a
    `Registry:BaseUrl`, or `registry` without one.
  - **One switch per dependency.** Each optional dependency gets its own switch as it appears, for example
    `Integrations:LlmGateway` later. There is no single global "standalone" flag: adopters mix and match
    components, so "standalone" is not a single state.
  - **Startup and pipeline output.** The chosen integrations appear in the `controls.effective` report
    (decision 7). The pipeline validation (decision 8) checks the same rules.
- **The policy contract moves out of the registry.** The DTOs the gateway consumes (formerly `Registry.Contracts.Gateway`, now `Platform.Policy`)
  move to a contract package that both sides reference, so the gateway does not depend on a registry-owned assembly.
- **Compliance profiles become shared configuration.** The gateway must check `requiredControls` without the
  registry, so the profile loader moves from `Registry.Infrastructure` to `Platform.Compliance`. Any component can
  then mount `config/compliance-profiles` and read it.

### 5. Scope: component default plus per-target overrides

- The component file sets the default for each control.
- Overrides apply to named targets. Each control declares which target kinds it supports: `agents`, `servers`,
  `providers` (identity providers), and later `models` for the LLM gateway.
- An override that is stricter than the default needs nothing.
- An override that is less strict than the default needs an exception (decision 6).
- Where both the component default and an override apply, the override wins, and is then checked against the
  profile's `minimumMode`.
- **Shadow mode becomes the only override that comes from policy rather than the file.** A contract's shadow
  period (ADR-0008) lowers the contract-authorization and rate-limit controls to `audit` for that agent. The
  contract's approval counts as its exception and the shadow end date as its expiry. This applies only to controls
  whose file entry sets `allowPolicyOverrides: true`. That flag replaces the global `Gateway:AllowShadowMode`.
- **The registry can also raise a control for a single agent.** It can set a control to a stricter mode, never a
  lower one, and this needs no exception and no `allowPolicyOverrides`. For example, a high-risk agent can be kept at
  `enforce` even where the component default is `audit`.
  - The mechanism is part of `Platform.Controls` now, so it does not have to be added later.
  - The rules for which risk tier raises which controls are designed in WP3, on top of the risk model.
  - A gateway running standalone (`Integrations:Policy: file`) has no registry to raise anything. Agents are raised
    by naming them under `overrides.agents` in the controls file instead.

### 6. Exceptions, checked according to what is deployed

An exception is `{ id, expires }`. It is required for any mode below the default, with two exceptions to that
rule (amendment of 2026-11-05):

- **Not applicable.** `mode: off` may carry `notApplicable: "<reason>"` instead of an exception, for a permanent fact
  rather than a temporary deviation. An example is EB-02 for a SAML issuer that cannot express scopes. It never
  expires, it appears in the evidence report, and it is refused where a profile requires the control. Exceptions
  are for decisions that need re-review; using them for permanent facts creates renewals nobody really decides.
- **Development.** When the host runs in the `Development` environment, a lower mode needs no exception and profile
  minimums only warn. This matches the existing development escapes. Any other environment, including an unset one
  (which .NET treats as `Production`), applies the full rules.

| Check | Standalone component | Registry deployed |
|---|---|---|
| ID present, `expires` in the future and within `MaxExceptionDays` | Pipeline and startup | Pipeline and startup |
| Approved through separation of duties, and its record covers this component, control and target | — | Registry, before deploy (ConfigApplier) and at startup |

- **Exceptions have a maximum length.** `MaxExceptionDays` defaults to 90 for the whole platform, the same as
  forwarding exceptions today. A profile can set a lower `maxExceptionDays`, for example a regime that requires
  re-review every 30 days, but never a higher one. When several profiles are active, the lowest value applies. A
  standalone component with no profile uses the platform default, so every exception has a limit.
- **The registry gains a general `ControlException` record:** ID, component, control, target, reason, approver,
  expiry. It is approved through the existing separation-of-duties workflow, and each record names exactly what it
  permits. The per-server `ForwardingException` is migrated onto it later; until then both exist.
- **When an exception expires, the control returns to its default automatically.** No deploy is needed, because the
  change is toward secure. An audit event and a metric are emitted at expiry, and a warning appears 14 days before.
- **An exception the registry cannot confirm is treated as absent.** This happens when the registry is unreachable
  at startup or rejects the ID. The control then runs at its default. The service still starts and fails toward
  secure, rather than refusing to start.

### 7. Each component reports its own controls

- At startup, and whenever an exception expires, each component emits a `controls.effective` audit event. It
  records the component version, the hash of the controls file, the active profiles, and for each control its
  default mode, its overrides and their exceptions. It also records the configured `Integrations`, which show whether
  enforcement is governed by the registry or standalone.
- A read-only admin endpoint, `GET /admin/controls`, returns the same document.
- The SIEM, or the registry when it is deployed, can combine the reports from several components. No component
  needs another one in order to report.

### 8. Changes apply through a rollout, validated twice

- The file is read once at startup; there is no hot reload. Every change is then a reviewed, versioned deployment,
  and replicas cannot disagree.
- Emergency blocking does not wait for a deploy: EP-01 enforcement actions (deny an agent, deny all) remain
  available through the registry and the gateway admin plane.
- Validation runs twice:
  1. **In the pipeline,** using the component's own image run with `--validate-controls <dir>`. This checks the
     JSON Schema (`controls.schema.json`), unknown IDs and settings, `audit` support, profile minimums and exception
     format and expiry. With the registry deployed, the ConfigApplier also checks that each exception is approved.
     Validating with the image being deployed means the validator and the service cannot drift apart.
  2. **At startup,** with the same checks. An invalid file stops the service.

### 9. Declaring a control in code

Each component registers its controls with `Platform.Controls`:

```csharp
services.AddControl<TokenClaimScreenSettings>(new ControlDefinition(
    Id: "HI-05",
    Title: "No sensitive data in token claims",
    SupportsAudit: true,
    Targets: [ControlTarget.Providers]));
```

- Stages and domain rules ask `IControls.ModeFor("HI-05", target)` instead of reading their own boolean switch.
- The registered definitions are the source for the controls documentation and for the schema's list of known
  control IDs. One declaration feeds the code, the schema and the docs.

## Consequences

- An adopter can deploy one component with one optional YAML file. Everything starts at `enforce`. What runs can be
  shown from a single event or endpoint.
- **Existing switches are retrofitted.** Settings that become controls move into the controls file. Development
  escapes stay where they are. The old setting names are read for one release, with a warning, then removed.

  | Current setting | Becomes |
  |---|---|
  | `Registry:RequireMfa`, `Admin:RequireMfa` | SP-07 control in `registry.yaml` and `mcp-gateway.yaml` |
  | `IdentityProviders:*:AllowUnscopedTokens` | EB-02 `providers` override with an exception |
  | `Inspection:TokenClaims:Enabled` / `Packs` | HI-05 mode and settings |
  | `Inspection` result inspection `Enabled` / `Mode` | Inspection control mode; the inspection mode becomes a setting |
  | `Backend:VerifyManifests` | Manifest pinning control (rug-pull defense) |
  | `Backend:RequireMutualTls` | ADR-0002 mTLS control |
  | `Gateway:AllowShadowMode` | `allowPolicyOverrides` on MG-01 and the rate-limit control |
  | `Registry:RequirePipelineForConfig` | Registry configuration change control |
  | ID-01 and ID-04 (hard-coded) | New control entries, default `enforce` |
  | `AllowInMemory`, `AllowInsecureBackends`, `AllowInsecureEndpoints`, `RequireHttpsMetadata`, `FailClosed` | Stay as development escapes; refused in `prod` |

- WP2 onward builds new controls against `Platform.Controls` from the start.
- The gateway gains a standalone mode (`FilePolicySource`). This needs its own integration test suite running
  without a registry, plus documentation for writing the static policy file.
- Moving the policy contract and the profile loader into `Platform.*` changes project references, but not wire
  formats or the database.
- There is one more file per component to review. Because every control defaults to `enforce`, a short file is the
  expected case.

## Implementation status

**Phase 1 (2026-11-05)** is built:

- `Platform.Controls`: file loading, strict validation, modes, exceptions, `notApplicable`, profile
  `requiredControls` and `maxExceptionDays`, the effective-controls report, expiry watching, and `--validate-controls`.
- The MCP gateway implements EB-02, HI-05, ID-01 and SP-07 as controls. It reports at `GET /admin/v1/controls` and
  emits a `controls.effective` audit event.
- The registry implements SP-07, ID-01 and ID-04. It reports at `GET /v1/controls` and records each report on its
  audit chain (`ControlsReport`).
- Supporting changes:
  - Helm `controls` values in the platform-service chart.
  - Sample and development files in `config/controls`.
  - `requiredControls` starter mappings in the compliance profiles.
  - A CI step that validates the sample files with the built components.

**Phase 2 (2026-11-05)** is built:

- The gateway requires `Integrations:Policy` (`registry` or `file`). It refuses to start without it, or when it
  contradicts `Registry:BaseUrl`.
- `FilePolicySource` reads a static policy file and checks every grant against the file's catalog. Capabilities
  without a hash are pinned to their definition in the file.
- The chosen integrations appear in the effective-controls report.
- The policy contract moved to `Platform.Policy`, so no gateway project references a registry project any more.
- The profile loader did not move. `Platform.Controls` reads only the control sections of a profile
  (`requiredControls`, `maxExceptionDays`), which is all a gateway needs.
- Supporting changes:
  - The Helm `policyFile` value.
  - The example file `config/policy/effective-policy.example.yaml`.
  - The guide `docs/operations/standalone-gateway.md`.

**Phase 3 (2026-11-05)** is built:

- **Exception approval:** the registry has a `ControlException` record at `/v1/control-exceptions`. An editor
  requests it, and an approver who is not the requester approves it. It can be rejected or revoked, and its expiry
  is bounded.
  - Components with an approval source check their exceptions against it at startup and every
    `Controls:ExceptionRecheckInterval` (15 minutes by default). Until an exception is confirmed it does not apply,
    so a revoked exception stops applying.
  - The registry checks its own exceptions against its database.
  - The gateway checks with the registry when `Integrations:Policy` is `registry`, via
    `/v1/gateway/control-exceptions/confirm`. A standalone gateway checks only format and expiry.
  - The report shows `confirmed` for each exception.
- **Shadow mode:** `allowPolicyOverrides` on MG-02 (default deny, which can never be off) and MG-05 (rate ceilings)
  replaces `Gateway:AllowShadowMode`. The old setting still works with a warning. The same two controls also accept
  `audit` from the file, under an approved exception.
- **Floors:** the policy can carry `ControlFloors`, which raise an agent-scoped control and outrank a shadow period.
  The registry sends none yet; the rules for setting them are WP3.
- **Retrofitted switches:**
  - `Backend:RequireMutualTls` is now MG-01.
  - `Backend:VerifyManifests` is now PL-01. `PL-` ids are stack-level controls added after the
    first requirement set.
  - Result inspection is now MG-06. In audit mode, findings that would block or redact are flagged instead.
  - `Registry:RequirePipelineForConfig` is now MG-08.
  - The old settings still work with a warning, and the shipped configuration no longer uses them.
- **Audit responses:** a registry control in `audit` mode now adds `X-Control-Audit: {control}:{reason}` to the
  response, as well as logging it.

**Still to do:**

- A ConfigApplier step that confirms a controls file's exceptions before deploy. Today they are confirmed at
  startup.
- The WP3 rules for registry floors.

## Review items resolved (2026-11-05)

1. **Core invariants:** the five checks listed in decision 3 are confirmed.
2. **Profile rule:** two levels are confirmed. `minimumMode` sets the floor, and `exceptionsAllowed` says whether an
   approved exception may go below it.
3. **Exception length:** the platform default is 90 days. A profile can lower it but not raise it (decision 6).
4. **Risk-tier overrides:** the mechanism for the registry to raise a control for an agent is in this ADR
   (decision 5). The rules for which tier raises which controls are left to WP3.

**Follow-up (2026-11-06):** `--validate-controls` accepts `--confirm-exceptions`. With it, the step fails unless every
exception the controls file cites is confirmed as approved by the component's exception verifiers (the AI Registry).
A deploy that relies on an unapproved exception therefore fails in the pipeline, instead of starting with the control
at its stricter mode.
