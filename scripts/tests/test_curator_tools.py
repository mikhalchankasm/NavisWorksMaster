"""Unit tests for ported Avox curator scripts under scripts/curator/."""

import hashlib
import json
import subprocess
import sys
import tempfile
import time
import unittest
import zipfile
from pathlib import Path
from unittest import mock

from scripts import check_release_assets
from scripts.curator import cleanup_merged_branches, pr_merge, pre_pr_check, service_pr

HEAD = "f" * 40


class FakeGh(pr_merge.Gh):
    """Answers the gh calls pr_merge.merge makes for one green, CLEAN, unmerged PR."""

    def __init__(self, children):
        super().__init__("o/r")
        self.children, self.calls, self.merge_args = children, [], None

    def run(self, *args, check=True):
        args = list(args)
        self.calls.append(args)
        out = ""
        if args[:2] == ["pr", "view"]:
            out = json.dumps({
                "state": "MERGED" if self.merge_args else "OPEN", "headRefOid": HEAD, "headRefName": "feat/a",
                "mergeStateStatus": "CLEAN", "author": {"login": "curator"}, "mergeCommit": {"oid": "m" * 40},
                "statusCheckRollup": [{"status": "COMPLETED", "conclusion": "SUCCESS"}],
            })
        elif args[:2] == ["pr", "list"]:
            out = json.dumps(self.children)
        elif args[:2] == ["api", "graphql"]:
            out = json.dumps([{"data": {"repository": {"pullRequest": {"reviewThreads": {"nodes": []}}}}}])
        elif args[:2] == ["pr", "merge"]:
            self.merge_args = args
        return subprocess.CompletedProcess(["gh", *args], 0, out, "")


