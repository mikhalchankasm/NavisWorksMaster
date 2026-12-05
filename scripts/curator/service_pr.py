"""Is a PR a service PR (docs/REVIEW_POLICY.md "Service PRs")?

Usage: python -m scripts.curator.service_pr <pr-number | file.diff> [--repo owner/repository]
       [--merge [--wait-minutes N]]
Prints `SERVICE prep vX.Y.Z.W`, `SERVICE checksums vX.Y.Z.W` or `NOT SERVICE: <reason>`.
"""

import argparse
import json
import re
import subprocess
import time

from scripts.check_version_consistency import DECLARATIONS

REPO = "mikhalchankasm/NavisWorksMaster"
GH_TIMEOUT = 120
NOTES = re.compile(r"docs/releases/v(\d+\.\d+\.\d+\.\d+)\.md")
VERSION_PATTERNS = {
    path: [re.compile(pattern) for pattern in patterns]
    for path, patterns in DECLARATIONS.items()
}


class NotService(Exception):
    pass


def _gh(*args):
    """Run gh; a hung call becomes a failed result instead of blocking the curator."""
    try:
        return subprocess.run(["gh", *args], capture_output=True, text=True, encoding="utf-8",
                              check=False, timeout=GH_TIMEOUT)
    except subprocess.TimeoutExpired:
        return subprocess.CompletedProcess(["gh", *args], 124, "", f"gh timed out after {GH_TIMEOUT}s")


def _files(diff):
    files = {}
    for block in re.split(r"(?m)^diff --git ", diff)[1:]:
        match = re.match(r"a/(\S+) b/(\S+)", block)
        if not match:
            raise NotService("unreadable diff header")
        files[match.group(2)] = block
    return files


def _extract_version_line(path, line):
    """Return all versions matched by a declared version pattern on this line, or None."""
    found = []
    for regex in VERSION_PATTERNS[path]:
        found.extend(regex.findall(line))
    return found if found else None


def classify(diff, base_lengths=None):
    """Return ('prep' | 'checksums', 'X.Y.Z.W'); raise NotService otherwise."""
    files = _files(diff)
    if not files:
        raise NotService("empty diff")
    new_versions, notes_new, notes_append = set(), [], []
    for path, block in files.items():
        header = block.split("\n@@", 1)[0]
        is_new = "\nnew file mode" in header
        for line in header.splitlines()[1:]:
            if not (line.startswith(("index ", "--- ", "+++ "))
                    or (line == "new file mode 100644" and NOTES.fullmatch(path))):
                raise NotService(f"{path}: file metadata changed: {line.strip()!r}")
        body = block.split("\n@@", 1)[1] if "\n@@" in block else ""
        lines = body.splitlines()
        added = [line[1:] for line in lines if line.startswith("+")]
        removed = [line[1:] for line in lines if line.startswith("-")]
        if path in VERSION_PATTERNS:
            hunks = re.split(r"(?m)^@@", "\n@@" + body)[1:] if body else []
            if not hunks:
                raise NotService(f"{path}: no diff hunks")
            for hunk_body in hunks:
                hunk_lines = hunk_body.splitlines()[1:]
                h_removed = [line[1:] for line in hunk_lines if line.startswith("-")]
                h_added = [line[1:] for line in hunk_lines if line.startswith("+")]
                if not h_added or len(h_added) != len(h_removed):
                    raise NotService(f"{path}: version lines must be replaced 1-for-1 per hunk (removed {len(h_removed)}, added {len(h_added)})")
                for old_line, new_line in zip(h_removed, h_added):
                    old_matches = _extract_version_line(path, old_line)
                    new_matches = _extract_version_line(path, new_line)
                    if not old_matches or not new_matches:
                        raise NotService(f"{path}: non-version line changed: {new_line.strip()!r}")
                    stripped_old = re.sub(r"\d+\.\d+\.\d+\.\d+", "<V>", old_line)
                    stripped_new = re.sub(r"\d+\.\d+\.\d+\.\d+", "<V>", new_line)
                    if stripped_old != stripped_new:
                        raise NotService(f"{path}: non-version text changed on line: {new_line.strip()!r}")
                    new_versions.update(new_matches)
            continue
        match = NOTES.fullmatch(path)
        if not match:
            raise NotService(f"file outside the service set: {path}")
        version = match.group(1)
        if is_new:
            if not added:
                raise NotService(f"{path}: new release notes file is empty")
            notes_new.append(version)
            continue
        if removed:
            raise NotService(f"{path}: existing notes lines changed or removed")
        if body.count("\n@@") or not any(line.strip() for line in added):
            raise NotService(f"{path}: additions must be one appended block")
        hunk = re.match(r" -(\d+)(?:,(\d+))? \+\d+(?:,\d+)? @@", lines[0] if lines else "")
        length = (base_lengths or {}).get(path)
        if not hunk or length is None:
            raise NotService(f"{path}: append position cannot be verified without the base file")
        old_start, old_count = int(hunk.group(1)), int(hunk.group(2) or 1)
        if old_start + max(old_count, 1) - 1 != length:
            raise NotService(f"{path}: checksums must be appended at the end of the notes")
        saw_added = False
        for hunk_line in lines[1:]:
            if hunk_line.startswith("+"):
                saw_added = True
            elif saw_added and hunk_line.startswith(" "):
                raise NotService(f"{path}: checksums must be appended after the final existing line")
        if next(line for line in added if line.strip()).strip() != "## Published Checksums":
            raise NotService(f"{path}: appended block must start with '## Published Checksums'")
        notes_append.append(version)
    if notes_new and notes_append:
        raise NotService("mixes a new release note with appended checksums")
    if notes_append:
        if new_versions or len(notes_append) != 1:
            raise NotService("checksums PR must touch exactly one release note and no version files")
        return "checksums", notes_append[0]
    if len(notes_new) != 1:
        raise NotService("prep PR must add exactly one release note")
    if new_versions != {notes_new[0]}:
        raise NotService(f"version bumps {sorted(new_versions)} do not match notes v{notes_new[0]}")
    missing = sorted(set(VERSION_PATTERNS) - set(files))
    if missing:
        raise NotService("prep PR must bump all version files: missing " + ", ".join(missing))
    return "prep", notes_new[0]


