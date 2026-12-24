# ADR-0029: Descriptive Control Keys with NIST References

**Status:** Accepted and built.
**Date:** 2026-12-23

## Context

- [ADR-0011](0011-control-configuration.md) keyed controls by the project's own requirement IDs (`MG-02`, `PL-09`).
  Nobody outside the project can look them up, and some prefixes, such as `PL`, are also NIST SP 800-53 families.
- Auditors work from an established control set. The nearest fit is NIST SP 800-53 Rev. 5. OWASP and MITRE ATLAS list
  risks and techniques, so they explain why a control exists but cannot identify it.
- A compliance profile or policy floor that named an unknown control was ignored without an error. A plain rename could
  therefore have dropped a required control unnoticed.

## Decision

1. **Keys describe the control.** `write-approval` replaces `PL-09`. This replaces the rule in ADR-0011 decision 1 that
   keys are requirement IDs. Earlier ADRs keep the IDs they were written with; the table below translates them.
2. **NIST IDs are references, not keys.** Each control lists its SP 800-53 controls, primary first, and how close the
   match is: exact, partial or broad. NIST IDs cannot be keys, because several controls in one component share one. The
   references are in code (`Platform.Controls.Catalog`), so an operator cannot edit them. The effective-controls report
   and the compliance evidence report show them as `references` with the fit. They are information only: which controls a
   regime requires still comes from its profile.
   The [control mapping](../security/control-mapping.md) gives the reasons.
3. **Two pairs merge.** `MG-02` and `LG-06` become `contract-authorization`; `MG-05` and `PL-03` become `rate-limits`.
   Tier floors on them now bind the LLM gateway as well as the MCP gateway.
4. **Former IDs work for one release.** Controls files and profiles accept them with a warning. A controls file that
   lists a control under both IDs is refused. If a profile does, the strictest entry wins.
5. **An unknown control is an error** in a profile's `requiredControls` and `tierControls`, and in a control exception
   request.
6. **Both kinds of ID are sent between versions.** The registry sends each floor under the key and its former IDs, and a
   gateway applies the strictest it finds. The registry confirms an exception claimed under either.

## Consequences

- **Upgrade the registry first.** Either order keeps every floor. A new gateway asking an old registry about an exception
  is not confirmed, so the control stays at its default until the registry is upgraded.
- A database migration widens `control_exceptions."ControlId"` and converts existing rows.
- **Audit events change.** The reason is now `audit:write-approval:...`, and `X-Control-Audit` and `controls.effective`
  use the keys. Stored events keep the old IDs, so a query or SIEM rule that spans the upgrade must match both. The
  shipped detections do not match on control IDs.
- **Alert labels change.** Alerts for a control carry its key in a `control` label, which replaces `requirement`. Update
  any Alertmanager route that matches the old label.
- The next release removes the former IDs, the extra floor entries and the wider schema patterns.
- The other requirement IDs (`EP-01`, `OB-F15`) were never defined in public, so they are removed from code, config and
  documents. Earlier ADRs keep them as part of the record.

## Former IDs

| Former ID | Key | Primary NIST control |
|---|---|---|
| `EB-02` | `token-scopes` | AC-3 |
| `AS-01` | `persona-assurance` | IA-2 |
| `PL-10` | `session-limit` | IA-11 |
| `PL-02` | `workload-identity` | IA-9 |
| `SP-07` | `admin-mfa` | IA-2(1) |
| `HI-05` | `token-claim-screening` | AC-4(15) |
| `MG-02`, `LG-06` | `contract-authorization` | AC-3 |
| `PL-01` | `manifest-pinning` | SI-7 |
| `PL-09` | `write-approval` | AC-3(2) |
| `MG-01` | `backend-mtls` | IA-9 |
| `MS-03` | `tool-metadata` | AC-16 |
| `MG-F08` | `manifest-signature` | CM-14 |
| `MS-16` | `approved-server-stack` | CM-7(5) |
| `PL-07` | `data-model-fit` | AC-4 |
| `PL-08` | `provider-hosted-features` | CM-7 |
| `PL-06` | `uninspectable-content` | SI-10(5) |
| `LG-04` | `budgets` | SC-6 |
| `MG-05`, `PL-03` | `rate-limits` | SC-5 |
| `PL-04` | `prompt-inspection` | SI-10 |
| `PL-05` | `completion-inspection` | SI-15 |
| `MG-06` | `result-inspection` | SI-15 |
| `PL-11` | `content-safety` | SI-15 |
| `ID-01` | `nonprod-data` | SA-3(2) |
| `ID-04` | `agent-class` | AC-2 |
| `ID-06` | `class-limits` | AC-6 |
| `LC-04` | `directory-reconciliation` | AC-2(3) |
| `MG-08` | `pipeline-only-config` | CM-5 |
| `AR-01` | `approved-agent-stack` | CM-7(5) |
| `MG-04` | `agent-enforcement-levels` | AC-2(3) |
| `MG-07` | `call-audit` | AU-12 |
| `MG-09` | `credential-protection` | IA-5 |
| `MG-10` | `session-binding` | SC-23 |
| `RG-01` | `identity-attestation` | IA-4 |
| `RG-03` | `registry-audit-trail` | AU-9 |
| `RG-04` | `registry-audit-retention` | AU-11 |