class PrePrCheckTests(unittest.TestCase):
    def test_description_literals_handles_concatenation_and_comments(self):
        src = (
            '// [Description("ignored comment")]\n'
            '[Description("Hello " + "world")]\n'
            'public void Foo([Description(@"Verbatim ""quote""")] string x) {}\n'
        )
        self.assertEqual(
            pre_pr_check._description_literals(src),
            ["Hello world", 'Verbatim "quote"'],
        )

    def test_numstat_parses_tracked_and_untracked(self):
        out = "10\t2\ta.cs\x00-\t-\tbin.dll\x00" + "5\t0\t\x00/dev/null\x00new.cs\x00"
        self.assertEqual(
            pre_pr_check._numstat(out),
            [("a.cs", 12), ("bin.dll", 0), ("new.cs", 5)],
        )

    def test_overlong_changed_lines_flags_2000_char_and_form_feed_allows_120_and_unchanged(self):
        line_120 = ("var a = 1; " * 20)[:120]
        line_2000 = ("var b = 2; " * 200)[:2000]
        old_long = "a" * 250
        form_feed_long = "// " + ("a" * 110) + "\f" + ("b" * 110)
        self.assertEqual(
            pre_pr_check._overlong_changed_lines(
                f"{old_long}\nvar ok = 1;\n",
                f"{old_long}\n{line_120}\n{line_2000}\n{form_feed_long}\n",
            ),
            [(3, 2000), (4, 224)],
        )
        self.assertEqual(
            pre_pr_check._overlong_changed_lines(None, f"{line_120}\n{'b' * 303}\n"),
            [(2, 303)],
        )

    def test_overlong_changed_lines_policy_skips_untouched_legacy_lines_but_flags_edited_ones(self):
        legacy_desc = '[Description("' + ("x" * 260) + '")]'
        edited_desc = '[Description("' + ("y" * 260) + '")]'
        # Editing a nearby short line leaves the untouched grandfathered line unflagged.
        self.assertEqual(
            pre_pr_check._overlong_changed_lines(
                f"{legacy_desc}\nvar before = 1;\n",
                f"{legacy_desc}\nvar after = 2;\n",
            ),
            [],
        )
        # Modifying the grandfathered line itself without wrapping it is flagged.
        self.assertEqual(
            pre_pr_check._overlong_changed_lines(
                f"{legacy_desc}\nvar before = 1;\n",
                f"{edited_desc}\nvar before = 1;\n",
            ),
            [(1, len(edited_desc))],
        )


    def test_new_tool_flag_exempts_guard_files_only_when_the_diff_adds_a_tool(self):
        guard = sorted(pre_pr_check.GUARD_REQUIRED_TOOL_FILES)
        tool_path = "NavisHelper.McpServer/Tools/DemoTools.cs"
        one_tool = "class DemoTools\n{\n    [McpServerTool]\n    public static string A() => \"a\";\n}\n"
        two_tools = one_tool[:-2] + "    [McpServerTool]\n    public static string B() => \"b\";\n}\n"
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as temp:
            root = Path(temp)

            def git(*args):
                subprocess.run(["git", "-c", "user.name=t", "-c", "user.email=t@t", "-c", "core.autocrlf=false", *args],
                               cwd=root, check=True, capture_output=True)

            def write(path, text):
                (root / path).parent.mkdir(parents=True, exist_ok=True)
                (root / path).write_text(text, encoding="utf-8", newline="\n")

            def check(**flags):
                findings = []
                with mock.patch("builtins.print") as printed:
                    pre_pr_check._static_checks(root, base, findings, **flags)
                return findings, printed

            git("init", "-q")
            for path in [tool_path, *guard]:
                write(path, "base\n" if path != tool_path else one_tool)
            git("add", "-A")
            git("commit", "-q", "-m", "base")
            base = subprocess.run(["git", "rev-parse", "HEAD"], cwd=root, check=True, capture_output=True,
                                  text=True).stdout.strip()
            for path in guard:
                write(path, "base\nedited\n")
            too_large = [f"DIFF_TOO_LARGE {len(guard) + 1} files {len(guard) + 2} lines"]

            # Without the flag the guard files are ordinary edits: 13 files is over 10.
            write(tool_path, two_tools)
            self.assertEqual(check()[0], too_large)

            # The stated new tool takes them out of the file count and names them.
            findings, printed = check(new_tool=True)
            self.assertEqual(findings, [])
            printed.assert_any_call("GUARD_EDITS_EXEMPT " + " ".join(guard))

            # The flag without an added [McpServerTool] line (a commented one does not count) fails and exempts nothing.
            write(tool_path, one_tool + "// [McpServerTool]\n")
            findings, _ = check(new_tool=True)
            self.assertEqual(len(findings), 2)
            self.assertTrue(findings[0].startswith("NEW_TOOL_NOT_FOUND --new-tool was given"), findings)
            self.assertEqual(findings[1:], [f"DIFF_TOO_LARGE {len(guard) + 1} files {len(guard) + 1} lines"])

            # Editing an existing attribute line removes one copy and adds one: still no new tool.
            write(tool_path, one_tool.replace("[McpServerTool]", "[McpServerTool] // first"))
            self.assertTrue(check(new_tool=True)[0][0].startswith("NEW_TOOL_NOT_FOUND"))

            # A combined attribute declaration is a tool attribute too.
            write(tool_path, two_tools.replace("[McpServerTool]\n    public static string B()",
                                               "[McpServerTool, Description(\"b\")]\n    public static string B()"))
            self.assertIn("[McpServerTool, Description", (root / tool_path).read_text(encoding="utf-8"))
            self.assertEqual((root / tool_path).read_text(encoding="utf-8").count("[McpServerTool]"), 1)
            self.assertEqual(check(new_tool=True)[0], [])

            # An untracked new tool file counts as adding the attribute.
            write(tool_path, one_tool)
            write("NavisHelper.McpServer/Tools/NewTools.cs", one_tool.replace("DemoTools", "NewTools"))
            findings, _ = check(new_tool=True)
            self.assertEqual(findings, [])

        with mock.patch("sys.stderr"), self.assertRaises(SystemExit):
            pre_pr_check.main(["--worktree", ".", "--new-tool", "--new-code"])

    def test_file_size_limit_covers_changed_files_the_way_git_stores_them(self):
        limit = pre_pr_check.LIMIT
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as temp:
            root = Path(temp)
            (root / "AGENTS.md").write_text("- Files over 80 KB: patches only: `Listed.txt`\n", encoding="utf-8")
            (root / "Tracked.cs").write_bytes(b"a" * (limit + 1))
            (root / "Listed.txt").write_bytes(b"a" * (limit + 1))
            (root / "Crlf.cs").write_bytes(b"a\r\n" * (limit // 3 + 1))
            for name in ("Untracked.cs", "Untouched.cs"):
                (root / name).write_bytes(b"a" * (limit + 2))
            subprocess.run(["git", "init", "-q"], cwd=root, check=True, capture_output=True)
            subprocess.run(["git", "-c", "core.autocrlf=true", "add", "Tracked.cs", "Listed.txt", "Crlf.cs"],
                           cwd=root, check=True, capture_output=True)
            findings = []
            pre_pr_check._check_file_sizes(root, ["Tracked.cs", "Listed.txt", "Crlf.cs", "Deleted.cs", "Untracked.cs"],
                                           findings)
        self.assertEqual(findings, [f"FILE_TOO_LARGE Tracked.cs {limit + 1} bytes, limit {limit}",
                                    f"FILE_TOO_LARGE Untracked.cs {limit + 2} bytes, limit {limit}"])

    def test_run_with_deadline_returns_output_and_stops_at_the_deadline(self):
        code, output = pre_pr_check._run_with_deadline(
            [sys.executable, "-c", "import sys; print('out'); print('err', file=sys.stderr); sys.exit(3)"], ".", 60)
        self.assertEqual(code, 3)
        self.assertIn("out", output)
        self.assertIn("err", output)
        # A grandchild inherits the output handle and outlives the killed command.
        grandchild = "import subprocess, sys, time; subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(8)']); time.sleep(60)"
        started = time.monotonic()
        code, _ = pre_pr_check._run_with_deadline([sys.executable, "-c", grandchild], ".", 1)
        self.assertIsNone(code)
        self.assertLess(time.monotonic() - started, 6, "waited for the grandchild's output handle")


class ServicePrTests(unittest.TestCase):
    def test_rejects_code_file_outside_service_set(self):
        diff = (
            "diff --git a/NavisHelper/Foo.cs b/NavisHelper/Foo.cs\n"
            "index 1111111..2222222 100644\n"
            "--- a/NavisHelper/Foo.cs\n"
            "+++ b/NavisHelper/Foo.cs\n"
            "@@ -1,1 +1,1 @@\n"
            "-var a = 1;\n"
            "+var a = 2;\n"
        )
        with self.assertRaises(service_pr.NotService):
            service_pr.classify(diff)

    def test_classifies_checksums_append(self):
        diff = (
            "diff --git a/docs/releases/v2.27.0.0.md b/docs/releases/v2.27.0.0.md\n"
            "index 1111111..2222222 100644\n"
            "--- a/docs/releases/v2.27.0.0.md\n"
            "+++ b/docs/releases/v2.27.0.0.md\n"
            "@@ -10,1 +10,3 @@\n"
            " end\n"
            "+## Published Checksums\n"
            "+abc *file.zip\n"
        )
        kind, version = service_pr.classify(diff, {"docs/releases/v2.27.0.0.md": 10})
        self.assertEqual((kind, version), ("checksums", "2.27.0.0"))

    def test_rejects_checksums_inserted_before_trailing_context(self):
        diff = (
            "diff --git a/docs/releases/v2.27.0.0.md b/docs/releases/v2.27.0.0.md\n"
            "index 1111111..2222222 100644\n"
            "--- a/docs/releases/v2.27.0.0.md\n"
            "+++ b/docs/releases/v2.27.0.0.md\n"
            "@@ -8,3 +8,5 @@\n"
            " line8\n"
            "+## Published Checksums\n"
            "+abc *file.zip\n"
            " line9\n"
            " line10\n"
        )
        with self.assertRaises(service_pr.NotService):
            service_pr.classify(diff, {"docs/releases/v2.27.0.0.md": 10})


class ReleaseAssetsTests(unittest.TestCase):
    VERSION, COMMIT = "9.8.7.6", "a" * 40

    SERVER = {"NavisHelper.McpServer.exe": b"exe", "NavisHelper.McpServer.dll": b"dll", "runtimes/win/a.dll": b"a"}

    def problems(self, change=None, extra=None, sizes=None, packed=None, entry_point="server/NavisHelper.McpServer.exe"):
        """Problems found in a small consistent release after `change(folder, names)`."""
        names = check_release_assets.asset_names(self.VERSION)
        plugin = {path: path.encode() for path in check_release_assets.PLUGIN_FILES}
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp)
            with zipfile.ZipFile(folder / names["zip"], "w") as archive:
                archive.writestr("manifest.json", json.dumps({"source": {"commit": self.COMMIT, "worktree_clean": True}}))
                server = {"McpServer/" + path: data for path, data in self.SERVER.items()}
                for path, data in {**plugin, **server, **(extra or {})}.items():
                    archive.writestr(path, data)
            with zipfile.ZipFile(folder / names["mcpb"], "w") as extension:
                extension.writestr("manifest.json", json.dumps({"version": "9.8.7+6", "server": {
                    "entry_point": entry_point, "mcp_config": {"command": "${__dirname}/server/NavisHelper.McpServer.exe"}}}))
                for path, data in (self.SERVER if packed is None else packed).items():
                    extension.writestr("server/" + path, data)
            (folder / names["exe"]).write_bytes(b"setup")
            (folder / check_release_assets.RECEIPT).write_text(json.dumps({
                "source_commit": self.COMMIT, "fixture": False,
                "files": {path: hashlib.sha256(data).hexdigest().upper() for path, data in plugin.items()},
            }), encoding="utf-8")
            (folder / check_release_assets.SUMS).write_text(
                check_release_assets.sums_text(folder, self.VERSION), encoding="utf-8")
            if change:
                change(folder, names)
            ranges = sizes or {kind: (0, 1) for kind in names}
            with mock.patch.object(check_release_assets, "SIZE_RANGES", ranges):
                return check_release_assets.check(folder, self.VERSION, self.COMMIT)

    def test_accepts_a_consistent_release_and_names_each_defect(self):
        self.assertEqual(self.problems(), [])
        other_build = {"NavisHelper.bundle/Contents/2026/NavisHelper.dll": b"another build"}

        def break_receipt(folder, names):
            (folder / check_release_assets.RECEIPT).write_text("[]", encoding="utf-8")
            (folder / check_release_assets.SUMS).write_text(
                check_release_assets.sums_text(folder, self.VERSION), encoding="utf-8")

        cases = {
            "missing": self.problems(lambda folder, names: (folder / names["exe"]).unlink()),
            "SHA256SUMS.txt does not match": self.problems(lambda folder, names: (folder / names["exe"]).write_bytes(b"x")),
            "contains debug symbols": self.problems(extra={"NavisHelper.pdb": b"x"}),
            "MiB, expected 1-2": self.problems(sizes={"mcpb": (0, 1), "zip": (0, 1), "exe": (1, 2)}),
            "differs from release-receipt.json": self.problems(extra=other_build),
            "unreadable archive or receipt": self.problems(break_receipt),
        }
        for expected, problems in cases.items():
            self.assertEqual(len(problems), 1, problems)
            self.assertIn(expected, problems[0])

    def test_an_incomplete_or_foreign_extension_is_refused_despite_fresh_sums(self):
        without_exe = {path: data for path, data in self.SERVER.items() if not path.endswith(".exe")}
        cases = {
            "has no server/NavisHelper.McpServer.exe": without_exe,
            "server/NavisHelper.McpServer.dll in": {**self.SERVER, "NavisHelper.McpServer.dll": b"another build"},
            "which is not in McpServer/": {**self.SERVER, "added.dll": b"x"},
        }
        for expected, packed in cases.items():
            self.assertIn(expected, "\n".join(self.problems(packed=packed)))
        renamed = "\n".join(self.problems(entry_point="server/Other.exe"))
        self.assertIn("has no server/Other.exe, the entry point in its manifest", renamed)
        self.assertIn("not its entry point server/Other.exe", renamed)


class PrMergeAndCleanupTests(unittest.TestCase):
    def test_check_state_normalizes_check_runs_and_statuses(self):
        self.assertEqual(pr_merge.check_state({"status": "COMPLETED", "conclusion": "SUCCESS"}), "SUCCESS")
        self.assertEqual(pr_merge.check_state({"status": "COMPLETED", "conclusion": "FAILURE"}), "FAILURE")
        self.assertEqual(pr_merge.check_state({"status": "COMPLETED", "conclusion": "STALE"}), "FAILURE")
        self.assertEqual(pr_merge.check_state({"status": "IN_PROGRESS", "conclusion": None}), "PENDING")
        self.assertEqual(pr_merge.check_state({"__typename": "StatusContext", "state": "SUCCESS"}), "SUCCESS")
        self.assertEqual(pr_merge.check_state({"__typename": "StatusContext", "state": "ERROR"}), "FAILURE")

    def test_wait_review_reads_every_comment_and_thread_page(self):
        codex = {"user": {"login": pr_merge.CODEX}, "body": f"**Reviewed commit:** `{HEAD[:10]}` Didn't find any issues"}
        filler = [{"user": {"login": "someone"}, "body": "note"}] * 100

        def thread_page(count):
            return {"data": {"repository": {"pullRequest": {"reviewThreads": {"nodes": [
                {"isResolved": True, "comments": {"nodes": []}}] * count}}}}}

        class PagedGh(pr_merge.Gh):
            def __init__(self, comment_pages):
                super().__init__("o/r")
                self.comment_pages, self.calls = comment_pages, []

            def run(self, *args, check=True):
                args = list(args)
                self.calls.append(args)
                if args[:2] == ["pr", "view"]:
                    out = {"headRefOid": HEAD}
                elif args[:2] == ["api", "graphql"]:
                    out = [thread_page(100), thread_page(1)]
                else:
                    out = self.comment_pages
                return subprocess.CompletedProcess(["gh", *args], 0, json.dumps(out), "")

        gh = PagedGh([filler, [codex]])
        self.assertEqual(pr_merge.wait_review(gh, 7, sleep=lambda _: None, now=lambda: 0, log=lambda _: None), HEAD)
        self.assertIn(["api", "--paginate", "--slurp", "repos/o/r/issues/7/comments?per_page=100"], gh.calls)
        self.assertEqual(len(gh.review_threads(7, "isResolved")), 101)
        graphql = next(args for args in gh.calls if args[:2] == ["api", "graphql"])
        self.assertIn("--paginate", graphql)
        self.assertIn("after:$endCursor", graphql[-1])
        self.assertIn("pageInfo{hasNextPage endCursor}", graphql[-1])

        # Without the page that holds the verdict the wait runs out instead.
        gh = PagedGh([filler])
        with self.assertRaises(pr_merge.NotMerged):
            pr_merge.wait_review(gh, 7, sleep=lambda _: None, now=lambda: 0, log=lambda _: None)

    def test_merge_keeps_head_branch_that_is_the_base_of_an_open_pr(self):
        for children, deletes in (([{"number": 8}], False), ([], True)):
            gh = FakeGh(children)
            sha = pr_merge.merge(gh, 7, HEAD, sleep=lambda _: None, log=lambda _: None)
            self.assertEqual(sha, "m" * 40)
            self.assertEqual("--delete-branch" in gh.merge_args, deletes, children)
            self.assertIn(["pr", "list", "-R", gh.repo, "--state", "open", "--base", "feat/a",
                           "--json", "number"], gh.calls)

    def test_service_merge_keeps_head_branch_that_is_the_base_of_an_open_pr(self):
        for children, deletes in (('[{"number": 8}]', False), ("[]", True)):
            calls = []

            def fake_run(args, **kwargs):
                calls.append(args)
                if args[1:3] == ["pr", "list"]:
                    out = children
                elif args[1:3] == ["pr", "view"]:
                    out = json.dumps({"headRefOid": HEAD, "mergeStateStatus": "CLEAN", "headRefName": "feat/a",
                                      "statusCheckRollup": [{"__typename": "CheckRun", "status": "COMPLETED",
                                                             "conclusion": "SUCCESS"}],
                                      "mergeCommit": {"oid": "a" * 40}})
                else:
                    out = ""
                return subprocess.CompletedProcess(args, 0, out, "")

            with mock.patch.object(service_pr.subprocess, "run", fake_run), \
                    mock.patch("builtins.print"):
                self.assertEqual(service_pr.merge_service(7, "o/r", HEAD, 0), 0)
            merge_call = next(args for args in calls if args[1:3] == ["pr", "merge"])
            self.assertEqual("--delete-branch" in merge_call, deletes, children)

    def test_keep_reason_protects_default_archive_and_open_pr_branches(self):
        prs = [{"number": 42, "headRefName": "feat/a", "baseRefName": "feat/base"}]
        self.assertEqual(cleanup_merged_branches.keep_reason("main", "main", prs), "default branch")
        self.assertEqual(cleanup_merged_branches.keep_reason("archive/old", "main", prs), "archive branch")
        self.assertEqual(cleanup_merged_branches.keep_reason("feat/a", "main", prs), "head of open #42")
        self.assertEqual(cleanup_merged_branches.keep_reason("feat/base", "main", prs), "base of #42")
        self.assertIsNone(cleanup_merged_branches.keep_reason("feat/merged", "main", prs))

    def test_cleanup_deletes_a_branch_only_under_a_lease(self):
        """#829 (Z09-02): the delete carries the checked head, so a branch that just moved is kept."""
        calls = []

        def run(args, **kwargs):
            calls.append(args)
            return subprocess.CompletedProcess(args, 0, "", "")

        with mock.patch.object(cleanup_merged_branches.subprocess, "run", side_effect=run):
            cleanup_merged_branches.delete_remote_branch("owner/repo", "codex/x", "abc123")

        self.assertEqual(len(calls), 1)
        self.assertEqual(calls[0][:3], ["git", "push", "--quiet"])
        self.assertIn("--force-with-lease=refs/heads/codex/x:abc123", calls[0])
        self.assertEqual(calls[0][-1], ":refs/heads/codex/x")
        source = (Path(__file__).resolve().parents[2] / "scripts" / "curator" / "cleanup_merged_branches.py").read_text(encoding="utf-8")
        self.assertNotIn('"-X", "DELETE"', source)


if __name__ == "__main__":
    unittest.main()
