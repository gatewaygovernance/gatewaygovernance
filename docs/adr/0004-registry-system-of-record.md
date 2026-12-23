# ADR-0004: Registry Is a First-Party System of Record (Closes D2)

**Status:** Proposed. Requires Enterprise Architecture sign-off.
**Date:** 2026-10-03

## Context

Decision D2 asks whether the existing CMDB or a new first-party service is the system of record for agents and access contracts.

The registry must:

- hold versioned, machine-readable contracts consumed at request time
- propagate changes to enforcement points within 60 seconds
- enforce separation-of-duties workflows
- reconcile with identity providers through APIs

## Decision

A first-party registry service (ASP.NET Core on PostgreSQL Flexible Server) is the system of record. The CMDB *consumes* registry data for asset inventory through the reporting API or events. It is never written to as an authority.

## Consequences

- RG-01, RG-02 and RG-N02 can be met. CMDB patterns (batch sync, document-centric records) can't meet them.
- The registry needs a named owner and an operating team (RG-O01), assigned in Phase 0A.
