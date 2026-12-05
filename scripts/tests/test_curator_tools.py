"""Unit tests for ported Avox curator scripts under scripts/curator/."""

import unittest

from scripts.curator import cleanup_merged_branches, pr_merge, pre_pr_check, service_pr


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


class PrMergeAndCleanupTests(unittest.TestCase):
    def test_check_state_normalizes_check_runs_and_statuses(self):
        self.assertEqual(pr_merge.check_state({"status": "COMPLETED", "conclusion": "SUCCESS"}), "SUCCESS")
        self.assertEqual(pr_merge.check_state({"status": "COMPLETED", "conclusion": "FAILURE"}), "FAILURE")
        self.assertEqual(pr_merge.check_state({"status": "COMPLETED", "conclusion": "STALE"}), "FAILURE")
        self.assertEqual(pr_merge.check_state({"status": "IN_PROGRESS", "conclusion": None}), "PENDING")
        self.assertEqual(pr_merge.check_state({"__typename": "StatusContext", "state": "SUCCESS"}), "SUCCESS")
        self.assertEqual(pr_merge.check_state({"__typename": "StatusContext", "state": "ERROR"}), "FAILURE")

    def test_keep_reason_protects_default_archive_and_open_pr_branches(self):
        prs = [{"number": 42, "headRefName": "feat/a", "baseRefName": "feat/base"}]
        self.assertEqual(cleanup_merged_branches.keep_reason("main", "main", prs), "default branch")
        self.assertEqual(cleanup_merged_branches.keep_reason("archive/old", "main", prs), "archive branch")
        self.assertEqual(cleanup_merged_branches.keep_reason("feat/a", "main", prs), "head of open #42")
        self.assertEqual(cleanup_merged_branches.keep_reason("feat/base", "main", prs), "base of #42")
        self.assertIsNone(cleanup_merged_branches.keep_reason("feat/merged", "main", prs))


if __name__ == "__main__":
    unittest.main()
