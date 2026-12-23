# ADR-0003: Registration-First Sequencing (Phase 0A / 0B Split)

**Status:** Accepted
**Date:** 2026-10-03

## Context

RG-A01 requires every existing agent to be registered by December 2026, ahead of migration. Work starts 2026-10-05, which leaves about 11 working weeks. The initial scope's Phase 0 delivers inventory, contracts, workflow, catalog and events together in 6 weeks, with no time left for the registration campaign itself.

The initial scope's success criteria also state "all existing agents routed through gateway by December 2026". RG-A01 requires registration, not routing, by December. Routing every agent by December isn't achievable on a 26-week build that starts in October.

## Decision

- **Phase 0A (weeks 1–6):** inventory only. Agents, people, themes, vendors and agreements, risk assessments, attestations, compliance profiles, bulk import, intake API, reporting, immutable audit.
- **Registration campaign (weeks 6–11):** sponsors register agents through bulk import. Complete by **2026-12-18**, with week 12 as buffer.
- **Phase 0B (weeks 4–10):** contracts, SoD workflow, catalog, change events, GitOps.
- The success criterion is corrected to "registered by December 2026; routed through the gateway by end of Phase 7 (2027-04-02)".

## Consequences

- RG-A01 is achievable.
- Contracts for registered agents are authored during 0B and the early part of Phase 2.
- The migration date moves accordingly.
