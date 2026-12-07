"""Delete unused remote heads of merged PRs; preview changes by default."""

import argparse
import json
import subprocess
import sys
from urllib.parse import quote

GH_TIMEOUT = 120


def gh(*args):
    result = subprocess.run(
        ["gh", *args], capture_output=True, text=True, check=True,
        encoding="utf-8", errors="replace", timeout=GH_TIMEOUT,
    )
    return result.stdout.strip()


def delete_remote_branch(repo, branch, expected_oid):
    """Delete the head only if it still points at expected_oid (#829).

    The REST DELETE has no precondition, so a push to the branch between the check and the
    delete would be lost. A leased push deletes nothing when the ref has moved.
    """
    ref = "refs/heads/" + branch
    subprocess.run(
        ["git", "push", "--quiet", f"--force-with-lease={ref}:{expected_oid}", f"https://github.com/{repo}.git", ":" + ref],
        capture_output=True, text=True, check=True, encoding="utf-8", errors="replace", timeout=GH_TIMEOUT,
    )


def open_prs(repo):
    lines = gh(
        "api", "--paginate",
        f"repos/{repo}/pulls?state=open&per_page=100",
        "--jq", ".[] | {number, headRefName: .head.ref, baseRefName: .base.ref} | @json",
    )
    return [json.loads(line) for line in lines.splitlines()]


def keep_reason(branch, default_branch, prs):
    if branch == default_branch:
        return "default branch"
    if branch.startswith("archive/"):
        return "archive branch"
    for pr in prs:
        if pr["baseRefName"] == branch:
            return f"base of #{pr['number']}"
        if pr["headRefName"] == branch:
            return f"head of open #{pr['number']}"
    return None


def positive_limit(value):
    limit = int(value)
    if limit < 1:
        raise argparse.ArgumentTypeError("limit must be positive")
    return limit


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", help="GitHub repository OWNER/REPO")
    parser.add_argument("--limit", type=positive_limit, default=100)
    parser.add_argument("--apply", action="store_true", help="delete eligible remote heads")
    args = parser.parse_args()
    try:
        repo = args.repo or gh("repo", "view", "--json", "nameWithOwner", "--jq", ".nameWithOwner")
        if len(repo.split("/")) != 2 or not all(repo.split("/")):
            raise ValueError("expected repository OWNER/REPO")
        default_branch = gh("api", f"repos/{repo}", "--jq", ".default_branch")
        if not default_branch or default_branch == "null":
            raise ValueError("repository default branch is unavailable")
        merged = json.loads(gh(
            "pr", "list", "--repo", repo, "--state", "merged", "--limit", str(args.limit),
            "--json", "number,headRefName,headRefOid,isCrossRepository,headRepositoryOwner",
        ))
        branches = {}
        for line in gh(
            "api", "--paginate", f"repos/{repo}/branches?per_page=100",
            "--jq", ".[] | {name, sha: .commit.sha} | @json",
        ).splitlines():
            branch_ref = json.loads(line)
            branches[branch_ref["name"]] = branch_ref["sha"]
        prs = open_prs(repo)
        seen = set()
        for pr in merged:
            branch = pr["headRefName"]
            if branch in seen:
                continue
            seen.add(branch)
            if pr["isCrossRepository"]:
                print(f"KEEP {branch} fork head")
                continue
            if branch not in branches:
                print(f"KEEP {branch} missing branch")
                continue
            reason = keep_reason(branch, default_branch, prs)
            if reason:
                print(f"KEEP {branch} {reason}")
                continue
            if not args.apply:
                if branches[branch] != pr["headRefOid"]:
                    print(f"KEEP {branch} moved after merge of #{pr['number']}")
                    continue
                print(f"WOULD_DELETE {branch} #{pr['number']}")
                continue
            prs = open_prs(repo)
            reason = keep_reason(branch, default_branch, prs)
            if reason:
                print(f"KEEP {branch} {reason}")
                continue
            head_sha = gh(
                "api", f"repos/{repo}/git/ref/heads/{quote(branch, safe='/')}",
                "--jq", ".object.sha",
            )
            if head_sha != pr["headRefOid"]:
                print(f"KEEP {branch} moved after merge of #{pr['number']}")
                continue
            try:
                delete_remote_branch(repo, branch, head_sha)
            except subprocess.CalledProcessError as error:
                print(f"KEEP {branch} delete refused (moved or protected): {(error.stderr or '').strip()[:200]}")
                continue
            print(f"DELETED {branch} #{pr['number']}")
        return 0
    except (subprocess.CalledProcessError, subprocess.TimeoutExpired, OSError, ValueError, KeyError, TypeError) as error:
        detail = error.stderr if isinstance(error, subprocess.CalledProcessError) else str(error)
        print(f"ERROR {detail or error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
