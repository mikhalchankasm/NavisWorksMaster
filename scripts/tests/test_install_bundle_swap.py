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


def install_script() -> str:
    text = PACKAGER.read_text(encoding="utf-8-sig")
    script = text[text.index("$installScript = @'") + len("$installScript = @'"):]
    return script[:script.index("\n'@")]


def install_functions() -> str:
    script = install_script()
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


@unittest.skipUnless(os.name == "nt" and shutil.which("pwsh"), "needs Windows PowerShell 7")
class ZipInstallRecoveryTests(unittest.TestCase):
    WORKER = Path("Contents/AiWorker/NavisHelper.AiWorker.exe")
    CONFIGURATOR = "NavisHelper.McpConfigurator.exe"

    def setUp(self) -> None:
        folder = tempfile.TemporaryDirectory(prefix="navishelper-zip-fixture-")
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.package = self.root / "package"
        self.roaming = self.root / "Roaming"
        self.local = self.root / "Local"
        self.source_bundle = self.package / "NavisHelper.bundle"
        self.old_bundle = self.roaming / "Autodesk/ApplicationPlugins/NavisHelper.bundle"
        self.old_configurator = self.local / "NavisHelper/McpConfigurator"
        for bundle, value in ((self.source_bundle, "new"), (self.old_bundle, "old")):
            self.write(bundle / "PackageContents.xml", '<Package AppVersion="2.32.0.0"/>')
            self.write(bundle / self.WORKER, value)
            for name in ("NavisHelper.AiWorker.dll", "NavisHelper.AiWorker.deps.json",
                         "NavisHelper.AiWorker.runtimeconfig.json", "Newtonsoft.Json.dll"):
                self.write(bundle / self.WORKER.parent / name, "{}")
            for version in ("2024", "2025", "2026", "2027"):
                for relative in ("NavisHelper.dll", "NavisHelper.Contracts.dll", "ru/NavisHelper.resources.dll"):
                    self.write(bundle / "Contents" / version / relative, value)
        self.write(self.old_configurator / self.CONFIGURATOR, "old")
        self.write(self.package / "McpServer/NavisHelper.McpServer.exe", "unused")

    @staticmethod
    def write(path: Path, contents: str) -> None:
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(contents, encoding="utf-8")

    def run_fixture(self, *args: str, fail_client_configuration: bool = False,
                    missing_activated_server: bool = False, server_recovery_file: str | None = None) -> subprocess.CompletedProcess:
        # The generated entry point can only see temporary install roots. Its system-wide
        # and Autodesk preflights are removed and its native configurator is a fixture.
        script = install_script()
        for name in ("Assert-DotNet10Runtime", "Assert-NoLegacyMachineWideInstall", "Assert-NavisworksClosed"):
            script, count = re.subn(r"^function " + name + r"\b.*?^}", f"function {name} {{}}", script,
                                    flags=re.S | re.M)
            self.assertEqual(1, count, name)
        if fail_client_configuration:
            activate = "& $configurator --install-server $sourceMcpServer --install-root $InstallRoot"
            self.assertEqual(1, script.count(activate))
            script = script.replace(activate,
                r'New-Item -ItemType Directory -Force -Path (Join-Path $InstallRoot "McpServer") | Out-Null'
                '\n    ' + r'Set-Content (Join-Path $InstallRoot "McpServer/NavisHelper.McpServer.exe") "activated"'
                '\n    $global:LASTEXITCODE = 0')
            configure = "& $configurator @configureArgs"
            self.assertEqual(1, script.count(configure))
            script = script.replace(configure, "$global:LASTEXITCODE = 77")
        if missing_activated_server:
            activate = "& $configurator --install-server $sourceMcpServer --install-root $InstallRoot"
            self.assertEqual(1, script.count(activate))
            script = script.replace(activate, "$global:LASTEXITCODE = 0")
        if server_recovery_file is not None:
            self.assertIn(server_recovery_file, ("state.json", "legacy-migration.json"))
            activate = "& $configurator --install-server $sourceMcpServer --install-root $InstallRoot"
            self.assertEqual(1, script.count(activate))
            script = script.replace(activate,
                r'New-Item -ItemType Directory -Force -Path (Join-Path $InstallRoot "versions") | Out-Null'
                '\n    ' + rf'Set-Content (Join-Path $InstallRoot "versions/{server_recovery_file}") "{{}}"'
                '\n    $global:LASTEXITCODE = 12')
        path = self.package / "fixture.ps1"
        self.write(path, script)
        variables = {**os.environ, "APPDATA": str(self.roaming), "LOCALAPPDATA": str(self.local)}
        return subprocess.run(["pwsh", "-NoProfile", "-NonInteractive", "-File", str(path), *args],
                              env=variables, capture_output=True, encoding="utf-8", errors="replace", timeout=60)

    def assert_previous_state(self, result: subprocess.CompletedProcess, error: str) -> None:
        self.assertNotEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertIn(error.casefold(), (result.stdout + result.stderr).casefold())
        for path in (self.old_bundle / self.WORKER, self.old_bundle / "Contents/2024/NavisHelper.dll",
                     self.old_configurator / self.CONFIGURATOR):
            with self.subTest(path=path.name):
                self.assertTrue(path.is_file(), f"Previous file disappeared: {path.name}")
                self.assertTrue(path.read_bytes() == b"old", f"Previous file was replaced: {path.name}")

    def test_missing_worker_keeps_the_previous_bundle(self):
        (self.source_bundle / self.WORKER).unlink()
        self.assert_previous_state(self.run_fixture("-SkipMcp"), "worker")

    def test_missing_configurator_keeps_both_previous_trees(self):
        (self.package / "McpConfigurator").mkdir()
        self.assert_previous_state(self.run_fixture(), "configurator")

    def test_failed_server_activation_keeps_both_previous_trees(self):
        # where.exe has no MCP behavior and rejects --install-server as an invalid switch.
        fixture = self.package / "McpConfigurator" / self.CONFIGURATOR
        fixture.parent.mkdir()
        shutil.copyfile(Path(os.environ["SystemRoot"]) / "System32/where.exe", fixture)
        self.assert_previous_state(self.run_fixture(), "failed")


    def test_missing_worker_dependency_keeps_the_previous_bundle(self):
        (self.source_bundle / self.WORKER.parent / "NavisHelper.AiWorker.dll").unlink()
        self.assert_previous_state(self.run_fixture("-SkipMcp"), "worker")

    def test_client_configuration_failure_keeps_the_activated_version(self):
        self.write(self.package / "McpConfigurator" / self.CONFIGURATOR, "new")

        result = self.run_fixture("-ConfigureMcp", fail_client_configuration=True)

        self.assertNotEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertIn("MCP configurator failed", result.stdout + result.stderr)
        self.assertEqual("new", (self.old_bundle / self.WORKER).read_text(encoding="utf-8"))
        self.assertEqual("new", (self.old_configurator / self.CONFIGURATOR).read_text(encoding="utf-8"))
        self.assertEqual("activated", (self.local / "NavisHelper/McpServer/NavisHelper.McpServer.exe").read_text(encoding="utf-8").strip())

    def test_unverified_activation_without_a_state_change_restores_both_trees(self):
        self.write(self.package / "McpConfigurator" / self.CONFIGURATOR, "new")
        self.assert_previous_state(self.run_fixture(missing_activated_server=True), "active MCP server executable")
        self.assertFalse((self.old_bundle.parent / ".navishelper-zip-install.lock.pending").exists())

    def test_failure_after_server_state_changes_preserves_recovery_and_blocks_retry(self):
        self.assert_uncertain_activation_preserves_recovery("state.json")

    def test_interrupted_legacy_migration_preserves_recovery_and_blocks_retry(self):
        self.assert_uncertain_activation_preserves_recovery("legacy-migration.json")

    def assert_uncertain_activation_preserves_recovery(self, recovery_file: str):
        self.write(self.package / "McpConfigurator" / self.CONFIGURATOR, "new")
        result = self.run_fixture(server_recovery_file=recovery_file)

        self.assertNotEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertIn("Retained backups", result.stdout + result.stderr)
        for tree, file in ((self.old_bundle, self.WORKER), (self.old_configurator, self.CONFIGURATOR)):
            backup, = tree.parent.glob(tree.name + ".old-*")
            self.assertEqual("old", (backup / file).read_text(encoding="utf-8"))
            self.assertEqual("new", (tree / file).read_text(encoding="utf-8"))
        retry = self.run_fixture("-SkipMcp")
        self.assertNotEqual(0, retry.returncode, retry.stdout + retry.stderr)
        self.assertIn("earlier ZIP installation was interrupted", retry.stdout + retry.stderr)

    def test_an_overlapping_zip_install_leaves_the_existing_tree_alone(self):
        lock = self.old_bundle.parent / ".navishelper-zip-install.lock"
        with lock.open("w+b"):
            self.assert_previous_state(self.run_fixture("-SkipMcp"), ".navishelper-zip-install.lock")


class InstallerMessageTests(unittest.TestCase):
    def test_the_activation_failure_message_describes_plugin_rollback(self) -> None:
        text = (ROOT / "installer" / "NavisHelper.iss").read_text(encoding="utf-8-sig")
        english = re.search(r"^english\.McpServerActivationFailed=(.*)$", text, re.M).group(1)
        russian = re.search(r"^russian\.McpServerActivationFailed=(.*)$", text, re.M).group(1)
        self.assertNotIn("previous version keeps working", english)
        self.assertIn("previous plugin state was restored", english)
        self.assertNotIn("Прежняя версия продолжает работать", russian)
        self.assertIn("Прежнее состояние плагина восстановлено", russian)


if __name__ == "__main__":
    unittest.main()
