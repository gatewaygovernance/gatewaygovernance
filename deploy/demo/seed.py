"""Fills the demo registry with fictional agents through its API, each step as the role that may take it.

Runs once per database: it stops when agents already exist. Standard library only.
"""
import base64
import json
import time
import urllib.error
import urllib.parse
import urllib.request
from datetime import datetime, timedelta, timezone

REGISTRY = "http://localhost:5080"
TOKENS = "http://localhost:8180/realms/mcp-registry/protocol/openid-connect/token"
NOW = datetime.now(timezone.utc)
tokens: dict[str, str] = {}


def day(offset: int) -> str:
    return (NOW + timedelta(days=offset)).date().isoformat()


def at(offset: int) -> str:
    return (NOW + timedelta(days=offset)).isoformat()


def wait(url: str) -> None:
    for _ in range(90):
        try:
            urllib.request.urlopen(url, timeout=3).close()
            return
        except OSError:
            time.sleep(2)
    raise SystemExit(f"{url} did not come up")


def token(user: str) -> str:
    if user not in tokens:
        form = (
            {"grant_type": "client_credentials", "client_id": "registry-pipeline", "client_secret": "dev-only-pipeline-secret"}
            if user == "pipeline"
            else {"grant_type": "password", "client_id": "registry-cli", "username": user, "password": f"dev-only-{user}", "scope": "openid"}
        )
        with urllib.request.urlopen(TOKENS, urllib.parse.urlencode(form).encode()) as response:
            tokens[user] = json.load(response)["access_token"]
    return tokens[user]


def subject(user: str) -> str:
    payload = token(user).split(".")[1]
    return json.loads(base64.urlsafe_b64decode(payload + "=" * (-len(payload) % 4)))["sub"]


def call(user: str, method: str, path: str, body: object = None):
    request = urllib.request.Request(
        REGISTRY + path, None if body is None else json.dumps(body).encode(), {"Authorization": f"Bearer {token(user)}", "Content-Type": "application/json"}, method=method
    )
    try:
        with urllib.request.urlopen(request) as response:
            return json.load(response)
    except urllib.error.HTTPError as error:
        raise SystemExit(f"{method} {path} as {user}: {error.code} {error.read().decode()[:600]}") from error


def tool(name: str, description: str, data: list[str], writes: bool = False, attested: bool = True) -> dict:
    return {
        "name": name, "description": description, "inputSchema": '{"type":"object","properties":{"id":{"type":"string"}},"required":["id"]}', "dataClasses": data, "requiredScope": f"{name.split('_')[0]}.{'write' if writes else 'read'}",
        "attestationStatus": "attested" if attested else "pending", "writes": writes,
    }


def server(key: str, name: str, owner: str, tools: list[dict], active: bool = True) -> None:
    call("pipeline", "PUT", f"/v1/catalog/servers/{key}", {
        "name": name, "endpoint": f"https://{key}.internal/mcp", "version": "1.2.0", "ownerId": people[owner], "tokenAudience": f"api://{key}",
        "forwarding": "token-exchange", "tools": tools,
    })
    if active:
        call("approver", "POST", f"/v1/catalog/servers/{key}/activate")


def agent(key: str, name: str, purpose: str, sponsor: str, theme: str, tier: int, vendor: str, model: str, data: list[str], agent_class: str = "application") -> str:
    return call("editor", "POST", "/v1/agents", {
        "externalKey": key, "name": name, "purpose": purpose, "audience": "internal", "sponsorId": people[sponsor], "operatorId": people["Omar Reyes"], "reviewerId": None,
        "class": agent_class, "riskTier": tier, "sensitiveDataCategories": data, "businessThemeId": themes[theme], "createdVia": "engineering-pipeline", "registrationCommit": "3f2a9c1",
        "environments": [{"environmentType": "prod", "identityPrincipalId": f"spn-{key}-prod"}, {"environmentType": "staging", "identityPrincipalId": f"spn-{key}-stg"}],
        "modelsUsed": [{"vendorId": vendors[vendor], "modelId": model}], "connectors": [],
    })["id"]


def assess(agent_id: str, tier: int, summary: str, approvals: list[tuple[str, str]]) -> None:
    assessment = call("editor", "POST", f"/v1/agents/{agent_id}/risk-assessments", {"tier": tier, "summary": summary, "evidenceReference": None})["id"]
    for user, role in approvals:
        call(user, "POST", f"/v1/agents/{agent_id}/risk-assessments/{assessment}/approvals", {"role": role, "comment": None})


