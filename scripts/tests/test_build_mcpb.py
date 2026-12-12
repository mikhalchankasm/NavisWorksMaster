"""Curator-owned acceptance test for scripts/build_mcpb.py.

Claude Desktop drops servers written into claude_desktop_config.json on restart,
so NavisHelper ships to it as an MCP Bundle (.mcpb): a zip with manifest.json at
the root and the published MCP server under server/. These tests run the script
as a CLI against a fake server directory; no .NET build is needed.
"""

from __future__ import annotations

import json
import re
import subprocess
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

from scripts.package_doc_links import rewrite

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "scripts" / "build_mcpb.py"
EXE = "NavisHelper.McpServer.exe"


def run(*args: str) -> subprocess.CompletedProcess:
    return subprocess.run([sys.executable, str(SCRIPT), *args], capture_output=True,
                          text=True, encoding="utf-8", errors="replace", cwd=ROOT)


class BuildMcpbTests(unittest.TestCase):
    def setUp(self) -> None:
        self._temp = tempfile.TemporaryDirectory()
        self.temp = Path(self._temp.name)
        self.server = self.temp / "server-out"
        (self.server / "runtimes" / "win" / "lib").mkdir(parents=True)
        (self.server / EXE).write_bytes(b"MZ fake exe")
        (self.server / "NavisHelper.McpServer.dll").write_bytes(b"fake dll")
        (self.server / "NavisHelper.McpServer.deps.json").write_text("{}", encoding="utf-8")
        (self.server / "runtimes" / "win" / "lib" / "native.dll").write_bytes(b"native")

    def tearDown(self) -> None:
        self._temp.cleanup()

    def build(self, version: str | None = "2.10.0.0", name: str = "out.mcpb") -> Path:
        self._deps(version if version is not None else self._project_version())
        output = self.temp / name
        args = ["--server-dir", str(self.server), "--output", str(output)]
        if version is not None:
            args += ["--version", version]
        result = run(*args)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        return output

    def manifest(self, bundle: Path) -> dict:
        with zipfile.ZipFile(bundle) as archive:
            return json.loads(archive.read("manifest.json").decode("utf-8"))

    def test_bundle_layout(self) -> None:
        bundle = self.build()
        with zipfile.ZipFile(bundle) as archive:
            names = set(archive.namelist())
            self.assertEqual(archive.read("icon.png"), (ROOT / "NavisHelper/Resources/NavisHelper_32.png").read_bytes())
        self.assertIn("manifest.json", names)
        self.assertIn("icon.png", names)
        for relative in (EXE, "NavisHelper.McpServer.dll", "NavisHelper.McpServer.deps.json",
                         "runtimes/win/lib/native.dll"):
            self.assertIn("server/" + relative, names)
        self.assertTrue(all("\\" not in name for name in names), names)

    def test_staged_readme_links_use_local_docs_or_the_exact_source_commit(self) -> None:
        with tempfile.TemporaryDirectory() as temp:
            tree = Path(temp)
            docs = tree / "docs"
            docs.mkdir()
            readme = docs / "PROJECT_README.md"
            readme.write_text("[guide](docs/MCP_CLIENT_GUIDE.md#scope) [![badge](https://example.org)](LICENSE) [external](https://example.org)", encoding="utf-8")
            guide = docs / "MCP_CLIENT_GUIDE.md"
            example = "~~~\n[x](example.md)\n~~~\n\x60[x](example.md)\x60"
            guide.write_text('[project](../README.md#overview "Project") [docs](../docs/)\n' + example, encoding="utf-8")
            rewrite(tree, "a" * 40)
            result = readme.read_text(encoding="utf-8")
            self.assertIn("[guide](MCP_CLIENT_GUIDE.md#scope)", result)
            self.assertIn("/blob/" + "a" * 40 + "/LICENSE)", result)
            self.assertIn("[external](https://example.org)", result)
            self.assertIn('[project](PROJECT_README.md#overview "Project") [docs](.)', guide.read_text(encoding="utf-8"))
            self.assertIn(example, guide.read_text(encoding="utf-8"))

    def test_manifest_contract(self) -> None:
        manifest = self.manifest(self.build())
        self.assertEqual(manifest["manifest_version"], "0.3")
        self.assertEqual(manifest["name"], "navishelper")
        self.assertEqual(manifest["display_name"], "NavisHelper for Navisworks")
        self.assertEqual(manifest["version"], "2.10.0")
        self.assertTrue(manifest["description"].strip())
        self.assertTrue(manifest["author"]["name"].strip())
        self.assertEqual(manifest["icon"], "icon.png")
        self.assertEqual(manifest["compatibility"]["platforms"], ["win32"])

        server = manifest["server"]
        self.assertEqual(server["type"], "binary")
        self.assertEqual(server["entry_point"], "server/" + EXE)
        config = server["mcp_config"]
        self.assertEqual(config["command"], "${__dirname}/server/" + EXE)
        self.assertEqual(config["args"], [])
        self.assertEqual(config["env"], {
            "NAVISHELPER_MCP_READ_ONLY": "${user_config.read_only}",
            "NAVISHELPER_MCP_TOOLS": "${user_config.tool_profile}",
        })

        user_config = manifest["user_config"]
        self.assertEqual(user_config["read_only"]["type"], "boolean")
        self.assertIs(user_config["read_only"]["default"], False)
        self.assertEqual(user_config["tool_profile"]["type"], "string")
        self.assertEqual(user_config["tool_profile"]["default"], "all")
        for entry in user_config.values():
            self.assertTrue(entry["title"].strip())
            self.assertTrue(entry["description"].strip())

    def test_fourth_version_part_becomes_build_metadata(self) -> None:
        self.assertEqual(self.manifest(self.build("2.10.0.3"))["version"], "2.10.0+3")

    def test_default_version_comes_from_the_server_project(self) -> None:
        project = (ROOT / "NavisHelper.McpServer" / "NavisHelper.McpServer.csproj").read_text(encoding="utf-8")
        major, minor, patch, revision = re.search(r"<Version>(\d+)\.(\d+)\.(\d+)\.(\d+)</Version>", project).groups()
        expected = f"{major}.{minor}.{patch}" + ("" if revision == "0" else "+" + revision)
        self.assertEqual(self.manifest(self.build(version=None))["version"], expected)

    def test_builds_are_byte_identical(self) -> None:
        first = self.build(name="a.mcpb").read_bytes()
        second = self.build(name="b.mcpb").read_bytes()
        self.assertEqual(first, second)

    @staticmethod
    def _project_version() -> str:
        sys.path.insert(0, str(ROOT / "scripts"))
        import build_mcpb
        return build_mcpb.project_version()

    def test_a_deps_file_without_the_server_entry_is_refused(self) -> None:
        output = self.temp / "unknown.mcpb"
        result = run("--server-dir", str(self.server), "--output", str(output), "--version", "2.10.0.0")
        self.assertNotEqual(result.returncode, 0)
        self.assertFalse(output.exists())

    def _deps(self, version: str) -> None:
        targets = {".NETCoreApp,Version=v10.0": {f"NavisHelper.McpServer/{version}": {}}}
        (self.server / "NavisHelper.McpServer.deps.json").write_text(json.dumps({"targets": targets}), encoding="utf-8")

    def test_a_stale_server_folder_is_refused_without_output(self) -> None:
        """#829 (Z09-05): a server built for another version is not stamped with this one."""
        self._deps("2.9.0.0")
        output = self.temp / "stale.mcpb"
        result = run("--server-dir", str(self.server), "--output", str(output), "--version", "2.10.0.0")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("2.9.0.0", result.stdout + result.stderr)
        self.assertFalse(output.exists())

    def test_a_matching_server_folder_is_packaged(self) -> None:
        self.assertEqual(self.manifest(self.build("2.10.0.3"))["version"], "2.10.0+3")

    def test_missing_server_executable_is_refused_without_output(self) -> None:
        (self.server / EXE).unlink()
        output = self.temp / "refused.mcpb"
        result = run("--server-dir", str(self.server), "--output", str(output), "--version", "2.10.0.0")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn(EXE, result.stdout + result.stderr)
        self.assertFalse(output.exists())

    def test_malformed_version_is_refused(self) -> None:
        output = self.temp / "bad.mcpb"
        result = run("--server-dir", str(self.server), "--output", str(output), "--version", "2.10")
        self.assertNotEqual(result.returncode, 0)
        self.assertFalse(output.exists())


if __name__ == "__main__":
    unittest.main()
