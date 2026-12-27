# Release process

How to cut a NavisHelper release. Follow the order; each step relies on the one before.
A release changes no code: fixes go in through their own PRs first.

## Who decides

- The owner asks for the release and approves publishing it.
- Two scripts inside packaging install NavisHelper into a temporary folder:
  `scripts/test_package_install.ps1` and `scripts/test_installer_upgrade.ps1`. The agent
  permissions deny them. Ask the owner before step 4, say that packaging runs both, and do not
  start them another way or remove the calls.
- Close Navisworks only through the owner. While it runs, the package test **skips itself with a
  warning**, and packaging still ends with exit code 0.

## 1. Before the release PR

- Every fix is merged and CI on `main` is green.
- The whole diff since the last tag was reviewed by `scripts/review/codex-review.ps1 -Base <last tag>`
  and `scripts/review/claude-review.ps1`. Every P1 and P2 is fixed, or its rejection is reported to
  the owner with the reason.
- Ask the owner for an L3 window (AGENTS.md section 4).

## 2. Release PR

- Change the version in the files `scripts/check_version_consistency.py` lists, and nothing else.
- Add `docs/releases/vX.Y.Z.W.md`: Russian, for users. Say what changed, what behaves differently,
  how it was tested and what was not. Status and command names are the ones the interface shows.
- Run L2 on the last commit of the PR. If `main` moved, merge it into the branch and run L2 again.
- In the L3 window, with that build installed: the plugin loads, `host_status` shows the new
  version, one read command and every changed command family work on a copy of a model. Without a
  window the release may still go out if the owner wants it, but the notes must say that nothing was
  checked in a live Navisworks.
- Merge with `python -m scripts.curator.service_pr <pr> --merge --wait-minutes 20`
  ([REVIEW_POLICY.md](REVIEW_POLICY.md)).

## 3. A clean checkout

Use a separate worktree at the merged `origin/main` commit, with no changed files.
`git diff <L2 commit> HEAD` must be empty. A build takes about 0.5 GB of disk space.

## 4. Build

Run in this order; the second command reuses the plugin built by the first.

```powershell
$v = 'X.Y.Z.W'
$out = "$PWD\artifacts\release-$v"
$name = "NavisHelper-full-win-x64-framework-dependent-$v"
python scripts/build_lock.py -- powershell -NoProfile -ExecutionPolicy Bypass -File tools/package_distribution.ps1 -OutputRoot $out -PackageName $name
python scripts/build_lock.py -- powershell -NoProfile -ExecutionPolicy Bypass -File tools/build_installer.ps1 -AppVersion $v -SkipBuild -OutputRoot $out
python scripts/build_mcpb.py --server-dir "$out\$name\McpServer" --output "$out\NavisHelper-$v.mcpb" --version $v
Copy-Item artifacts\plugin-matrix.json "$out\release-receipt.json"
```

Read the output, not only the exit code. Both lines must be there:

- `Package install smoke test passed`
- `Installer smoke passed`

## 5. Check the files

```powershell
python scripts/check_release_assets.py --version $v --dir $out --write-sums
```

It must print `RELEASE_FILES READY`. It checks that all files are present, the checksums, that the
archives are intact, contain no debug symbols and hold the plugin files named in the receipt, the
source commit, the extension version, and the sizes.

| File | Usual size, MiB | Allowed |
| --- | --- | --- |
| `NavisHelper-X.mcpb` | 2.1–2.4 | 1.5–3.5 |
| `NavisHelper-full-…-X.zip` | 42.8–44.5 | 33–56 |
| `NavisHelperSetup-X.exe` | 30.9–32.4 | 24–41 |

A size out of range means something was added or lost. Find it first. Change the range in
`scripts/check_release_assets.py` and here only when the new size is intended, and say why in the PR.
The limits for source files are in AGENTS.md section 3; `pre_pr_check` and CI enforce them.

## 6. Publish

`git ls-remote --tags origin "v$v"` must print nothing: with an existing tag `gh release create`
ignores `--target` and publishes the files against another commit.

```powershell
gh release create "v$v" --target (git rev-parse HEAD) --title "NavisHelper $v" --notes-file "docs/releases/v$v.md" --latest "$out\NavisHelper-$v.mcpb" "$out\$name.zip" "$out\NavisHelperSetup-$v.exe" "$out\release-receipt.json" "$out\SHA256SUMS.txt"
gh release download "v$v" --dir "$out\published"
git fetch origin --tags
python scripts/check_release_assets.py --version $v --dir "$out\published" --commit "v$v"
```

The release must be the latest one, and the downloaded files must be `READY` too. Never move a
published tag or replace its files: a mistake is fixed by the next version.

## 7. Report

Tell the owner the release link, what was tested, what was not, and which findings were left open.
Installing it on the owner's machine is a separate step (AGENTS.md section 1). The Claude Desktop
extension is not updated by the installer: the owner opens the `.mcpb` file.
