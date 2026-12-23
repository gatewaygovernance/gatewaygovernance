#!/usr/bin/env python3
"""KQL check for the audit database (plan items 4.9, 6.14, 7.3, SC-03).

Applies the audit schema, the governance and migration functions and the secret-access schema to a Kusto emulator
(kustainer), then loads small fixtures and asserts what the migration tracker and the secret-access correlation
report. Commands that need Azure resources (external tables over Blob,
continuous export) are skipped, since the emulator has no storage.

Usage:
  docker run -d -e ACCEPT_EULA=Y -p 18080:8080 mcr.microsoft.com/azuredataexplorer/kustainer-linux:latest
  check_kql.py --url http://localhost:18080 deploy/azure/audit/audit-schema.kql deploy/azure/audit/governance.kql \
      deploy/azure/audit/secret-access.kql
"""
import argparse
import datetime
import json
import re
import sys
import time
import urllib.error
import urllib.request

DATABASE = "NetDefaultDB"
NEEDS_AZURE = re.compile(r"^\.(create-or-alter|create) (external table|continuous-export)|^\.alter table \S+ policy restricted_view_access")


def commands(text):
    """Splits a KQL script into control commands: each starts at a line beginning with '.'; '//' lines are comments."""
    current, result = [], []
    for line in text.splitlines():
        if line.startswith("."):
            if current:
                result.append("\n".join(current).strip())
            current = [line]
        elif current and not line.startswith("//"):
            current.append(line)
    if current:
        result.append("\n".join(current).strip())
    return result


