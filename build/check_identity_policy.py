#!/usr/bin/env python3
"""Checks the agent identity policies (ADR-0024, ID-03, HI-03) against what the templates create and what a
hand-crafted identity would look like: the template path is allowed, every way around it is denied.

    python3 build/check_identity_policy.py

It evaluates the policy rules in deploy/azure/identity/policies with a small evaluator for the subset of the Azure
Policy language they use (allOf, anyOf, not, field, value, equals, notEquals, exists, in, notIn, like, notLike, and
[*] aliases), and checks that the policies and the templates use the tag names in identity-contract.json. Azure
enforces the policies, and the deployment stack's deny settings keep any principal but the provisioner out of the
boundary; this check keeps the rules themselves right. Exit code 0 when every case holds.
"""

import fnmatch
import json
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
IDENTITY = ROOT / "deploy" / "azure" / "identity"
CONTRACT = json.loads((IDENTITY / "identity-contract.json").read_text(encoding="utf-8"))
UAMI = "Microsoft.ManagedIdentity/userAssignedIdentities"
FIC = UAMI + "/federatedIdentityCredentials"
EXPRESSION = re.compile(r"^\[(parameters\('([^']+)'\)|resourceGroup\(\)\.name)\]$")


def policy(name):
    return json.loads((IDENTITY / "policies" / f"{name}.json").read_text(encoding="utf-8"))


def resolve(value, parameters, resource):
    """Resolves the template expressions the policies use."""
    if isinstance(value, str):
        match = EXPRESSION.match(value)
        if match:
            return parameters[match.group(2)] if match.group(2) else resource["resourceGroup"]
    return value


def field(resource, path):
    """Reads a policy field: type, name, tags['x'], or a property alias (with [*] returning a list)."""
    if path in ("type", "name"):
        return resource[path]
    tag = re.fullmatch(r"tags\['([^']+)'\]", path)
    if tag:
        return resource.get("tags", {}).get(tag.group(1))
    prefix = resource["type"] + "/"
    if not path.startswith(prefix):
        raise ValueError(f"unsupported field {path}")
    value = resource.get("properties", {})
    for part in path[len(prefix):].split("/"):
        if part.endswith("[*]"):
            return list(value.get(part[:-3], []))
        value = value.get(part)
    return value


def compare(actual, operator, expected):
    if operator == "exists":
        return (actual is not None) == bool(expected)
    if isinstance(actual, list) and operator in ("equals", "notEquals", "like", "notLike", "in", "notIn"):
        return bool(actual) and all(compare(a, operator, expected) for a in actual)
    if operator == "equals":
        return actual is not None and str(actual).lower() == str(expected).lower()
    if operator == "notEquals":
        return not compare(actual, "equals", expected)
    if operator == "in":
        return actual is not None and str(actual).lower() in [str(e).lower() for e in expected]
    if operator == "notIn":
        return not compare(actual, "in", expected)
    if operator == "like":
        return actual is not None and fnmatch.fnmatchcase(str(actual).lower(), str(expected).lower())
    if operator == "notLike":
        return not compare(actual, "like", expected)
    raise ValueError(f"unsupported operator {operator}")


def matches(condition, parameters, resource):
    if "allOf" in condition:
        return all(matches(c, parameters, resource) for c in condition["allOf"])
    if "anyOf" in condition:
        return any(matches(c, parameters, resource) for c in condition["anyOf"])
    if "not" in condition:
        return not matches(condition["not"], parameters, resource)
    operators = [k for k in condition if k not in ("field", "value")]
    if len(operators) != 1:
        raise ValueError(f"unsupported condition {condition}")
    operator = operators[0]
    actual = field(resource, condition["field"]) if "field" in condition else resolve(condition["value"], parameters, resource)
    return compare(actual, operator, resolve(condition[operator], parameters, resource))


def denied(name, parameters, resource):
    definition = policy(name)
    if definition["mode"] == "Indexed" and resource["type"] == FIC:
        return False
    return matches(definition["policyRule"]["if"], parameters, resource) and definition["policyRule"]["then"]["effect"] == "deny"


def assignments(environment, issuers):
    """The policies as boundary.bicep assigns them for one environment's resource group."""
    group = CONTRACT["boundaryResourceGroupPrefix"] + environment
    return group, [
        ("agent-identity-boundary", {"boundaryResourceGroups": [CONTRACT["boundaryResourceGroupPrefix"] + e for e in ("dev", "prod")]}, None),
        ("agent-identity-template", {"environment": environment, "applicationTemplate": CONTRACT["templates"]["application"],
                                     "enterpriseTemplate": CONTRACT["templates"]["enterprise"]}, group),
        ("agent-identity-federation", {"allowedIssuers": issuers}, group),
    ]


