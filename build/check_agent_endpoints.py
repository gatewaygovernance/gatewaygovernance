#!/usr/bin/env python3
"""Agent endpoint guardrail (plan item 7.5, MG-01 / MG-A01).

Fails an agent repository's build when its code or configuration points an MCP client at anything other than the
gateway: any URL whose host is a registered MCP server, or any MCP-looking URL (path ending in /mcp or /sse) on a host
that is not the gateway. Network policy (deploy/helm/mcp-server-isolation) is the enforcement; this check catches the
mistake before deployment and keeps newly scaffolded agents on the gateway from day one.

Usage:
  check_agent_endpoints.py --gateway-host mcp-gateway.example.com --servers-config mcp-config/servers [paths...]
  check_agent_endpoints.py --self-test

--servers-config is the GitOps configuration repository's server registrations (config/servers/*.yaml); the host of
each `endpoint:` is a registered MCP server. --servers takes a plain host list instead. Lines in scanned files may opt
out with the marker `mcp-endpoint-allow: <reason>` (reviewed in the agent's PR like any other change).
"""
import argparse
import os
import re
import sys
import tempfile
from urllib.parse import urlparse

URL = re.compile(r"""(?:https?|wss?)://[^\s'"`<>)\]}]+""", re.IGNORECASE)
MCP_PATH = re.compile(r"/(?:mcp|sse)/?$", re.IGNORECASE)
ALLOW_MARKER = "mcp-endpoint-allow:"
SCANNED = {".cs", ".json", ".yaml", ".yml", ".py", ".ts", ".js", ".env", ".config", ".toml", ".ini", ".properties", ".java", ".go"}
SKIPPED_DIRS = {".git", "bin", "obj", "node_modules", ".venv", "venv", "dist", "build", "__pycache__"}


def host_matches(host, patterns):
    """Returns whether a host equals a pattern or is a subdomain of one."""
    host = host.lower().rstrip(".")
    return any(host == p or host.endswith("." + p) for p in patterns)


def check_line(line, gateway_hosts, server_hosts):
    """Returns the findings (url, reason) for one line of text."""
    if ALLOW_MARKER in line:
        return []
    findings = []
    for match in URL.finditer(line):
        url = match.group(0).rstrip(".,;")
        parsed = urlparse(url)
        host = (parsed.hostname or "").lower()
        if not host or host_matches(host, gateway_hosts):
            continue
        if host_matches(host, server_hosts):
            findings.append((url, "direct call to a registered MCP server"))
        elif MCP_PATH.search(parsed.path or ""):
            findings.append((url, "MCP endpoint that is not the gateway"))
    return findings


def walk(root, excluded=frozenset()):
    """Yields the files under a path, skipping build output, dependency and excluded directories."""
    if os.path.isfile(root):
        yield root
        return
    for directory, dirs, names in os.walk(root):
        dirs[:] = [d for d in dirs if d not in SKIPPED_DIRS and os.path.abspath(os.path.join(directory, d)) not in excluded]
        for name in names:
            yield os.path.join(directory, name)


def scan(paths, gateway_hosts, server_hosts, excluded=()):
    """Scans files and directories; returns findings as (path, line number, url, reason)."""
    excluded = frozenset(os.path.abspath(e) for e in excluded)
    results = []
    for root in paths:
        for path in walk(root, excluded):
            name = os.path.basename(path)
            if os.path.splitext(name)[1].lower() not in SCANNED and not name.startswith(".env"):
                continue
            try:
                with open(path, encoding="utf-8", errors="replace") as handle:
                    for number, line in enumerate(handle, 1):
                        for url, reason in check_line(line, gateway_hosts, server_hosts):
                            results.append((path, number, url, reason))
            except OSError as error:
                results.append((path, 0, "", f"unreadable: {error}"))
    return results


def load_hosts(path):
    """Reads host names from a file (one per line, # comments allowed)."""
    with open(path, encoding="utf-8") as handle:
        return {line.split("#")[0].strip().lower() for line in handle if line.split("#")[0].strip()}


