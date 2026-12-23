# ADR-0010: Governing Prompts and Resources Like Tools

**Status:** Accepted for build.
**Date:** 2026-10-05

## Context

Until now the gateway exposed only tools; `prompts/*` and `resources/*` were `Method not found`. Both carry the same
risks as tools, and some new ones:

- **Prompts are instructions.** A rendered prompt is text the agent's model will act on. A server that changes a prompt
  after review is a rug pull. A prompt rendered with injected text is a prompt injection the model has been asked to
  follow.
- **Resources are addressable data.** A resource URI can name any document a server holds. Without governance an agent
  could read outside its grant by editing a URI: other members' records, `..` segments, encoded slashes. A server
  could also return more documents than were asked for.
- **Audit.** Resource URIs often carry identifiers (`members://members/W123456789`). Writing them to the audit trail
  would put PHI into a store that is designed to be payload-free.

## Decision

1. **One capability model.** Prompts and resources are catalog capabilities beside tools:
   - registered through the same GitOps pipeline;
   - screened for injection (descriptions and argument descriptions);
   - attested, and pinned by a manifest hash;
   - granted per persona and data class, with grants that now carry a `kind` (`tool`, `prompt`, `resource`).

   Grant rows stored earlier have no kind and read as tools, so approved, immutable contract versions are never
   rewritten. One rule set (`GrantedCapabilities`) decides visibility for every kind, so the kinds cannot drift apart.
2. **Discovery comes from the pinned catalog.** `prompts/list`, `resources/list` and `resources/templates/list` are
   answered from the registry's catalog, filtered to the caller's grants, never from live backends.
   - Agents learn only of reviewed prompts and URIs.
   - Lists carry `private` caching hints.
   - Entries a server no longer advertises as pinned are withheld.
3. **Resources are templates the gateway can check.**
   - A resource is one static URI, or a URI template limited to simple `{name}` variables.
   - Each variable matches one path segment of unreserved characters and percent-encodings. Values that could walk out
     of it are refused: `.`, `..`, and encoded `/`, `\`, `.`, `%` or control characters.
   - Operators that match arbitrary paths (`{+path}`, `{/path}`, `{?query}`) and variables in the query string or
     fragment are rejected at registration, and an unsupported template never matches.
   - A URI that two granted entries could serve is refused rather than guessed.
   - Every content item a server returns must lie inside the entry that was read, or the read fails
     (`resource_scope_violation`).
4. **The same pipeline for every proxied request.** `prompts/get` and `resources/read` go through the same steps as
   `tools/call`, in a shared runner:
   - authorization, rate ceilings (per capability, shrinking under EP-01 throttle), manifest pinning;
   - multi round-trip requests, with sealed state bound to the capability *kind* and name;
   - credential forwarding with the capability's minimum scope;
   - inspection and audit.

   Prompt arguments are validated against the pinned declaration: required arguments present, nothing undeclared,
   string values of bounded length.
5. **Inspection covers what the model reads.**
   - Rendered prompts are rebuilt to their description and `user`/`assistant` messages, and both are inspected.
   - Resource reads keep only `contents`. URIs, text and text blobs are inspected; binary contents are counted, as for
     tool results.
   - Prompt injection is blocked by default, as for tools.
6. **The audit is payload-free.** `Tool` names the tool, prompt or resource (by registered name) and `Method` says
   which kind it is. URIs and prompt arguments are never recorded.
7. **Change notifications, but no update subscriptions.**
   - `subscriptions/listen` honors `promptsListChanged` and `resourcesListChanged`, driven by the same policy
     invalidations as tools.
   - Per-resource update subscriptions (`resourceSubscriptions`, legacy `resources/subscribe`) are not offered;
     capabilities advertise `subscribe: false`. Relaying a backend's change stream would let a server push unreviewed
     data outside a request the gateway can authorize, inspect and audit.
8. **Shadow mode stays tool-only for denials.** Ungranted prompts and resources are always refused, even during a
   migration shadow period. Rate ceilings follow the existing shadow rules.

## Consequences

- **Registration.** Servers that expose prompts or resources must register them, including any resource templates,
  before agents can use them. A server with only prompts or resources can now be activated.
- **Template shapes.** Servers whose resource URIs need multi-segment variables must register one template per shape,
  or a static resource per document.
- **Advertised lists.** The gateway verifies resource pins with `resources/list` and `resources/templates/list`, up to
  20 pages. A registered static resource the server does not list in those pages is withheld.
- **Migration.** Agents that read resources or prompts directly from servers migrate the same way as for tools:
  endpoint plus `X-Subject-Token`, with no other client change.
