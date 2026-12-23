# ADR-0027: Stack Health, Continuous Vulnerability Scanning

**Status:** Accepted and built.
**Date:** 2026-11-09

## Context

CI already blocks a build that has a vulnerable NuGet package (`build/supply-chain.sh`) or an image with a fixable
critical or high finding (the image scan in `ci.yml`). Both checks run once, at build time. Advisories are published
after a release, so a deployment that was clean when it shipped can be exposed a week later. The third-party
components the platform installs (cert-manager, Kyverno, the collector) were not scanned at all. The request was a
regular scan of images and dependencies, with the result shown as the health of the stack.

## Decision

### 1. Two scans, one report format

- **CI scan:** `.github/workflows/security-health.yml` runs daily and on every push to `main`. It scans NuGet
  dependencies, every platform image built from the commit, every third-party image pinned in
  `deploy/versions.env`, and the deployment configuration (Dockerfiles, charts, manifests, Bicep compiled to ARM).
  It fails on a fixable critical or high finding.
- **Cluster scan:** a CronJob (`deploy/helm/stack-health`) scans the images the cluster actually runs, by digest,
  from the platform registry. It reports to the control plane.
- **Format:** both produce `Observability.Core.Health.HealthReport` through `tools/StackHealth.Reporter`. The
  scanners are Trivy (images and configuration) and `dotnet list package --vulnerable` (NuGet). These are standard,
  open-source tools, and adopters may already run them.

### 2. States that mean something to act on

| State | Meaning |
|---|---|
| Failing | A critical or high finding has a fix that is not applied |
| Degraded | A critical or high finding has no fix yet, a medium finding has a fix, or the scan is more than 36 hours old |
| Healthy | None of the above |
| Unknown | No scan has been reported |

A stale scan is *degraded*, never *healthy*. A scanner that stops reporting is itself a finding.

### 3. The control plane stores and shows reports

- **Reporting:** `POST /v1/health/reports` needs the app-only `Observability.HealthReporter` role, which can do
  nothing else. Reports are validated (size, shape, time), audited, and kept for 180 days.
- **Viewing:** readers and operators see the *Stack health* page: the overall state, the latest scan per source,
  each component's findings, and 30 days of history.

### 4. Pinned third-party versions, mirrored, with time-boxed exceptions

- **Pinning:** third-party versions live in one file, `deploy/versions.env`. The install mirrors those images
  into the platform registry, so the cluster pulls nothing from public registries and the scanner scans what runs.
- **Exceptions:** a finding only an upstream release can fix goes into `.trivyignore.yaml`, through a reviewed pull
  request, with a statement and an `expired_at` at most 30 days away. When it expires, the scan fails again.

## Consequences

- **First run:** the first scan found that Kyverno v1.19.2, the latest release at the time, ships three fixable
  high findings in its Go dependencies. They are accepted until 2026-11-30, pending a Kyverno release.
- **Noise:** the daily CI job will fail whenever a new fixable advisory lands in any pinned component. That is
  intended; the fix is a version bump in one file.
- **Egress:** the cluster scanner needs Trivy's vulnerability database from `ghcr.io`, which the egress firewall
  allows. Mirroring the database into the registry would remove that path; it is a possible follow-up.
