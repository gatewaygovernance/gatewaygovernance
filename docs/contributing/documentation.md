# Documentation

The documentation is the Markdown under `docs/`, built into a site with [MkDocs Material](https://squidfunk.github.io/mkdocs-material/).
The API references are rendered from the OpenAPI descriptions with [Redocly](https://redocly.com/docs/cli/).
`.github/workflows/docs.yml` builds both on every pull request. It publishes them to GitHub Pages from `main` once
Pages is enabled for the repository and the repository variable `DOCS_PAGES_ENABLED` is `true`.

## Building locally

```bash
python -m venv .venv && . .venv/bin/activate        # Windows: .venv\Scripts\activate
pip install -r docs/requirements.txt
mkdocs serve                                        # http://127.0.0.1:8000, rebuilds on save
```

To include the rendered API references:

```bash
for spec in docs/api/openapi/*.json; do
  npx @redocly/cli@1.25.15 build-docs "$spec" -o "docs/api/reference/$(basename "$spec" .json).html"
done
```

## Writing

- **Lead with the answer.** Say what a page or section is for, then the details.
- **One topic per page.** Link to other pages instead of repeating them; the navigation is in `mkdocs.yml`.
- **Name the file.** Link to the file or setting you describe (`config/controls/mcp-gateway.yaml`,
  `Inspection__Guardrail__Scope`), so readers can find it.
- **Commands should run as written.** Mark placeholders as `<like-this>`.
- **Add a page to the navigation** in `mkdocs.yml`. CI builds the site with `--strict` for anchors and navigation.
- **Diagrams** are Mermaid code blocks (` ```mermaid `), so they stay reviewable as text.
- **Tooling:** Material for MkDocs reaches end of life in May 2027. Its successor, Zensical, reads the same
  `mkdocs.yml`, so the move is a tooling change, not a rewrite.
- **API changes** belong in the code: summaries (`WithSummary`), tags and response types go on the endpoint, and the
  OpenAPI description is regenerated from it. The guides in `docs/api` explain concepts, roles and examples.
