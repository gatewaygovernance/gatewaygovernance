# ADR-0001: Target .NET 10 LTS

**Status:** Accepted
**Date:** 2026-10-03

## Context

The initial scope selected .NET 9 / C#. .NET 9 is a Standard Term Support release, and its support ends in November 2026, before this platform reaches production (target: Q1 2027). .NET 10 (released November 2025) is a Long Term Support release supported through November 2028.

## Decision

Target **.NET 10 LTS** (`net10.0`) for all registry and gateway projects. The SDK is pinned via `global.json` (`rollForward: latestFeature`). ASP.NET Core minimal APIs, YARP, Kestrel and `Microsoft.IdentityModel` remain as specified in the scope document.

## Consequences

- No forced runtime upgrade during the first year in production. That matters for MG-O04 (an understood operational model) and BIA category one change windows.
- Build agents and developer machines need the .NET 10 SDK.
