"""Curator merge of one reviewed PR under docs/REVIEW_POLICY.md.

Usage:
  python -m scripts.curator.pr_merge <pr> [--after <pr>] [--repo owner/name]

Waits for a Codex verdict on the current head (asks `@codex review` after 3 and
15 minutes) and merges only that exact head, once the checks reported on it are
green, with `--match-head-commit`. C2 permits a main-only merge update without a
new review. Service PRs use `scripts.curator.service_pr`. The last line is always
`RESULT MERGED <sha>` or `RESULT NOT_MERGED <reason>`; exit 0 only when merged.
"""

import argparse
import json
import re
import subprocess
import sys
import time

REPO = "mikhalchankasm/NavisWorksMaster"
CODEX = "chatgpt-codex-connector[bot]"
CODEX_GRAPHQL = "chatgpt-codex-connector"
ASK_AFTER = (180, 900)
FAILED = {"FAILURE", "ERROR", "CANCELLED", "TIMED_OUT", "ACTION_REQUIRED", "STARTUP_FAILURE"}
GH_TIMEOUT = 120


class Gh:
    def __init__(self, repo):
        self.repo = repo

    def run(self, *args, check=True):
        try:
            result = subprocess.run(["gh", *args], capture_output=True, text=True, encoding="utf-8",
                                    check=False, timeout=GH_TIMEOUT)
        except subprocess.TimeoutExpired:
            result = subprocess.CompletedProcess(["gh", *args], 124, "", f"timed out after {GH_TIMEOUT}s")
        if check and result.returncode:
            raise RuntimeError(f"gh {' '.join(args[:3])}: {result.stderr.strip()}")
        return result

    def json(self, *args):
        text = self.run(*args).stdout
        return json.loads(text) if text.strip() else None

    def pr(self, pr, fields):
        return self.json("pr", "view", str(pr), "-R", self.repo, "--json", fields)

    def paged(self, path):
        """Every item of a REST list endpoint; one unpaginated call returns only the first 30."""
        pages = self.json("api", "--paginate", "--slurp", path + ("&" if "?" in path else "?") + "per_page=100") or []
        return [item for page in pages for item in page or []]

    def review_threads(self, pr, fields):
        """Every review thread of the PR, `fields` selected on each node, across all GraphQL pages."""
        owner, name = self.repo.split("/")
        query = ('query($endCursor:String){repository(owner:"%s",name:"%s"){pullRequest(number:%s){reviewThreads('
                 'first:100,after:$endCursor){pageInfo{hasNextPage endCursor} nodes{%s}}}}}') % (owner, name, pr, fields)
        pages = self.json("api", "graphql", "--paginate", "--slurp", "-f", "query=" + query) or []
        return [node for page in pages for node in page["data"]["repository"]["pullRequest"]["reviewThreads"]["nodes"]]


class NotMerged(Exception):
    pass


class HeadMoved(NotMerged):
    """The branch was updated; the new head needs review or C2 verification."""

    def __init__(self, head, approved=None):
        self.head, self.approved = head, approved
        super().__init__(f"head {head[:10]} is not the reviewed head")


def base_only_update(gh, pr, approved, head):
    """Prove C2 through GitHub comparisons; incomplete evidence is not equality."""
    try:
        parents = gh.json("api", f"repos/{gh.repo}/commits/{head}")["parents"]
        if len(parents) != 2 or parents[0]["sha"] != approved:
            return False
        base_parent = parents[1]["sha"]
        base = gh.pr(pr, "baseRefName")["baseRefName"]
        prefix = f"repos/{gh.repo}/compare/{base_parent}..."
        if gh.json("api", prefix + base)["status"] not in ("identical", "ahead"):
            return False

        def files_at(sha):
            files = gh.json("api", prefix + sha)["files"]
            if len(files) >= 300:
                raise ValueError("comparison may be truncated")
            return sorted((f["filename"], f.get("previous_filename"), f["status"], re.sub(
                r"^@@ -\d+(?:,\d+)? \+\d+(?:,\d+)? @@", "@@ @@", f["patch"], flags=re.M))
                for f in files)

        return files_at(head) == files_at(approved)
    except (RuntimeError, OSError, ValueError, KeyError, TypeError):
        return False


PASSED_CONCLUSIONS = {"SUCCESS", "NEUTRAL", "SKIPPED"}


