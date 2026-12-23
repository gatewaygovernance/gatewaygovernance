# ADR-0005: Compliance Profiles (Industry-Agnostic Control Model)

**Status:** Accepted
**Date:** 2026-10-03

## Context

The initial scope is written for HIPAA: a PHI-touch flag, BAA inventory, fixed healthcare personas and data classes, and 6-year retention. The platform must ship ready for HIPAA but also serve other regulated industries without code changes, for example finance (PCI DSS, GLBA, SOX, SEC 17a-4) and privacy regimes (GDPR).

## Decision

Regulation is **configuration**; enforcement is **code**.

- Domain and schema use neutral concepts:
  - sensitive-data categories
  - data classes with sensitivity levels
  - personas
  - typed vendor agreements
  - risk-tier approval rules
  - retention policy
  - detector packs
  - break-glass constraints
- A **compliance profile** supplies the vocabulary and rules for one regime. It is a YAML file in git, validated by JSON Schema and applied by pipeline through the SoD workflow.
- Several profiles can be active at once. They compose **strictest-wins**:
  - requirements are unioned
  - the highest retention minimum and lowest retention maximum apply
  - the strictest detector mode applies
  - the highest approval count applies

  Conflicts that can't be reconciled fail at load time and need an explicit, approved override.
- Regulation-specific terms (PHI, BAA, HIPAA, PCI, GLBA, ...) appear only in `config/compliance-profiles/*.yaml`, in tests, and in documentation comments as examples. The `RegulationNeutralityTests` unit test enforces this: it fails if any non-comment line under `src/` contains one of these terms.

An active vendor agreement of a type that a regulated category requires must carry a document reference to the
executed agreement (security audit 2026-11).

## Consequences

- HIPAA is fully supported as a profile. PCI DSS and GLBA ship complete enough to prove portability in tests; SOX and GDPR ship as starter templates.
- Adding a regulated industry means adding a profile (and possibly a detector pack), not changing domain code.
- Reports and audit events show categories and data classes from the active profiles. Labels such as "PHI-touching agents" therefore come from configuration.
- There is a small amount of extra complexity: taxonomy tables instead of enums, and profile validation at load.
