"""License gate (plan item 6.13, MG-O04): every component in the given CycloneDX SBOMs must resolve to an allowed
license under build/license-policy.json; unknown or denied licenses fail the build.

Usage: python build/check_licenses.py <sbom.json> [<sbom.json> ...]
"""
import json
import os
import sys

POLICY = json.load(open(os.path.join(os.path.dirname(__file__), "license-policy.json"), encoding="utf-8"))


def licenses_of(component):
    """Returns the license identifiers of a component, resolving known license URLs."""
    found = []
    for entry in component.get("licenses") or []:
        if "expression" in entry:
            found.append(entry["expression"])
            continue
        lic = entry.get("license", {})
        identifier = lic.get("id") or POLICY["urlLicenses"].get(lic.get("url", "")) or lic.get("name")
        found.append(identifier or "UNKNOWN")
    return found or ["UNKNOWN"]


def verdict(component):
    """Returns None when allowed, else the reason."""
    key = f"{component['name']}@{component.get('version', '')}"
    if any(e.get("component") == key for e in POLICY["exceptions"]):
        return None
    for identifier in licenses_of(component):
        if any(denied.lower() in identifier.lower() for denied in POLICY["denied"]):
            return f"denied license {identifier}"
        parts = [p.strip("() ") for p in identifier.replace(" AND ", " OR ").split(" OR ")]
        if not any(p in POLICY["allowed"] for p in parts):
            return f"license not allowed or unknown: {identifier}"
    return None


def main(paths):
    failures = []
    total = 0
    for path in paths:
        for component in json.load(open(path, encoding="utf-8")).get("components", []):
            total += 1
            reason = verdict(component)
            if reason:
                failures.append(f"{os.path.basename(path)}: {component['name']} {component.get('version', '')}: {reason}")
    for failure in failures:
        print("LICENSE FAIL", failure)
    print(f"{total} components checked, {len(failures)} failures")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