def pr_diff(pr, repo=REPO):
    result = _gh("pr", "diff", str(pr), "-R", repo)
    if result.returncode:
        raise NotService(f"gh pr diff failed: {result.stderr.strip()}")
    return result.stdout


def base_lengths(pr, diff, repo=REPO):
    view = _gh("pr", "view", str(pr), "-R", repo, "--json", "baseRefOid", "-q", ".baseRefOid")
    base, lengths = view.stdout.strip(), {}
    for path, block in _files(diff).items():
        if NOTES.fullmatch(path) and "\nnew file mode" not in block.split("@@", 1)[0]:
            raw = _gh("api", f"repos/{repo}/contents/{path}?ref={base}", "-H", "Accept: application/vnd.github.raw")
            if raw.returncode == 0:
                lengths[path] = len(raw.stdout.splitlines())
    return lengths


class MergeRefused(Exception):
    pass


def _pr_view(pr, repo, fields):
    result = _gh("pr", "view", str(pr), "-R", repo, "--json", fields)
    if result.returncode:
        raise MergeRefused(f"gh pr view failed: {result.stderr.strip()}")
    try:
        data = json.loads(result.stdout)
    except ValueError as error:
        raise MergeRefused("gh pr view returned invalid JSON") from error
    if not isinstance(data, dict):
        raise MergeRefused("gh pr view returned no PR object")
    return data


def _head_view(pr, repo):
    data = _pr_view(pr, repo, "headRefOid,mergeStateStatus,statusCheckRollup")
    if not isinstance(data.get("headRefOid"), str) or not re.fullmatch(r"[0-9a-f]{40}", data["headRefOid"]):
        raise MergeRefused("missing or invalid head")
    return data


