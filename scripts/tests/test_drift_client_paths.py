"""Curator acceptance test for #805 item F16: the drift guard reads the effective NavisHelper command.

The guard used to regex the whole file: JSON-escaped Cyrillic paths (the configurator escapes non-ASCII),
YAML paths with a doubled apostrophe and UNC paths were missed, and unrelated fields could match.
"""

from __future__ import annotations

import json
import os
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest import mock

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))

import check_installed_bundle_drift as drift  # noqa: E402

EXE = "NavisHelper.McpServer.exe"


class DriftClientPathTests(unittest.TestCase):
    def setUp(self) -> None:
        self._temp = tempfile.TemporaryDirectory()
        self.dir = Path(self._temp.name)

    def tearDown(self) -> None:
        self._temp.cleanup()

    def test_release_zip_compares_both_trees_and_uses_published_client_hash(self) -> None:
        bundle, server = self.dir / "NavisHelper.bundle", self.dir / "McpServer"
        archive = self.dir / "release.zip"
        names = [bundle / "PackageContents.xml", server / EXE, server / drift.SERVER_DLL]
        names.extend(bundle / "Contents" / year / drift.PLUGIN_DLL for year in drift.VERSIONS)
        with zipfile.ZipFile(archive, "w") as out:
            for path in names:
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(b"released")
                out.write(path, path.relative_to(self.dir).as_posix())
        digest = drift.sha(archive)
        with mock.patch.object(drift, "check_client_configs", return_value=False) as clients:
            self.assertEqual(1, drift.check_release(archive, "0" * 64, bundle, server))
            clients.assert_not_called()
            self.assertEqual(0, drift.check_release(archive, digest.upper(), bundle, server))
            trusted = drift.tree_sha(server)
            clients.assert_called_once_with(None, trusted)
            clients.return_value = True
            self.assertEqual(1, drift.check_release(archive, digest, bundle, server))
            clients.return_value = False
            for changed in [server / EXE, names[-1], bundle / "unexpected"]:
                changed.write_bytes(b"changed")
                self.assertEqual(1, drift.check_release(archive, digest, bundle, server))
                clients.assert_called_with(None, trusted)
                changed.unlink()
                if changed in names:
                    self.assertEqual(1, drift.check_release(archive, digest, bundle, server))
                    changed.write_bytes(b"released")
            with zipfile.ZipFile(archive, "a") as out:
                out.writestr("mcpserver/" + EXE, b"duplicate")
            self.assertEqual(1, drift.check_release(archive, drift.sha(archive), bundle, server))

    def _folders(self, name: str, text: str) -> list[str]:
        path = self.dir / name
        path.write_text(text, encoding="utf-8")
        return [str(folder) for folder in drift.configured_server_folders(path)]

    def test_json_escaped_cyrillic_path(self) -> None:
        server = "C:\\Users\\Иван\\AppData\\Local\\NavisHelper\\McpServer\\" + EXE
        text = json.dumps({"mcpServers": {"navishelper": {"command": server}}}, ensure_ascii=True)
        self.assertEqual(["C:\\Users\\Иван\\AppData\\Local\\NavisHelper\\McpServer"], self._folders("settings.json", text))

    def test_yaml_path_with_an_apostrophe(self) -> None:
        text = ("- id: mcp\n  config:\n    servers:\n      navishelper:\n        transport: stdio\n"
                "        command: 'C:\\Users\\O''Neil\\NavisHelper\\McpServer\\" + EXE + "'\n")
        self.assertEqual(["C:\\Users\\O'Neil\\NavisHelper\\McpServer"], self._folders("cordis.patch.yml", text))

    def test_unc_path(self) -> None:
        server = "\\\\server\\share\\NavisHelper\\McpServer\\" + EXE
        text = json.dumps({"mcpServers": {"navishelper": {"command": server}}})
        self.assertEqual(["\\\\server\\share\\NavisHelper\\McpServer"], self._folders("mcp.json", text))

    def test_a_commented_qwen_config_is_still_read(self) -> None:
        """#829 (Z09-03): Qwen Code accepts comments in settings.json; the guard must not call it unconfigured."""
        text = ('{\n  // user note with a "quote"\n  "mcpServers": {\n    /* block */ "navishelper": {\n'
                '      "command": "C:\\\\NH\\\\McpServer\\\\' + EXE + '", // trailing\n'
                '      "args": ["--note=http://not-a-comment"]\n    }\n  }\n}\n')
        path = self.dir / "settings.json"
        path.write_text(text, encoding="utf-8")
        self.assertEqual(["C:\\NH\\McpServer"], [str(f) for f in drift.configured_server_folders(path, "qwen")])
        # A strict JSON client would reject the same file, so it is not reported as configured.
        self.assertEqual([], [str(f) for f in drift.configured_server_folders(path, "cursor")])

    def test_unrelated_fields_and_servers_are_ignored(self) -> None:
        text = json.dumps({
            "notes": "C:\\old\\" + EXE,
            "mcpServers": {
                "other": {"command": "D:\\elsewhere\\" + EXE},
                "navishelper": {"command": "C:\\NH\\McpServer\\" + EXE},
            },
        })
        self.assertEqual(["C:\\NH\\McpServer"], self._folders("settings.json", text))

    def test_dotnet_dll_launch_is_still_found(self) -> None:
        text = json.dumps({"mcpServers": {"navishelper": {"command": "dotnet", "args": ["C:\\NH\\McpServer\\NavisHelper.McpServer.dll"]}}})
        self.assertEqual(["C:\\NH\\McpServer"], self._folders("settings.json", text))


    # Pass-1 review of #805.
    def test_dotnet_exec_launch_is_found(self) -> None:
        text = json.dumps({"mcpServers": {"navishelper": {"command": "dotnet", "args": ["exec", "C:\\NH\\McpServer\\NavisHelper.McpServer.dll"]}}})
        self.assertEqual(["C:\\NH\\McpServer"], self._folders("settings.json", text))

    def test_a_null_mcp_key_does_not_hide_mcp_servers(self) -> None:
        text = json.dumps({"mcp": None, "mcpServers": {"navishelper": {"command": "C:\\NH\\McpServer\\" + EXE}}})
        self.assertEqual(["C:\\NH\\McpServer"], self._folders("settings.json", text))

    def test_posix_absolute_path_is_found(self) -> None:
        text = json.dumps({"mcpServers": {"navishelper": {"command": "/opt/nh srv/McpServer/" + EXE}}})
        self.assertEqual(1, len(self._folders("mcp.json", text)))


    # #814: read only the key each client uses, and skip dotnet exec options.
    def test_zcode_reads_only_its_servers_key(self) -> None:
        text = json.dumps({"mcp": {"navishelper": {"command": "C:\\Old\\McpServer\\" + EXE},
                                   "servers": {"navishelper": {"command": "C:\\NH\\McpServer\\" + EXE}}}})
        path = self.dir / "config.json"
        path.write_text(text, encoding="utf-8")
        self.assertEqual(["C:\\NH\\McpServer"], [str(f) for f in drift.configured_server_folders(path, "zcode")])

    def test_dotnet_exec_options_are_skipped(self) -> None:
        text = json.dumps({"mcpServers": {"navishelper": {"command": "dotnet", "args": [
            "exec", "--runtimeconfig", "C:\\NH\\McpServer\\x.runtimeconfig.json", "--depsfile", "C:\\NH\\McpServer\\x.deps.json",
            "C:\\NH\\McpServer\\NavisHelper.McpServer.dll"]}}})
        self.assertEqual(["C:\\NH\\McpServer"], self._folders("settings.json", text))


    def test_opencode_uses_override_then_standard_configs_then_legacy(self) -> None:
        profile = self.dir / "UserProfile"
        appdata = self.dir / "AppData"
        standard = profile / ".config/opencode/opencode.json"
        jsonc = standard.with_suffix(".jsonc")
        legacy = appdata / "OpenCode/opencode.json"
        custom = self.dir / "custom/opencode.jsonc"
        roots = {"APPDATA": str(appdata), "USERPROFILE": str(profile)}

        for path in (legacy, jsonc, standard, custom):
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text("{}", encoding="utf-8")

        def selected(override: str) -> Path | None:
            values = {**roots, "OPENCODE_CONFIG": override}
            with mock.patch.object(drift, "CLIENT_ROOTS", values), mock.patch.dict(os.environ, values):
                return dict(drift.client_config_paths())["opencode"]

        self.assertEqual(custom, selected(str(custom)))
        self.assertEqual(standard, selected(""))
        standard.unlink()
        self.assertEqual(jsonc, selected("  "))
        jsonc.unlink()
        self.assertEqual(legacy, selected(""))

    def test_opencode_reports_the_effective_native_v2_server(self) -> None:
        legacy = {"type": "local", "command": [r"C:\legacy\McpServer" + "\\" + EXE], "enabled": True}
        native = {"type": "local", "command": [r"C:\native\McpServer" + "\\" + EXE], "disabled": False}
        document = {"mcp": {"navishelper": legacy, "servers": {"navishelper": native}}}

        def effective_paths(name: str) -> list[str]:
            path = self.dir / name
            encoded = json.dumps(document, indent=2)
            if name.endswith(".jsonc"):
                encoded = "// User comment.\n" + encoded[:-1] + ",\n}"
            path.write_text(encoded, encoding="utf-8")
            return [str(folder) for folder in drift.configured_server_folders(path, "opencode")]

        for name in ("opencode.json", "opencode.jsonc", "custom.toml"):
            with self.subTest(name=name):
                self.assertEqual([r"C:\native\McpServer"], effective_paths(name))

        # A disabled native entry still takes precedence over the legacy duplicate.
        native["disabled"] = True
        self.assertEqual([], effective_paths("opencode.json"))

        # A server named "type" is a valid sibling in the native container.
        native["disabled"] = False
        native["enabled"] = False
        document["mcp"]["servers"]["type"] = {"type": "remote", "url": "https://example.com/mcp"}
        self.assertEqual([r"C:\native\McpServer"], effective_paths("opencode.json"))

        # A decoded native binding shadows V1 even if its endpoint cannot be started.
        native["command"] = []
        self.assertEqual([], effective_paths("opencode.json"))
        document["mcp"]["servers"]["navishelper"] = {"type": "remote", "url": ""}
        self.assertEqual([], effective_paths("opencode.json"))
        # A native record that fails schema decoding cannot shadow a valid legacy binding.
        document["mcp"]["servers"]["navishelper"] = None
        legacy["disabled"] = True
        self.assertEqual([r"C:\legacy\McpServer"], effective_paths("opencode.json"))

        # A native neighbor does not hide an existing V1 NavisHelper binding.
        document["mcp"]["servers"] = {"other": native}
        self.assertEqual([r"C:\legacy\McpServer"], effective_paths("opencode.json"))

        malformed = self.dir / "invalid.jsonc"
        text = json.dumps(document)
        malformed.write_text(text[:-1] + ', "invalid": {,}}', encoding="utf-8")
        self.assertEqual([], drift.configured_server_folders(malformed, "opencode"))


if __name__ == "__main__":
    unittest.main()
