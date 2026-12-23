# Stack health

Stack health is a scheduled vulnerability scan of everything the platform ships and deploys. It covers the
platform's NuGet dependencies, its container images, the third-party images it installs, and its deployment
configuration. The result is shown on the control plane's **Stack health** page (`/health`).

New advisories are published after a release, so an image that was clean when it shipped can be vulnerable a week
later. The release gates in CI (`build/supply-chain.sh` and the image scan in `ci.yml`) check each build once.
Stack health checks again every day.

## What is scanned, and where

| Scan | Where it runs | What it covers |
|---|---|---|
| CI scan | `.github/workflows/security-health.yml`: daily at 05:17 UTC, on every push to `main`, and on demand | NuGet packages, direct and transitive; every platform image built from the commit; every third-party image in `deploy/versions.env`; Dockerfiles, Helm charts and manifests under `deploy/`; Bicep templates compiled to ARM |
| Cluster scan | The `stack-health` CronJob (`deploy/helm/stack-health`): daily at 04:00 cluster time | The images the cluster actually runs, pinned by digest, pulled from the platform registry with the scanner's workload identity |

Both scans use [Trivy](https://trivy.dev) for images and configuration and `dotnet list package --vulnerable` for
NuGet. `tools/StackHealth.Reporter` turns the scanner output into one report:

- **CI** keeps the report as a 90-day run artifact named `stack-health` and shows its summary on the run page.
- **The cluster scanner** posts its report to the control plane (`POST /v1/health/reports`), as a workload identity
  holding the `Observability.HealthReporter` app role. That role can send reports and nothing else.

## States

A finding's severity comes from the scanner. Counts are always shown as critical / high / medium / low.

| State | Meaning | What to do |
|---|---|---|
| **Failing** | A critical or high finding has a fix that is not applied | Upgrade the package, base image or third-party version now |
| **Degraded** | A critical or high finding has no fix yet, a medium finding has a fix, or the latest scan is more than 36 hours old | Track the advisory, plan the medium fix, or check why the scan stopped |
| **Healthy** | None of the above | Nothing |
| **Unknown** | No scan has been reported | Install the cluster scanner |

A source (CI, or one cluster) takes the state of its worst component. The stack takes the worst state across all
sources. The CI job fails when its report is **failing**, so a fixable critical or high finding shows up as a red run
even when nobody opens the page.

## Fixing a finding

| Component kind | Where the fix goes |
|---|---|
| `dependencies` (NuGet) | `Directory.Packages.props`. For a transitive package, pin the patched version there too |
| `image` (platform) | Usually the base image: rebuild to pick up OS patches, or bump `DOTNET_VERSION` in `deploy/docker/*.Dockerfile` |
| `image` (third party) | `deploy/versions.env`; then re-run `install-cluster.sh` to mirror and roll out the new version |
| `configuration` | The file named in the finding (the `Package` column shows the target) |

## Accepting a finding

Sometimes only an upstream release can fix a finding. For example, Kyverno is built with a vulnerable Go library and
no patched Kyverno has shipped yet. In that case, add the finding to `.trivyignore.yaml` through a reviewed pull
request. Each entry needs:

- the advisory `id`;
- `paths` (the binary or package file) or `purls` (the exact package and version) that limit it to the affected
  component, so the same advisory anywhere else still fails the scan;
- a `statement` saying why the risk is acceptable and what ends it;
- an `expired_at` date, at most 30 days away.

After `expired_at`, Trivy reports the finding again and the scan fails again. The cluster scanner mounts the same file
through the chart's `trivyIgnore` value.

A file a third-party image ships but the platform never runs can be left out of the scan instead, through
`THIRD_PARTY_SKIP_FILES` in `deploy/versions.env`, with the reason next to it. The PostgreSQL client image is the
example: the database bootstrap Job runs `psql` directly, so the image's `gosu` helper never executes.

## Installing the cluster scanner

`deploy/azure/platform/scripts/install-cluster.sh` installs the scanner with the rest of the platform. To install it on
its own, you need:

- the `stack-health` workload identity (`main.bicep`), with AcrPull on the registry;
- the `Observability.HealthReporter` grant (`entra.bicep`);
- a values file that lists the images to scan, pinned by digest, for example:

```bash
helm upgrade --install stack-health deploy/helm/stack-health -n stack-health --create-namespace \
  --set image.repository=<registry>/mcp-stack-health --set image.digest=<sha256:...> \
  --set workloadIdentity.clientId=<stack-health client id> --set workloadIdentity.tenantId=<tenant> \
  --set source=cluster-prod --set-file trivyIgnore=.trivyignore.yaml -f images.yaml
```

The scanner's network policy allows four destinations:

- DNS;
- the registry's private endpoint;
- the control plane;
- the egress proxy, for Trivy's vulnerability database on `ghcr.io`, which the firewall allows.

To run a scan now:

```bash
kubectl -n stack-health create job --from=cronjob/stack-health stack-health-now
```

## Running the scan locally

```bash
bash build/security-health.sh artifacts/health
dotnet run --project tools/StackHealth.Reporter -- report --input artifacts/health/scans --source local --summary artifacts/health/summary.md
```

The script needs Docker and the .NET SDK. Bicep templates are scanned only when the Azure CLI is installed.

## API

| Method | Path | Role | Purpose |
|---|---|---|---|
| `POST` | `/v1/health/reports` | `Observability.HealthReporter` | Send a report (JSON, at most 4 MB). The service checks it, audits it as `health.report`, and keeps it for 180 days |
| `GET` | `/v1/health` | `Observability.Reader` or `Observability.Operator` | Returns the stack state, the latest report from each source, and 30 days of history |

The report format is `Observability.Core.Health.HealthReport`, schema version 1. The
[API reference](../api/README.md) describes it.
