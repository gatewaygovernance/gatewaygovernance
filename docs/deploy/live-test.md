# Live test plan

A checklist for the first end-to-end test of the full stack on Azure. Each step names what to check and where. Record
the results, with dates and screenshots, in `docs/evidence/` (`<area>-live-<date>.md`).

## 0. Prepare (before the day)

- [ ] **Subscription and directory:** you are Owner on the subscription and Application Administrator in Entra. You
      have quota for 2 × `Standard_D4ds_v5`, and the region offers the Azure OpenAI model in `dev.bicepparam`.
- [ ] **What-if:** check the template against your subscription without creating anything. It catches SKU,
      quota-region and policy errors days before the deployment:

      ```bash
      az group create --name <rg> --location <region>
      az deployment group what-if --resource-group <rg> --template-file deploy/azure/platform/main.bicep \
        --parameters deploy/azure/platform/dev.bicepparam operatorPrincipalId="$(az ad signed-in-user show --query id -o tsv)"
      ```

- [ ] **Quota:** Azure OpenAI tokens-per-minute for the model in `dev.bicepparam` (`capacity`, in thousands) in the
      region; `deploy.sh` checks that the model is offered there, not that you have quota.
- [ ] **Accounts:** an Entra group for operators (`platformAdminGroupObjectId`) with you in it, and two test users.
- [ ] **Budget:** about US$80 per day ([sizing](azure.md#sizing-and-cost)), plus model tokens. `deploy.sh`
      creates a US$300 monthly budget whose alerts go to you.

## 1. Infrastructure (about one hour)

- [ ] Run `deploy.sh dev <rg> <region>`; it completes, and `out/dev/outputs.json` exists.
- [ ] In the portal, no data service has public network access. Every one has a private endpoint that is
      *Approved*, including the audit archive's managed private endpoint.
- [ ] Defender for Cloud and Azure Policy show no high-severity recommendation that the design does not explain.
- [ ] Set the repository variables from `out/dev/outputs.json` ([cluster install](cluster-install.md#before-you-start)):
      CI can push images only once the registry exists. Re-run the `ci` workflow on `main`; its `images` job builds,
      scans, signs and pushes every platform image.
- [ ] Run `bootstrap-secrets.sh dev`.

## 2. Cluster (about 30 minutes)

- [ ] Once the `images` job has finished, run `install-cluster.sh dev`. Every step ends without error.
- [ ] `kubectl get pods -A`: everything is `Running`. `kubectl get certificate -A`: everything is `Ready`.
- [ ] Admission: `kubectl -n mcp-gateway run test --image=nginx` is refused by Kyverno.
- [ ] Network: from a debug pod in `mcp-gateway`, `curl https://example.com` fails; `curl` through the proxy to a
      host outside the allowlist fails too.

## 3. Platform behaviour

| Area | Test | Expect |
|---|---|---|
| Registry | Open the UI, sign in as an operator, list agents | The seeded sample agents appear |
| Identity | Call the MCP gateway with a token for the wrong audience | 401 |
| Contracts | Call a tool the agent's contract does not grant | JSON-RPC error with reason `not_granted`; a deny audit event |
| Enforcement | Suspend the agent in the registry, then call again | Denied on the next call (`agent_suspended`) |
| Inspection | Send a tool result containing a member id | Redacted in the response; finding in audit, no content in it |
| LLM | Chat completion through the LLM gateway with the agent's workload token | Answer from Azure OpenAI; `llm.request` audit with tokens and cost |
| Budgets | Lower the agent's budget below one call's cost | 429 `budget_exhausted` |
| Audit | Query `AuditEvents` in Data Explorer | Every call above, with trace ids and no content |
| Archive | Wait for continuous export | Blobs in `audit-archive`; deleting one is refused (WORM) |
| Observability | Open the agent's dashboard and a trace | Spans from both gateways, marked platform |
| Stack health | Open *Stack health* | A `cluster-dev` scan with every image; the state matches the CI scan |
| Secrets access | Read a secret as yourself in Key Vault, then query `SecretAccess` | The read is in the audit store |

## 4. Resilience (if time allows)

- [ ] Delete one pod of each gateway during a load run (`tests/load`): no failed calls beyond in-flight retries.
- [ ] Stop the control plane for five minutes. The collector's queue holds the spans, and they arrive after the restart.
- [ ] Make the audit sink unavailable (for example, revoke Event Hubs Data Sender from the gateway's identity). The
      gateway fails closed (`audit_unavailable`). Restore the role afterwards.

## 5. Clean up

- [ ] Export any evidence you need. Then run `teardown.sh dev` ([teardown](azure.md#teardown)): it removes the
      resource group, the Entra app registrations and the soft-deleted Azure OpenAI account.
- [ ] Remove the repository variables (the `images` job then skips), or point them at the next environment.
