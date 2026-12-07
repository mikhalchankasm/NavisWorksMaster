"""Curator acceptance test for #827 part C (post-2.31 audit Z07-03).

The ZIP install script used to delete the working NavisHelper.bundle before copying the new one, so a
failed copy left no plugin. Copy-DirectoryFresh now builds the new tree beside the old one and swaps
it in only when the copy finished. The function is taken from tools/package_distribution.ps1 and run
in pwsh against temporary folders; a source file held open without sharing makes the copy fail.
"""

from __future__ import annotations

import os
import re
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
PACKAGER = ROOT / "tools" / "package_distribution.ps1"


def install_functions() -> str:
    text = PACKAGER.read_text(encoding="utf-8-sig")
    script = text[text.index("$installScript = @'") + len("$installScript = @'"):]
    script = script[:script.index("\n'@")]
    names = ("Assert-CopyDestinationSafe", "Copy-DirectoryFresh")
    blocks = []
    for name in names:
        match = re.search(r"^function " + re.escape(name) + r"\b.*?^}\s*$", script, re.S | re.M)
        if not match:
            raise AssertionError(name + " not found in the install script")
        blocks.append(match.group(0))
    return "\n".join(blocks)


@unittest.skipUnless(os.name == "nt" and shutil.which("pwsh"), "needs Windows PowerShell 7")
class InstallBundleSwapTests(unittest.TestCase):
    def setUp(self) -> None:
        self._temp = tempfile.TemporaryDirectory()
        self.dir = Path(self._temp.name)
        self.source = self.dir / "new"
        self.dest = self.dir / "NavisHelper.bundle"
        (self.source / "Contents").mkdir(parents=True)
        (self.source / "PackageContents.xml").write_text("new", encoding="utf-8")
        (self.source / "Contents" / "plugin.dll").write_text("new dll", encoding="utf-8")
        (self.dest / "Contents").mkdir(parents=True)
        (self.dest / "PackageContents.xml").write_text("old", encoding="utf-8")
        (self.dest / "Contents" / "plugin.dll").write_text("old dll", encoding="utf-8")

    def tearDown(self) -> None:
        self._temp.cleanup()

    def run_copy(self) -> subprocess.CompletedProcess:
        # Same preference as the real install script, whose first lines set it.
        script = "$ErrorActionPreference = 'Stop'\n" + install_functions() + "\nCopy-DirectoryFresh $args[0] $args[1]\n"
        path = self.dir / "copy.ps1"
        path.write_text(script, encoding="utf-8")
        return subprocess.run(["pwsh", "-NoProfile", "-NonInteractive", "-File", str(path), str(self.source), str(self.dest)],
                              capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=120)

    def leftovers(self) -> list[str]:
        return sorted(p.name for p in self.dir.iterdir() if p.name.startswith("NavisHelper.bundle") and p.name != "NavisHelper.bundle")

    def test_a_successful_copy_replaces_the_bundle_and_leaves_nothing_beside_it(self) -> None:
        result = self.run_copy()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual((self.dest / "PackageContents.xml").read_text(encoding="utf-8"), "new")
        self.assertEqual((self.dest / "Contents" / "plugin.dll").read_text(encoding="utf-8"), "new dll")
        self.assertEqual(self.leftovers(), [])

    def test_a_failed_copy_keeps_the_working_bundle(self) -> None:
        locked = self.source / "Contents" / "locked.dll"
        locked.write_text("x", encoding="utf-8")
        import msvcrt
        with open(locked, "r+b") as handle:
            msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
            try:
                result = self.run_copy()
            finally:
                handle.seek(0)
                msvcrt.locking(handle.fileno(), msvcrt.LK_UNLCK, 1)
        self.assertNotEqual(result.returncode, 0, "the copy must fail on the locked file")
        self.assertEqual((self.dest / "PackageContents.xml").read_text(encoding="utf-8"), "old")
        self.assertEqual((self.dest / "Contents" / "plugin.dll").read_text(encoding="utf-8"), "old dll")
        self.assertEqual(self.leftovers(), [])


class InstallerMessageTests(unittest.TestCase):
    def test_the_activation_failure_message_says_the_plugin_was_updated(self) -> None:
        text = (ROOT / "installer" / "NavisHelper.iss").read_text(encoding="utf-8-sig")
        english = re.search(r"^english\.McpServerActivationFailed=(.*)$", text, re.M).group(1)
        russian = re.search(r"^russian\.McpServerActivationFailed=(.*)$", text, re.M).group(1)
        self.assertNotIn("previous version keeps working", english)
        self.assertIn("plugin is already updated", english)
        self.assertNotIn("Прежняя версия продолжает работать", russian)
        self.assertIn("Плагин Navisworks уже обновлён", russian)


if __name__ == "__main__":
    unittest.main()