def call(url, endpoint, csl):
    """Runs a query or control command and returns the primary result rows as dictionaries."""
    body = json.dumps({"db": DATABASE, "csl": csl}).encode()
    request = urllib.request.Request(f"{url}/v1/rest/{endpoint}", body, {"Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(request, timeout=60) as response:
            payload = json.load(response)
    except urllib.error.HTTPError as error:
        raise RuntimeError(error.read().decode(errors="replace")[:2000]) from error
    tables = payload["Tables"] if isinstance(payload, dict) else [t for t in payload if t.get("FrameType") == "DataTable"]
    table = tables[0]
    names = [c["ColumnName"] for c in table["Columns"]]
    return [dict(zip(names, row)) for row in table["Rows"]]


def wait_ready(url, seconds=180):
    """Waits for the emulator to answer."""
    deadline = time.time() + seconds
    while True:
        try:
            call(url, "query", "print 1")
            return
        except Exception:
            if time.time() > deadline:
                raise
            time.sleep(3)


A, B, C = "00000000-0000-0000-0000-00000000000a", "00000000-0000-0000-0000-00000000000b", "00000000-0000-0000-0000-00000000000c"


def fixture():
    """Registry trail (agents A, B, C active; contracts) and gateway traffic (A migrated, C in shadow, B none)."""
    def row(event_type, reason="", method="", agent_id=None, entity_type="", entity_id="", after="", sequence=None):
        agent = f"guid({agent_id})" if agent_id else "guid(null)"
        seq = f"long({sequence})" if sequence else "long(null)"
        fields = [json.dumps(v) for v in (event_type, "allow", reason, method)] + [agent] + [json.dumps(v) for v in (entity_type, entity_id, after)] + [seq]
        return ", ".join(fields)

    def agent(seq, agent_id, name):
        after = json.dumps({"name": name, "lifecycleState": "active", "externalKey": name, "sensitiveDataCategories": []})
        return row("registry.change", entity_type="Agent", entity_id=agent_id, after=after, sequence=seq)

    def contract(seq, agent_id, servers):
        after = json.dumps({"agentId": agent_id, "status": "approved", "grants": [{"serverKey": s, "toolName": "t"} for s in servers]})
        return row("registry.change", entity_type="AccessContract", entity_id=f"c-{agent_id}", after=after, sequence=seq)

    def tool_call(agent_id, reason=""):
        return row("mcp.request", reason=reason, method="tools/call", agent_id=agent_id)

    rows = [
        agent(1, A, "agent-a"), agent(2, B, "agent-b"), agent(3, C, "agent-c"),
        contract(4, A, ["claims-mcp", "formulary-mcp"]), contract(5, B, ["pharmacy-mcp"]), contract(6, C, ["claims-mcp"]),
        tool_call(A), tool_call(A), tool_call(C, "shadow:not_granted"),
    ]
    values = ",\n".join(rows)
    return f""".set-or-append AuditEvents <|
union (AuditEvents | take 0), (
    datatable(EventType: string, Decision: string, Reason: string, Method: string, AgentId: guid,
              EntityType: string, EntityId: string, After: string, ChainSequence: long) [
{values}
    ]
    | extend Timestamp = now(), Source = "fixture", SchemaVersion = int(1), EventId = new_guid(), BreakGlass = false)"""


PLATFORM = "aaaaaaaa-0000-4000-8000-000000000001"
PRINCIPAL_A, PRINCIPAL_B = "11111111-0000-4000-8000-00000000000a", "22222222-0000-4000-8000-00000000000b"


def secret_fixture():
    """Key Vault reads (the gateway's identity reads an injected credential; agent B reads a secret itself) and the
    gateway calls that used the credential, before and after the read."""
    now = datetime.datetime.now(datetime.timezone.utc)

    def at(hours):
        return (now - datetime.timedelta(hours=hours)).strftime("%Y-%m-%dT%H:%M:%SZ")

    def record(hours, caller, secret, claim="oid"):
        key = "oid" if claim == "oid" else "http://schemas.microsoft.com/identity/claims/objectidentifier"
        return {
            "time": at(hours), "category": "AuditEvent", "operationName": "SecretGet", "resultType": "Success",
            "resourceId": "/SUBSCRIPTIONS/S/RESOURCEGROUPS/RG/PROVIDERS/MICROSOFT.KEYVAULT/VAULTS/KV-PLATFORM",
            "correlationId": f"corr-{secret}", "identity": {"claim": {key: caller, "appid": "app-1"}},
            "properties": {"id": f"https://kv-platform.vault.azure.net/secrets/{secret}/0123abcd", "httpStatusCode": 200},
        }

    records = [record(2, PLATFORM, "SAAS-KEY"), record(0.5, PRINCIPAL_B, "b-secret", claim="uri"),
               {"time": at(1), "category": "AzurePolicyEvaluationDetails", "properties": {}}]
    diagnostics = f".set-or-append KeyVaultDiagnostics <| print Records = dynamic({json.dumps(records)})"

    def use(hours, agent, principal, credential, trace):
        return f'datetime({at(hours)}), "mcp.request", "allow", guid({agent}), "{principal}", "{credential}", "{trace}"'

    rows = ",\n".join([
        use(3, A, PRINCIPAL_A, "saas-key", "trace-before"),
        use(1, A, PRINCIPAL_A, "saas-key", "trace-1"),
        use(1, B, PRINCIPAL_B, "", "trace-b"),
    ])
    audit = f""".set-or-append AuditEvents <|
union (AuditEvents | take 0), (
    datatable(Timestamp: datetime, EventType: string, Decision: string, AgentId: guid, AgentPrincipal: string, CredentialId: string, TraceId: string) [
{rows}
    ]
    | extend Source = "fixture", SchemaVersion = int(1), EventId = new_guid(), BreakGlass = false)"""
    return audit, diagnostics


def expect(label, actual, expected, failures):
    """Records a failed expectation."""
    if actual != expected:
        failures.append(f"{label}: expected {expected}, got {actual}")


def main():
    """Entry point."""
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--url", default="http://localhost:18080")
    parser.add_argument("files", nargs="+")
    args = parser.parse_args()

    wait_ready(args.url)
    failures, applied, skipped = [], 0, 0
    for path in args.files:
        with open(path, encoding="utf-8") as handle:
            for command in commands(handle.read()):
                if NEEDS_AZURE.search(command):
                    skipped += 1
                    continue
                try:
                    call(args.url, "mgmt", command)
                    applied += 1
                except RuntimeError as error:
                    failures.append(f"{path}: {command.splitlines()[0]}\n  {error}")
    print(f"applied {applied} command(s), skipped {skipped} needing Azure storage")
    if failures:
        print("\n".join(failures), file=sys.stderr)
        return 1

    call(args.url, "mgmt", ".clear table AuditEvents data")
    call(args.url, "mgmt", fixture())

    for function in ("AgentInventory()", "AgentActivity()", "GovernanceView()", "RegistrationProgress()"):
        try:
            call(args.url, "query", f"{function} | take 1")
        except RuntimeError as error:
            failures.append(f"{function}: {error}")

    status = {r["Name"]: (r["Status"], r["GatewayCalls"], r["ShadowWouldDeny"]) for r in call(args.url, "query", "MigrationStatus()")}
    expect("MigrationStatus", status, {"agent-a": ("migrated", 2, 0), "agent-b": ("not-migrated", 0, 0), "agent-c": ("shadow", 1, 1)}, failures)

    readiness = {r["ServerKey"]: (r["ReadyToIsolate"], r["NotMigrated"], r["InShadow"]) for r in call(args.url, "query", "ServerIsolationReadiness()")}
    expect("ServerIsolationReadiness", readiness, {"claims-mcp": (False, 0, 1), "formulary-mcp": (True, 0, 0), "pharmacy-mcp": (False, 1, 0)}, failures)

    for command in secret_fixture():
        call(args.url, "mgmt", command)
    access = {r["ObjectName"]: r for r in call(args.url, "query", "SecretAccessCorrelation(1d, 1d)")}
    expect("SecretAccess objects", sorted(access), ["b-secret", "saas-key"], failures)
    if "saas-key" in access:
        injected = access["saas-key"]
        expect("injected credential", (injected["Vault"], injected["CallerKind"], injected["Uses"], injected["UsedByAgents"], injected["TraceIds"]),
               ("kv-platform", "platform", 1, [A], ["trace-1"]), failures)
    if "b-secret" in access:
        expect("agent reading a secret", (access["b-secret"]["CallerKind"], access["b-secret"]["CallerAgentId"]), ("agent", B), failures)
    expect("AgentSecretAccess", [r["ObjectName"] for r in call(args.url, "query", f"AgentSecretAccess(guid({A}))")], ["saas-key"], failures)

    if failures:
        print("\n".join(failures), file=sys.stderr)
        return 1
    print("KQL functions, migration tracker and secret-access correlation verified")
    return 0


if __name__ == "__main__":
    sys.exit(main())