def move(agent_id: str, state: str, reason: str | None = None) -> None:
    call("approver", "POST", f"/v1/agents/{agent_id}/transitions", {"target": state, "reason": reason})


def activate(agent_id: str, key: str, days: int) -> None:
    move(agent_id, "approved")
    call("approver", "POST", f"/v1/agents/{agent_id}/attestations",
         {"method": "workload-identity-federation", "subject": f"spn-{key}-prod", "evidenceReference": "ATT-2026", "expiresAt": at(days)})
    move(agent_id, "active")


def contract(agent_id: str, grants: list[tuple[str, str, str, list[str], int]], until: str) -> None:
    """Takes a contract as far as `until`: submitted, reviewed or approved."""
    draft = call("pipeline", "POST", f"/v1/agents/{agent_id}/contracts", {
        "grants": [{"persona": p, "serverKey": s, "toolName": t, "dataClasses": d, "callsPerMinute": c} for p, s, t, d, c in grants],
        "effectiveFrom": at(0), "expiresAt": None, "agentCallsPerMinute": 120,
    })["id"]
    call("pipeline", "POST", f"/v1/contracts/{draft}/submit")
    if until in ("reviewed", "approved"):
        call("compliance", "POST", f"/v1/contracts/{draft}/review", {"accept": True, "comment": "Minimum necessary data confirmed."})
    if until == "approved":
        call("approver", "POST", f"/v1/contracts/{draft}/approval", {"approve": True, "comment": None})


wait("http://localhost:8180/realms/mcp-registry")
wait(f"{REGISTRY}/healthz")
if call("reader", "GET", "/v1/agents"):
    raise SystemExit(0)

# Approvers need a person record, so the registry can tell them apart from the sponsor.
people = {
    name: call("editor", "POST", "/v1/persons", {"active": True, "displayName": name, "email": f"{name.lower().replace(' ', '.')}@example.test", "identityProviderId": None, "identityProviderSubject": None})["id"]
    for name in ("Dana Whitfield", "Marcus Bell", "Priya Nair", "Omar Reyes")
}
for user, name in (
    ("approver", "Alex Grant"), ("privacy", "Pat Lindqvist"), ("security", "Sam Okafor"), ("compliance", "Casey Moreau"), ("editor", "Eddie Tran"),
    ("pipeline", "Deployment pipeline"),
):
    call("pipeline", "POST", "/v1/persons", {"active": True, "displayName": name, "email": f"{user}@example.test", "identityProviderId": "keycloak", "identityProviderSubject": subject(user)})

themes = {name: call("editor", "POST", "/v1/themes", {"name": name, "parentThemeId": None, "description": None})["id"] for name in ("Claims", "Prior authorization", "Member services")}
vendors = {name: call("editor", "POST", "/v1/vendors", {"name": name})["id"] for name in ("Northlight Models", "Harbor AI", "Quickdraft Labs")}
for name, expiry in (("Northlight Models", 400), ("Harbor AI", 34)):
    call("editor", "PUT", f"/v1/vendors/{vendors[name]}/agreements",
         {"agreementType": "baa", "status": "active", "effectiveDate": day(-330), "expiryDate": day(expiry), "documentReference": "BAA-2026"})

for key, vendor, model, data, retention, status in (
    ("northlight-large", "Northlight Models", "northlight-large-2", ["claims", "eligibility", "clinical", "formulary"], 0, "approved"),
    ("harbor-small", "Harbor AI", "harbor-small-1", ["eligibility", "formulary", "provider-directory"], 30, "approved"),
):
    call("pipeline", "PUT", f"/v1/models/{key}", {
        "vendorId": vendors[vendor], "modelId": model, "versions": ["2026-09-01"], "dataClasses": data, "retentionDays": retention, "trainingOptOut": True,
        "optOutEvidence": "https://contracts.example.test/opt-out", "status": status,
    })

server("claims-mcp", "Claims", "Dana Whitfield", [
    tool("claims_lookup", "Looks up a claim and returns its status, amounts and decision date.", ["claims"]),
    tool("claim_note_add", "Adds a note to a claim.", ["claims"], writes=True),
])
server("prior-auth-mcp", "Prior authorization", "Priya Nair", [
    tool("auth_request_read", "Reads a prior authorization request and its clinical notes.", ["clinical"]),
    tool("auth_decision_draft", "Saves a draft decision for a nurse to review.", ["clinical"], writes=True),
])
server("eligibility-mcp", "Eligibility", "Marcus Bell", [tool("eligibility_check", "Returns a member's coverage on a date.", ["eligibility"])])
server("formulary-mcp", "Formulary", "Priya Nair", [tool("formulary_search", "Finds drugs, tiers and alternatives.", ["formulary"])])
server("letters-mcp", "Member letters", "Marcus Bell", [tool("letter_send", "Sends a letter to a member.", ["demographics"], writes=True, attested=False)], active=False)

