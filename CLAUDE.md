## graphify

This project has a knowledge graph at graphify-out/ with god nodes, community structure, and cross-file relationships.

Rules:
- When graphify-out/graph.json exists, use the graph before your first grep, search or source-file read for a codebase question, and put this rule in every subagent prompt that explores code. For a precise structural lookup, run a terse `file:line` command — `graphify def NAME`, `graphify callers NAME` / `graphify callees NAME` (add `--depth 3` for callers of callers), `graphify chain FROM TO`, `graphify importers FILE`, `graphify tests NAME`, or `graphify outline FILE`; `callers` already cross-checks with rg, so do not grep again to confirm. Use `graphify query "<question>"` for a broad question about how a feature spans files. Read raw files only for the lines these commands point to. Use `graphify path "<A>" "<B>"` for relationships and `graphify explain "<concept>"` for focused concepts. When the answer is under a Markdown heading, `graphify section "<heading>"` prints that section's text, so the .md need not be opened. These return a scoped subgraph, usually much smaller than GRAPH_REPORT.md or raw grep output.
- If graphify-out/wiki/index.md exists, use it for broad navigation instead of raw source browsing.
- Read graphify-out/GRAPH_REPORT.md only for broad architecture review or when query/path/explain do not surface enough context.
- After modifying code, run `graphify update .` to keep the graph current (AST-only, no API cost).
- A committed graphify-out/graph.json is rewritten whole on every build, so a large diff to it in a pull request is expected. Do not flag it as churn or suggest skipping the graph rebuild or its hooks.

## Team setup: project skills

Project skills live in `.claude/skills/` and are committed, so Claude Code loads them for everyone who clones this repo. Prefer them over ad-hoc approaches:

- `excalidraw-diagram` for any architecture or flow diagram. Save the `.excalidraw` file and its rendered PNG under `docs/`.
- `apple-design` when building or reviewing instructor-app UI.
- `graphify` for codebase questions (see the graphify section above).
- Engineering and workflow skills (`tdd`, `diagnosing-bugs`, `to-spec`, `triage`, `code-review`, and others) for their matching tasks.

One-time install per machine (the skills are files, but two of them call tools that must be installed):

```powershell
pip install graphifyy   # then put Python's Scripts folder on PATH so `graphify` resolves; .claude/settings.json hooks call it
pip install uv          # renderer for excalidraw-diagram
cd .claude/skills/excalidraw-diagram/references; uv sync; uv run playwright install chromium
```

The diagram renderer fetches Excalidraw from esm.sh, so it needs internet access when rendering.