def load_server_config(directory):
    """Reads the endpoint hosts of the MCP server registrations in a GitOps config directory."""
    endpoint = re.compile(r"""^endpoint:\s*['"]?([^'"\s]+)""", re.MULTILINE)
    hosts = set()
    for name in sorted(os.listdir(directory)):
        if name.endswith((".yaml", ".yml")):
            with open(os.path.join(directory, name), encoding="utf-8") as handle:
                for url in endpoint.findall(handle.read()):
                    if urlparse(url).hostname:
                        hosts.add(urlparse(url).hostname.lower())
    return hosts


def self_test():
    """Checks the detector against known good and bad samples."""
    gateway, servers = {"mcp-gateway.example.com"}, {"claims-mcp.internal.example.com"}
    bad = [
        '"Endpoint": "https://claims-mcp.internal.example.com/mcp"',
        "MCP_URL=https://claims-mcp.internal.example.com",
        "url: https://api.claims-mcp.internal.example.com/v2/tools",
        'client = connect("https://some-vendor.example.net/mcp")',
        "endpoint = 'http://localhost:7071/sse'",
    ]
    good = [
        '"Endpoint": "https://mcp-gateway.example.com/mcp"',
        "authority: https://login.microsoftonline.com/tenant/v2.0",
        "docs: https://modelcontextprotocol.io/specification",
        'test = "https://claims-mcp.internal.example.com/mcp"  # mcp-endpoint-allow: contract test fixture',
    ]
    failures = [line for line in bad if not check_line(line, gateway, servers)]
    failures += [line for line in good if check_line(line, gateway, servers)]

    with tempfile.TemporaryDirectory() as directory:
        os.makedirs(os.path.join(directory, "bin"))
        with open(os.path.join(directory, "appsettings.json"), "w", encoding="utf-8") as handle:
            handle.write(bad[0] + "\n" + good[0] + "\n")
        with open(os.path.join(directory, "bin", "ignored.json"), "w", encoding="utf-8") as handle:
            handle.write(bad[0] + "\n")
        os.makedirs(os.path.join(directory, "servers"))
        with open(os.path.join(directory, "servers", "claims.yaml"), "w", encoding="utf-8") as handle:
            handle.write("key: claims-mcp\nendpoint: https://claims-mcp.internal.example.com/mcp\n")
        if load_server_config(os.path.join(directory, "servers")) != servers:
            failures.append("server registrations were not parsed")
        found = scan([directory], gateway, servers, excluded=[os.path.join(directory, "servers")])
        if [(os.path.basename(p), n) for p, n, _, _ in found] != [("appsettings.json", 1)]:
            failures.append(f"directory scan returned {found}")

    for failure in failures:
        print(f"self-test failed: {failure}", file=sys.stderr)
    print("self-test passed" if not failures else f"{len(failures)} self-test failure(s)")
    return 1 if failures else 0


def main():
    """Entry point."""
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--gateway-host", action="append", default=[], help="Gateway host (repeatable).")
    parser.add_argument("--servers", help="File listing registered MCP server hosts.")
    parser.add_argument("--servers-config", help="Directory of MCP server registrations (config/servers).")
    parser.add_argument("--exclude", action="append", default=[], help="Directory not to scan (repeatable).")
    parser.add_argument("--self-test", action="store_true", help="Run the built-in checks and exit.")
    parser.add_argument("paths", nargs="*", default=["."])
    args = parser.parse_args()

    if args.self_test:
        return self_test()
    if not args.gateway_host:
        parser.error("--gateway-host is required")

    servers = load_hosts(args.servers) if args.servers else set()
    if args.servers_config:
        servers |= load_server_config(args.servers_config)
    findings = scan(args.paths, {h.lower() for h in args.gateway_host}, servers, args.exclude)
    for path, number, url, reason in findings:
        print(f"{path}:{number}: {reason}: {url}")
    if findings:
        print(f"\n{len(findings)} MCP endpoint(s) bypass the gateway. Point MCP clients at the gateway "
              "(docs/migration/playbook.md) or mark a reviewed exception with 'mcp-endpoint-allow: <reason>'.")
        return 1
    print("All MCP endpoints use the gateway.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