def check_state(item):
    """Normalize a statusCheckRollup item to PENDING, SUCCESS or FAILURE."""
    if item.get("__typename") == "StatusContext":
        state = item.get("state", "")
        return "SUCCESS" if state == "SUCCESS" else "FAILURE" if state in FAILED else "PENDING"
    if item.get("status") != "COMPLETED":
        return "PENDING"
    conclusion = item.get("conclusion")
    if conclusion in PASSED_CONCLUSIONS:
        return "SUCCESS"
    return "FAILURE"


def wait_review(gh, pr, sleep=time.sleep, now=time.time, log=print):
    """Return the head SHA Codex found clean; raise NotMerged on findings or timeout."""
    head = gh.pr(pr, "headRefOid")["headRefOid"]
    opened, asked, ask = now(), 0, None
    for _ in range(120):
        current = gh.pr(pr, "headRefOid")["headRefOid"]
        if current != head:
            head, opened, asked, ask = current, now(), 0, None
        if asked < len(ASK_AFTER) and now() - opened > ASK_AFTER[asked]:
            comment = gh.json("api", f"repos/{gh.repo}/issues/{pr}/comments", "-f", "body=@codex review")
            ask = ((head, comment["created_at"], comment.get("id"))
                   if gh.pr(pr, "headRefOid")["headRefOid"] == head else None)
            asked += 1
            log(f"asked @codex review ({asked})")
        # Only accept a +1 reaction on the specific @codex review request comment for this exact head.
        if ask and ask[0] == head and ask[2] is not None:
            reactions = gh.paged(f"repos/{gh.repo}/issues/comments/{ask[2]}/reactions")
            if any(r["user"]["login"] == CODEX and r["content"] == "+1" and r["created_at"] > ask[1]
                   for r in reactions):
                return head
        for comment in gh.paged(f"repos/{gh.repo}/issues/{pr}/comments"):
            if comment["user"]["login"] == CODEX and f"Reviewed commit:** `{head[:10]}" in comment["body"]:
                if "Didn't find" in comment["body"]:
                    return head
                raise NotMerged(f"Codex findings on {head[:10]}")
        nodes = gh.review_threads(pr, "isResolved comments(first:1){nodes{createdAt body author{login} originalCommit{oid}}}")
        findings = [n["comments"]["nodes"][0] for n in nodes if not n["isResolved"]
                    and (n["comments"]["nodes"][0].get("originalCommit") or {}).get("oid") == head
                    and (n["comments"]["nodes"][0].get("author") or {}).get("login") == CODEX_GRAPHQL]
        if findings:
            for finding in findings:
                log(finding["body"][:400])
            raise NotMerged(f"{len(findings)} unresolved finding(s) on {head[:10]}")
        sleep(20)
    raise NotMerged(f"no review verdict on {head[:10]}")


def wait_merged(gh, pr, sleep=time.sleep):
    for _ in range(120):
        state = gh.pr(pr, "state")["state"]
        if state == "MERGED":
            return
        if state == "CLOSED":
            raise NotMerged(f"PR {pr} to wait for was closed")
        sleep(60)
    raise NotMerged(f"PR {pr} did not merge in time")


def wait_green(gh, pr, head, sleep=time.sleep):
    """Wait until checks reported on exactly `head` all finish; raise on failure or a moved head."""
    for _ in range(240):
        view = gh.pr(pr, "headRefOid,statusCheckRollup")
        if view["headRefOid"] != head:
            raise NotMerged(f"head moved to {view['headRefOid'][:10]} while waiting for checks")
        states = [check_state(item) for item in view.get("statusCheckRollup") or []]
        if "FAILURE" in states:
            raise NotMerged(f"checks failed on {head[:10]}")
        if states and "PENDING" not in states:
            return
        sleep(30)
    raise NotMerged(f"checks did not finish on {head[:10]}")


FIX_REPLY_RE = re.compile(r"\b(?:fix(?:ed|es)?|resolved|addressed)\b", re.IGNORECASE)


