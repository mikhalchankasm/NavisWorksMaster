# NavisHelper Agent Instructions

The only document you must read before a task. Every agent reads this file,
whichever tool it runs in.

## 1. Safety boundary

Branch discipline:

- One new task branch per task, created from the current `origin/main`.
- Direct development on `main` and direct push to `main` are prohibited.
- Merge under branch protection; bypassing it is forbidden.

The live Navisworks install:

- `%APPDATA%\Autodesk\ApplicationPlugins\NavisHelper.bundle` is the owner's
  working installation. The owner authorizes the latest validated `origin/main`
  build without asking again, including MCP and existing NavisHelper client entries.
  Preserve unrelated settings.
- Back up replaced files; close Navisworks without losing unsaved work; verify
  installed hashes. Keep successful updates; roll back on installation/check failure.
- Experimental installs need task authorization and restoration unless the owner
  requests keeping them. Live tests require an agreed window.

What `.claude/settings.json` can and cannot do:

- Permission patterns match a **command prefix**; this section is the boundary.
- Live scripts are denied in bare and documented PowerShell forms; other launchers,
  flag orders, bundle copies and `main` refspecs may evade those patterns.
- No interpreter (`powershell`, `pwsh`, `cmd`, `bash -c`) or live script belongs on
  the allowlist (`scripts/check_agent_docs.py`). Tool gates do not revoke the
  standing installation authorization above.

Do not infer permission from an unmatched rule. Direct pushes to `main` remain
prohibited; protected merges and live tests follow the authorized task scope.

Structural ratchets:

- A new feature family must not be introduced as another partial of
  `NavisHelperPanel`, `DocumentCommandService`, or an MCP tool container.
  New behavior gets its own type; existing partial files may be changed only
  when maintaining their existing feature family.
- Do not raise `scripts/navishelper_partial_limits.txt` merely to make a new
  partial compile. A deliberate boundary migration must reduce or preserve the
  reviewed count and explain why. The automated partial-count ratchet currently
  covers the compatibility god-classes listed in that file; the separate-type
  rule for MCP tool containers is enforced by review plus MCP catalog/stdin
  smoke checks.
- Every compiled class derived from `AddInPlugin` must either have an active
  `[Plugin]` attribute or be referenced from another compiled source file.
  `scripts/check_navishelper_compile.py` enforces this reachability guard.

External Claude Code review (before release prep, risky changes, or when asked; prefer `/claude-review`):

- Prefer `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/review/claude-review.ps1` (tool-less, subscription login). Without the wrapper, pipe collected context via stdin; never let Claude inspect the workspace.
- Do not use `ANTHROPIC_API_KEY`.
- Do not pass `--bare` or a low `--max-budget-usd`.
- Do not allow Claude to edit files, run tools/commands, commit, push, publish, or perform release actions.
- If Claude implies a tool call, treat the review as failed and fall back to Codex. Evaluate findings and apply fixes yourself.
- Reverse direction: `scripts/review/codex-review.ps1 -Base origin/main` (tool-less diff to Codex, no workspace/network access).

Documentation language policy:

- Neutral UI resources are written in English; matching values in
  `Properties/Resources.ru.resx` are written in Russian.
- New hard-coded user-facing UI strings are prohibited except for invariant
  product names and technical identifiers.
- MCP, protocol, and agent contracts keep their existing language and are not
  changed as part of UI localization work.
- Code comments, MCP tool descriptions, `docs/MCP_*`, and new agent-facing
  documents are written in English by default.
- Existing documents do not need to be translated in bulk. User-facing README
  sections, prompts, release notes, and end-user workflow documentation remain
  Russian unless an existing file clearly uses English.

## 2. What to read before a task

Only these:

1. this file;
2. the task brief in the Issue (template: `docs/TASK_BRIEF.md`, max 2 KB);
3. the source files you are changing.

No brief means the task is not ready: return it and say what is missing.

**If the brief cannot hold, stop and say so instead of working around it.** A brief
that contradicts itself — move this file, do not touch tests, keep CI green, while
eight tests hard-code the path — is not a puzzle to solve quietly. Escalate it.
Disclose your own shortcuts the same way: state what you did, that it is a
shortcut, and how to close it.

Read one of these only when you are changing what it describes, never as
background:

| Area | Document |
| --- | --- |
| build configurations, SDK version bindings, bundle deployment | [BUILD_BUNDLE_RULES.md](BUILD_BUNDLE_RULES.md) |
| plugin/MCP architecture, Navisworks API gotchas, redline JSON, projection | [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) |
| MCP tool input/output fields | [docs/MCP_TOOL_CONTRACTS.md](docs/MCP_TOOL_CONTRACTS.md) |
| how an MCP client should drive the tools | [docs/MCP_CLIENT_GUIDE.md](docs/MCP_CLIENT_GUIDE.md) |
| PR review gate, `@codex review`, curator scripts | [docs/REVIEW_POLICY.md](docs/REVIEW_POLICY.md) |

## 3. Running a task

- One task = one branch = one PR = one session. When it ends, close the session.
- At most three Issue comments: taken / result with evidence / blocker.
  Work-in-progress lives in the PR description and is overwritten, not appended.
- Two attempts: implementation plus one correction pass. No result after that —
  stop, return the card, record the blocker. Do not open a third PR.
- PR size, two numbers rather than one, because a modification and a new file do
  not cost the same to review:
  - changes to existing code: at most 400 changed lines and 10 files; a new MCP
    tool's guard-required edits (tool counts, catalog, baseline, capability
    table, count asserts) do not count toward the 10;
  - new, self-contained code shipped with its tests: at most 800 lines and 5 files;
  - a move-only refactor whose equivalence is proven by a mechanical criterion
    stated in its brief, which must check that the goal was reached and not only
    that nothing broke.

  Do not reach for the larger number because the smaller one is inconvenient. Use
  it only when you can say what makes that review cheaper.
- Files over 80 KB: targeted patches only, never a whole rewrite. Today these are
  `NavisHelper/Properties/Resources*.resx`, large `docs/` files, `site/assets/video/`.
- C# lines: at most 200 characters (`scripts/check_source_sizes.py`, `pre_pr_check`).

## 4. Verification levels

| Level | When | What |
| --- | --- | --- |
| L0 | while working | `dotnet test NavisHelper.McpServer.Tests/NavisHelper.McpServer.Tests.csproj -c Release --filter <the affected area>` |
| L1 | before the PR | nothing locally — CI runs the `scripts/check_*.py` guards, the non-Navisworks builds and the full test suite |
| L2 | before merge | once, on the final SHA: the full plugin matrix `Release2024`/`Release2025`/`Release2026`/`Release2027` at `-p:Platform=x64`, which CI cannot run because runners have no Navisworks SDK |
| L3 | live Navisworks | only in an agreed window, batched across tasks; `scripts/check_installed_bundle_drift.py` first |

Never repeat a level on an unchanged SHA to get a different result.

Most Navisworks-plugin behavior can only be confirmed at L3, because it depends
on the Autodesk runtime. A change that claims a runtime effect and has not
reached L3 says so in the PR.

## 5. Where things live

Task and acceptance criteria — its Issue. Queue — the Project board. Diff and
review — its PR. Durable decisions — the owning doc under `docs/`.

No second backlog, no local status log, no chat archive. A fact belongs to
exactly one document; if you find the same fact in two, delete one and link it.

## 6. Roles

- The owner assigns the lead and accepts the result. Never bypass branch protection.
- **Curator** owns the brief, coordination, independent checks (L0/L2/acceptance), GitHub PR/merge, and live Navisworks/MCP work.
- **Codex (`codex`)** is the default executor for bounded tasks (code, tests, docs, review fixes) via `python -m scripts.external_worktree_executor` in an isolated worktree and `CODEX_HOME` ([EXTERNAL_EXECUTORS.md](docs/EXTERNAL_EXECUTORS.md)) — no MCP, no Navisworks, no merge authority.
- **Pre-PR & PR review:** run `scripts.curator.pre_pr_check` + Codex advisor (`codex-plan` or `codex-review.ps1`) before opening a PR; merge code PRs only on green CI + clean `@codex review` via `scripts.curator.pr_merge` ([REVIEW_POLICY.md](docs/REVIEW_POLICY.md)). Service PRs use `scripts.curator.service_pr`.
- A same-account review of one's own work is a report, not an approval.
