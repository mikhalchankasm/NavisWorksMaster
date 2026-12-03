# Review policy

Adopted from `Avox` (`mikhalchankasm/Avox`) and adapted to `mikhalchankasm/NavisWorksMaster` (`main`). Applies to every PR in this repository.

## Findings

- Review threads are answered.
- Fix in the PR: every P0 and P1, and any finding about safety, write guards,
  document/model writes, live Navisworks installation safety, or data loss,
  whatever its badge.
- P2/P3 edge cases go to a follow-up Issue by default after the correction pass.
  A further correction pass for P2/P3 needs the owner's word. This keeps the
  two-attempts rule of `AGENTS.md` section 3 from turning into review loops.
- When a finding is moved to a follow-up, reply in the thread with the Issue
  number; resolve older fixed threads after the reviewer's next verdict on the
  current head (or resolve deferred P2 threads naming the follow-up Issue when
  merging a zero-P1 head under branch protection).

## Updating a branch with `main`

- A branch update that only merges `main` (a merge commit whose PR diff is
  unchanged under C2 verification) needs no new review. Green CI on the new
  head is enough to merge.
- Any other change after a review — a fix, a rebase that alters the diff, or a
  new commit — needs a clean review of the current head before merge.

## Before opening a PR (pre-PR gate)

Before opening a PR (and on every executor worktree result):

1. Run `python -m scripts.curator.pre_pr_check --worktree <path>` (default base
   `origin/main`). It checks `git diff --check`, PR size limits (`AGENTS.md`
   section 3; `--size-exception "<reason>"` raises the cap to 900 lines / 20
   files with the reason stated in the PR), `[Description("...")]` word loss
   across changed `NavisHelper.McpServer/` files, and L0 tests (`--static-only`
   skips L0). The final line must be `READY` (exit 0).
2. Run a pre-PR Codex advisor review (`python -m scripts.external_worktree_executor --provider codex-plan`
   in a disposable `advice/` worktree, or tool-less `scripts/review/codex-review.ps1 -Base origin/main`).
   Fix P1 and P2 findings from this pre-PR pass before opening the PR, within
   the two-attempts rule.

## GitHub PR review and merge (`scripts.curator.pr_merge`)

`python -m scripts.curator.pr_merge <pr>` merges a reviewed code PR:

- Waits for a `@codex review` verdict from `chatgpt-codex-connector[bot]` on
  the exact current head (requesting `@codex review` after 3 and 15 minutes; a
  `+1` reaction counts only after that request on the same head).
- Verifies C2 `main`-only merge updates when the head moves via `update-branch`.
- Waits for every reported CI check on that exact head to pass.
- Resolves older Codex threads only when the PR author's reply names a commit
  already in that head; any other unresolved thread stops the merge.
- Merges strictly via `gh pr merge --squash --match-head-commit <head>`.
- `--after N` waits for PR `N` to merge first.
- Final line is `RESULT MERGED <sha>` or `RESULT NOT_MERGED <reason>` (exit 0
  only when confirmed merged).

For a P2-only loop on one head with zero P0/P1 findings, the curator inspects
the diff, files a follow-up Issue, cites it in the P2 thread(s), resolves the
deferred thread(s) to satisfy branch protection, merges with
`--squash --match-head-commit <head>`, and reports the follow-up to the owner.

## Service PRs (`scripts.curator.service_pr`)

Two kinds of PR carry no code and merge on green CI without `@codex review`:

- **Release preparation (`prep`):** changes only version-declaration lines in
  the 11 version files tracked by `scripts/check_version_consistency.py`, all
  matching the version of the newly added `docs/releases/vX.Y.Z.W.md`.
- **Published checksums (`checksums`):** appends one block starting with
  `## Published Checksums` at the end of an existing `docs/releases/vX.Y.Z.W.md`
  with no existing line modified or removed.

Run `python -m scripts.curator.service_pr <pr>` to verify classification, or
`python -m scripts.curator.service_pr <pr> --merge --wait-minutes 20` to merge
a green service PR on its exact head.

## Branch cleanup (`scripts.curator.cleanup_merged_branches`)

After merges, run `python -m scripts.curator.cleanup_merged_branches` to preview
remote heads of merged PRs eligible for deletion; pass `--apply` to delete them.