def _checks_pending(checks):
    if not isinstance(checks, list) or not checks:
        raise MergeRefused("checks missing on head")
    pending = False
    for check in checks:
        if not isinstance(check, dict):
            raise MergeRefused("invalid check on head")
        name = check.get("name") or check.get("context") or "unnamed check"
        if check.get("__typename") == "CheckRun":
            status = check.get("status")
            if status == "COMPLETED":
                if check.get("conclusion") != "SUCCESS":
                    raise MergeRefused(f"check not green: {name}")
            elif status in {"QUEUED", "IN_PROGRESS", "WAITING", "PENDING", "REQUESTED"}:
                pending = True
            else:
                raise MergeRefused(f"missing or unknown check status: {name}")
        elif check.get("__typename") == "StatusContext":
            if check.get("state") == "PENDING":
                pending = True
            elif check.get("state") != "SUCCESS":
                raise MergeRefused(f"check not green: {name}")
        else:
            raise MergeRefused(f"unknown check type: {name}")
    return pending


def _stacked_children(pr, repo):
    """Open PRs based on this PR's head branch; deleting that branch would close them."""
    branch = _pr_view(pr, repo, "headRefName").get("headRefName")
    if not isinstance(branch, str) or not branch:
        raise MergeRefused("missing head branch name")
    result = _gh("pr", "list", "-R", repo, "--state", "open", "--base", branch, "--json", "number")
    if result.returncode:
        raise MergeRefused(f"gh pr list failed: {result.stderr.strip()}")
    try:
        return sorted(child["number"] for child in json.loads(result.stdout or "[]"))
    except (ValueError, KeyError, TypeError) as error:
        raise MergeRefused("gh pr list returned invalid JSON") from error


def merge_service(pr, repo, head, wait_minutes):
    deadline = time.monotonic() + wait_minutes * 60
    while True:
        current = _head_view(pr, repo)
        if current["headRefOid"] != head:
            raise MergeRefused("head changed")
        if not _checks_pending(current.get("statusCheckRollup")):
            break
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            raise MergeRefused("checks pending on head")
        time.sleep(min(15, remaining))
    if current.get("mergeStateStatus") != "CLEAN":
        raise MergeRefused(f"merge state is not CLEAN: {current.get('mergeStateStatus')}")
    try:
        children = _stacked_children(pr, repo)
    except MergeRefused as error:
        print(f"keeping the head branch: stacked PRs could not be checked ({error})")
        children = None
    delete = ["--delete-branch"] if children == [] else []
    if children:
        print("keeping the head branch: it is the base of open " + ", ".join(f"#{n}" for n in children))
    result = _gh("pr", "merge", str(pr), "-R", repo, "--squash", *delete, "--match-head-commit", head)
    if result.returncode:
        raise MergeRefused(f"gh pr merge failed: {result.stderr.strip()}")
    merged = _pr_view(pr, repo, "mergeCommit").get("mergeCommit")
    sha = merged.get("oid") if isinstance(merged, dict) else None
    if not isinstance(sha, str) or not re.fullmatch(r"[0-9a-f]{40}", sha):
        raise MergeRefused("merge commit could not be confirmed")
    print(f"RESULT MERGED {sha}")
    return 0


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("target", help="PR number or local .diff file")
    parser.add_argument("--repo", default=REPO)
    parser.add_argument("--merge", action="store_true", help="merge a green service PR on its exact head")
    parser.add_argument("--wait-minutes", type=int, default=0, help="wait for pending checks (0 to 40 minutes)")
    args = parser.parse_args(argv)
    if not 0 <= args.wait_minutes <= 40:
        parser.error("--wait-minutes must be between 0 and 40")
    if args.merge and not args.target.isdigit():
        parser.error("--merge requires a PR number")
    try:
        head = _head_view(args.target, args.repo)["headRefOid"] if args.merge else None
        if args.target.isdigit():
            diff = pr_diff(args.target, args.repo)
            lengths = base_lengths(args.target, diff, args.repo)
        else:
            with open(args.target, encoding="utf-8") as handle:
                diff = handle.read()
            lengths = {}
        kind, version = classify(diff, lengths)
        print(f"SERVICE {kind} v{version}")
        if args.merge:
            return merge_service(args.target, args.repo, head, args.wait_minutes)
        return 0
    except (NotService, MergeRefused, OSError) as reason:
        if args.merge:
            print(f"RESULT NOT_MERGED {reason}")
        else:
            print(f"NOT SERVICE: {reason}")
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
