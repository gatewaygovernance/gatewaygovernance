# GitOps Drift or Sync Failure

**Signal.** ArgoCD `on-drift` notification (live state differs from git) or `on-sync-failed`.

**Impact.**

- **Drift:** someone changed the cluster directly (pipeline-only-config forbids this), or an apply failed partway. Self-heal restores git's state automatically.
- **Sync failure:** a change in git is not deployed.

## Diagnose

1. `argocd app diff mcp-gateway` (or `registry`): what differs?
2. The Kubernetes audit log (AKS diagnostic settings): who changed it, and when?
3. For a sync failure: `argocd app get <app>` shows the failing resource and message. Common causes: an invalid value in the environment repository, a missing CRD (SecretProviderClass), or admission refusing an unsigned image.

## Act

- **Manual change:** self-heal has reverted it. Find the actor in the audit log and handle it under the change-management policy. If the change was an emergency fix, re-apply it through git.
- **Sync failure:** fix the values in git. Never `kubectl apply` around ArgoCD.
- **Unsigned image refused:** the image did not come from the CI pipeline. Rebuild through CI.

## Verify

The application is `Synced` and `Healthy`.

## Escalate

Platform on-call. Repeated manual changes go to the change advisory board.