def evaluate(resource, environment="dev", issuers=("https://dev-cluster/",)):
    """Whether any assigned policy denies the resource (policies assigned to a group apply only inside it)."""
    _, assigned = assignments(environment, list(issuers))
    return any(denied(name, parameters, resource) for name, parameters, scope in assigned if scope is None or scope == resource["resourceGroup"])


def identity(agent_class="application", environment="dev", group=None, **overrides):
    """An identity exactly as modules/agent-identity.bicep creates it."""
    tags = CONTRACT["tags"]
    resource = {
        "type": UAMI,
        "name": f"{CONTRACT['namePrefix']}claims-assistant-{environment}",
        "resourceGroup": group or CONTRACT["boundaryResourceGroupPrefix"] + environment,
        "tags": {
            tags["class"]: agent_class,
            tags["sponsor"]: "4f6a2c1e-0000-4000-8000-000000000001",
            tags["registryId"]: "9b1d7e3a-0000-4000-8000-000000000002",
            tags["environment"]: environment,
            tags["template"]: CONTRACT["templates"][agent_class],
        },
    }
    for key, value in overrides.items():
        if key == "drop_tag":
            resource["tags"].pop(tags[value])
        elif key == "tag":
            resource["tags"][tags[value[0]]] = value[1]
        else:
            resource[key] = value
    return resource


def federation(issuer="https://dev-cluster/", audience=None, group=None):
    return {
        "type": FIC,
        "name": "federation-0",
        "resourceGroup": group or CONTRACT["boundaryResourceGroupPrefix"] + "dev",
        "properties": {"issuer": issuer, "subject": "system:serviceaccount:agents:claims-assistant", "audiences": [audience or CONTRACT["audience"]]},
    }


CASES = [
    ("application template", identity(), False),
    ("enterprise template", identity("enterprise"), False),
    ("template federation", federation(), False),
    ("unrelated identity outside the boundary", {"type": UAMI, "name": "id-billing-worker", "resourceGroup": "rg-billing", "tags": {}}, False),
    ("agent identity outside the boundary", identity(group="rg-team-sandbox"), True),
    ("agent-named identity outside the boundary", {"type": UAMI, "name": "id-agent-shadow", "resourceGroup": "rg-team-sandbox", "tags": {}}, True),
    ("hand-crafted identity without tags", {"type": UAMI, "name": "id-agent-handmade-dev", "resourceGroup": "rg-agent-identities-dev", "tags": {}}, True),
    ("identity without a sponsor", identity(drop_tag="sponsor"), True),
    ("identity without a registry id", identity(drop_tag="registryId"), True),
    ("identity from an unknown template", identity(tag=("template", "custom@1")), True),
    ("self-declared class", identity(tag=("class", "privileged")), True),
    ("class and template disagree", identity(tag=("template", CONTRACT["templates"]["enterprise"])), True),
    ("production identity in the dev boundary", identity(tag=("environment", "prod")), True),
    ("identity without the name prefix", identity(name="claims-assistant"), True),
    ("federation with a foreign issuer", federation(issuer="https://evil.example/"), True),
    ("federation with the production cluster from dev", federation(issuer="https://prod-cluster/"), True),
    ("federation for another audience", federation(audience="api://other"), True),
]


def consistency():
    """The policies and the template module use the contract's tag names, prefix and audience."""
    problems = []
    texts = {p.name: p.read_text(encoding="utf-8") for p in (IDENTITY / "policies").glob("*.json")}
    for key, tag in CONTRACT["tags"].items():
        if key in ("class", "registryId") and tag not in texts["agent-identity-boundary.json"]:
            problems.append(f"agent-identity-boundary.json does not use the {key} tag '{tag}'")
        if tag not in texts["agent-identity-template.json"]:
            problems.append(f"agent-identity-template.json does not use the {key} tag '{tag}'")
    for name in ("agent-identity-boundary.json", "agent-identity-template.json"):
        if f"{CONTRACT['namePrefix']}*" not in texts[name]:
            problems.append(f"{name} does not use the name prefix '{CONTRACT['namePrefix']}'")
    if CONTRACT["audience"] not in texts["agent-identity-federation.json"]:
        problems.append("agent-identity-federation.json does not require the contract's audience")
    module = (IDENTITY / "modules" / "agent-identity.bicep").read_text(encoding="utf-8")
    for key in CONTRACT["tags"]:
        if f"contract.tags.{key}" not in module:
            problems.append(f"modules/agent-identity.bicep does not stamp the {key} tag from the contract")
    return problems


def main():
    failures = consistency()
    for name, resource, expect_denied in CASES:
        result = evaluate(resource)
        status = "ok" if result == expect_denied else "FAIL"
        if result != expect_denied:
            failures.append(f"{name}: expected {'deny' if expect_denied else 'allow'}, got {'deny' if result else 'allow'}")
        print(f"{status:4} {'deny ' if expect_denied else 'allow'} {name}")
    for failure in failures:
        print(f"FAIL {failure}", file=sys.stderr)
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