def resolve_fixed_threads(gh, pr, head):
    curator = gh.pr(pr, "author")["author"]["login"]
    threads = gh.review_threads(
        pr, "id isResolved comments(first:100){pageInfo{hasNextPage} nodes{body author{login} originalCommit{oid}}}")
    remaining = 0
    for thread in threads:
        if thread["isResolved"]:
            continue
        comments = thread["comments"]["nodes"]
        first = comments[0]
        fixed = False
        if ((first.get("author") or {}).get("login") == CODEX_GRAPHQL
                and (first.get("originalCommit") or {}).get("oid") not in (None, head)
                and not thread["comments"].get("pageInfo", {}).get("hasNextPage")):
            for reply in comments[1:]:
                if (reply.get("author") or {}).get("login") != curator:
                    continue
                if not FIX_REPLY_RE.search(reply["body"]):
                    continue
                for sha in re.findall(r"(?<![\w])[0-9a-fA-F]{7,40}(?![\w])", reply["body"]):
                    try:
                        compare = gh.json("api", f"repos/{gh.repo}/compare/{sha}...{head}") or {}
                    except RuntimeError:
                        continue
                    fixed |= compare.get("status") in ("identical", "ahead")
        if fixed:
            mutation = 'mutation{resolveReviewThread(input:{threadId:%s}){thread{isResolved}}}' % json.dumps(thread["id"])
            result = gh.json("api", "graphql", "-f", "query=" + mutation) or {}
            data = result.get("data") or {}
            fixed = ((data.get("resolveReviewThread") or {}).get("thread") or {}).get("isResolved") is True
        remaining += not fixed
    if remaining:
        raise NotMerged(f"{remaining} unresolved review thread(s) on {head[:10]}")


def stacked_children(gh, pr):
    """Open PRs based on this PR's head branch; deleting that branch would close them."""
    branch = gh.pr(pr, "headRefName")["headRefName"]
    children = gh.json("pr", "list", "-R", gh.repo, "--state", "open", "--base", branch, "--json", "number") or []
    return sorted(child["number"] for child in children)


def merge_args(gh, pr, head, log=print):
    """`gh pr merge` arguments; keep the head branch when another open PR is stacked on it."""
    args = ["pr", "merge", str(pr), "-R", gh.repo, "--squash"]
    try:
        children = stacked_children(gh, pr)
    except (RuntimeError, ValueError, KeyError, TypeError) as error:
        log(f"keeping the head branch: stacked PRs could not be checked ({error})")
        children = None
    if children == []:
        args.append("--delete-branch")
    elif children:
        log("keeping the head branch: it is the base of open " + ", ".join(f"#{n}" for n in children))
    return args + ["--match-head-commit", head]


def merge(gh, pr, approved_head, sleep=time.sleep, log=print):
    """Merge exactly the reviewed head once green; raise HeadMoved after updating a stale branch."""
    for _ in range(5):
        view = gh.pr(pr, "state,headRefOid,mergeStateStatus")
        head = view["headRefOid"]
        if view["state"] == "MERGED":
            break
        if view["state"] != "OPEN":
            raise NotMerged(f"PR is {view['state']}")
        if head != approved_head:
            if not base_only_update(gh, pr, approved_head, head):
                raise HeadMoved(head, approved_head)
            log(f"base-only update {approved_head}->{head}: no new review (C2)")
            approved_head = head
        if view["mergeStateStatus"] == "BEHIND":
            gh.run("pr", "update-branch", str(pr), "-R", gh.repo)
            for _ in range(24):
                sleep(5)
                moved = gh.pr(pr, "headRefOid")["headRefOid"]
                if moved != head:
                    log(f"updated {head[:10]} -> {moved[:10]}; checking review requirement")
                    raise HeadMoved(moved, approved_head)
            raise NotMerged("update-branch did not move the head")
        wait_green(gh, pr, head, sleep)
        resolve_fixed_threads(gh, pr, head)
        result = gh.run(*merge_args(gh, pr, head, log), check=False)
        if result.returncode:
            log("merge refused: " + result.stderr.strip()[:200])
            sleep(20)
    view = gh.pr(pr, "state,mergeCommit")
    if view["state"] != "MERGED":
        raise NotMerged("merge did not complete after 5 attempts")
    return view["mergeCommit"]["oid"]


def run(gh, pr, after=None, sleep=time.sleep, now=time.time, log=print):
    if after:
        wait_merged(gh, after, sleep)
    approved = None
    for _ in range(3):
        if approved is None:
            approved = wait_review(gh, pr, sleep, now, log)
            log(f"review CLEAN on {approved[:10]}")
        try:
            return merge(gh, pr, approved, sleep, log)
        except HeadMoved as moved:
            head, approved = moved.head, moved.approved or approved
            if base_only_update(gh, pr, approved, head):
                log(f"base-only update {approved}->{head}: no new review (C2)")
                approved = head
            else:
                approved = None
    raise NotMerged("the branch kept moving: three review rounds without a merge")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("pr", type=int)
    parser.add_argument("--after", type=int)
    parser.add_argument("--repo", default=REPO)
    args = parser.parse_args(argv)
    try:
        sha = run(Gh(args.repo), args.pr, args.after, log=lambda text: print(text, flush=True))
    except (NotMerged, RuntimeError) as reason:
        print(f"RESULT NOT_MERGED {reason}")
        return 1
    print(f"RESULT MERGED {sha}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