approver, privacy, security = ("approver", "Registry.Approver"), ("privacy", "PrivacyOfficer"), ("security", "SecurityOfficer")

lookup = agent("claims-lookup-agent", "Claims Lookup", "Answers call-center questions about claim status", "Dana Whitfield", "Claims", 3, "Northlight Models", "northlight-large-2", ["phi"])
assess(lookup, 3, "Reads claims for one member at a time. No writes.", [approver, privacy])
activate(lookup, "claims-lookup-agent", 180)
contract(lookup, [("pharmacy_user", "claims-mcp", "claims_lookup", ["claims"], 30), ("pharmacy_user", "eligibility-mcp", "eligibility_check", ["eligibility"], 30)], "approved")

prior = agent("prior-auth-assistant", "Prior Authorization Assistant", "Summarizes requests and drafts decisions for nurses", "Priya Nair", "Prior authorization", 4, "Northlight Models", "northlight-large-2", ["phi"])
assess(prior, 4, "Influences care decisions. A nurse decides every case.", [approver, privacy, security])
activate(prior, "prior-auth-assistant", 45)
contract(prior, [("prescriber", "prior-auth-mcp", "auth_request_read", ["clinical"], 20)], "approved")
contract(prior, [("prescriber", "prior-auth-mcp", "auth_request_read", ["clinical"], 20), ("prescriber", "prior-auth-mcp", "auth_decision_draft", ["clinical"], 10)], "reviewed")

formulary = agent("formulary-search-agent", "Formulary Search", "Helps staff find covered alternatives", "Priya Nair", "Prior authorization", 1, "Harbor AI", "harbor-small-1", [])
assess(formulary, 1, "Public drug list only.", [approver])
activate(formulary, "formulary-search-agent", 200)
contract(formulary, [("internal_analyst", "formulary-mcp", "formulary_search", ["formulary"], 60)], "approved")

eligibility = agent("eligibility-check-agent", "Eligibility Check", "Confirms coverage before a call is routed", "Marcus Bell", "Member services", 2, "Harbor AI", "harbor-small-1", ["phi"])
assess(eligibility, 2, "Reads coverage dates only.", [approver])
activate(eligibility, "eligibility-check-agent", 150)
contract(eligibility, [("member", "eligibility-mcp", "eligibility_check", ["eligibility"], 60)], "approved")
move(eligibility, "suspended", "Unusual call volume under review")

appeals = agent("appeals-triage-agent", "Appeals Triage", "Sorts incoming appeals by urgency", "Dana Whitfield", "Claims", 2, "Northlight Models", "northlight-large-2", ["phi"])
assess(appeals, 2, "Orders a work queue. People decide.", [approver])
move(appeals, "approved")
contract(appeals, [("internal_analyst", "claims-mcp", "claims_lookup", ["claims"], 30)], "submitted")

letters = agent("member-letter-drafter", "Member Letter Drafter", "Drafts plain-language letters to members", "Marcus Bell", "Member services", 3, "Northlight Models", "northlight-large-2", ["phi"])
assess(letters, 3, "Drafts go to a person before they are sent.", [approver])

agent("call-summary-agent", "Call Summary", "Summarizes member calls after they end", "Marcus Bell", "Member services", 3, "Quickdraft Labs", "quickdraft-1", ["phi"])

for reference, control, reason, days in (
    ("EXC-2026-014", "tool-metadata", "Two older servers are being migrated to the current SDK.", 21),
    ("EXC-2026-019", "backend-mtls", "The letters service gets its certificate in January.", 60),
):
    exception = call("editor", "POST", "/v1/control-exceptions", {
        "reference": reference, "component": "registry" if control == "tool-metadata" else "mcp-gateway", "controlId": control, "targetKind": None, "targetName": None,
        "reason": reason, "expiresOn": day(days),
    })["id"]
    if reference == "EXC-2026-014":
        call("approver", "POST", f"/v1/control-exceptions/{exception}/approval")
print("Seeded.")
