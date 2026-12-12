#!/usr/bin/env python3
"""Is the plugin Navisworks will load the plugin this checkout just built?

Run this before a live (L3) window. Nothing else in the repository compares the copy a
module *loads* against the copy that was *built*, and every instrument in the chain
reports success independently: the build succeeds, `install_local_bundle.ps1` succeeds,
and the host handshake reports a healthy plugin -- while Navisworks holds an older DLL.

Measured on 2026-09-20: the installed copy was 1588736 bytes while the branch build was
1590272, two C# changes apart. The only thing that caught it was a person reading
`pluginAssemblyLength` out of `host_status` and deciding to reinstall. Had nobody looked,
a whole measurement window would have produced numbers, and an error-message
verification, against a binary that was not the one under review.

There are three copies and therefore two links, and the guard names the one that broke:

    NavisHelper/bin/x64/Release<version>/            what the build produced
        -> the build copies it into
    NavisHelper.bundle/Contents/<version>/           the bundle in the checkout
        -> tools/install_local_bundle.ps1 copies it into
    %APPDATA%/Autodesk/ApplicationPlugins/...        what Navisworks loads

`PackageContents.xml` at the bundle root is compared too. It selects each Navisworks
series and its `ModuleName`, so an install can point away from the intended plugin while
every file under `Contents/` matches.

**Silence is not success.** Only nine files in the bundle are tracked by git -- the
`.dll.config` per version, the icon notes and the manifest -- because the DLLs are
gitignored. So on a clean checkout, or after the build outputs are cleaned, a naive
traversal compares two static config files, finds them equal, and reports no drift while
having verified nothing at all. A version therefore counts as verified only when the
plugin DLL was compared on *both* links, and a run that verified no version at all exits
non-zero saying so.

A differing hash does not always mean differing code: a rebuild of unchanged sources can
produce a new assembly MVID, which is exactly what `NavisHelper.Contracts.dll` does here.
That is reported as drift anyway, and deliberately. The question this guard answers is
not "did the code change" but "will the host load what I just built", and for that the
answer and the remedy are the same either way -- reinstall.

Not wired into CI. A GitHub runner has no installed bundle, so there this would either
always skip or always fail, and a check that cannot fail is not a check.

The MCP server is installed separately under `%LOCALAPPDATA%\\NavisHelper`, so this guard
also inventories every `McpServer` and `McpServer-<version>` install there. Each installed
server folder is compared by whole-tree SHA-256 with the checkout's
`NavisHelper.McpServer/bin/Release/net10.0` build. The hash includes each file's
case-preserving relative path and content hash, sorted ordinally; empty directories
do not contribute, and reparse points within the tree are rejected. Versions remain
useful inventory, but are not evidence of equality: code can change while `AppVersion`
does not. If the checkout server is not built, no server can be verified and the run
refuses to approve the install just as it does when no plugin version was built.

The inventory still cannot say which server a client runs. For each of the nine clients
`NavisHelper.McpConfigurator` writes -- Claude Desktop, Codex, Cursor, OpenCode, Kimi Code,
ZCode, Antigravity, Qwen Code and DeepSeek Harness -- the guard names the configured server folder and whether it holds the
checkout's build. Claude Desktop instead uses its installed NavisHelper .mcpb extension
servers when any exist under `%APPDATA%/Claude/Claude Extensions`: each is verified,
and drift in any one wins. Its config paths are then notes because Desktop rewrites
that file. Only child names containing `navishelper` (case-insensitive) are inspected,
and one without its server executable or DLL is `missing`;
other extension folders and all extension manifests and configs are never read.
Without an extension, Claude Desktop keeps the config-based verdict:

    matches         the folder's whole tree hashes to the checkout build
    differs         it exists and hashes to something else
    missing         the folder or its DLL is not there
    not configured  the config file exists but names no NavisHelper server
    no config       the client has no config file

Claude Code keeps its servers in its own settings and is not checked. A client that is
already running keeps the server process it started, so this describes the next start;
only `mcp_health_check` reports the version answering right now.

Measured on 2026-09-24: a fresh server had been installed into `McpServer-2.10.0.0` and
every client still ran an older one -- Claude Desktop's config pointed at
`McpServer-d28e8b7`, Codex's at `McpServer` (2.9). `McpConfigurator --detect` printed the
*proposed* path, not the configured one, so nothing in the repository showed it.

A client config also carries every other server that client uses, with their addresses
and their secrets. These files are therefore never parsed and never echoed: the only
thing read out of one is a path ending in `NavisHelper.McpServer.exe` or `.dll`, and the
only thing printed is that path's folder.

It is also the one `scripts/check_*.py` that is not a function of the repository. The
others answer "is the code consistent with itself" and hold on any machine; this one
answers "is this machine's install current", and a build alone makes it fail -- correctly,
because a build is exactly what leaves the install behind. So it does not belong in a
`for g in scripts/check_*.py` sweep before a commit. Run it before a live window.

Usage:
    python scripts/check_installed_bundle_drift.py [bundle_root]

`bundle_root` defaults to the per-user install. Point it at a machine-wide leftover --
`C:/ProgramData/Autodesk/ApplicationPlugins/NavisHelper.bundle` or
`C:/Program Files/NavisHelper` -- to check one that BUILD_BUNDLE_RULES.md says should not
exist in the first place.

Exit codes: 0 only when at least one version was verified end to end and nothing drifted.
1 on drift -- of the bundle, of an installed server, or of a client config -- and equally
on having verified nothing.
"""

from __future__ import annotations

import argparse
import hashlib
import io
import json
import os
import re
import stat
import sys
import tomllib
import zipfile
import zlib
from datetime import datetime, timezone
from pathlib import Path, PurePosixPath, PureWindowsPath
from xml.etree import ElementTree


ROOT = Path(__file__).resolve().parents[1]
REPO_BUNDLE = ROOT / "NavisHelper.bundle"
SERVER_ROOT = (Path(os.environ["LOCALAPPDATA"]) / "NavisHelper"
               if os.environ.get("LOCALAPPDATA") else Path())
VERSIONS = ("2024", "2025", "2026", "2027")
PLUGIN_DLL = "NavisHelper.dll"
REINSTALL = "powershell -ExecutionPolicy Bypass -File tools\\install_local_bundle.ps1"
INSTALL_SERVER = "powershell -ExecutionPolicy Bypass -File tools\\install_local_mcp_server.ps1"
BUILD_SERVER = "dotnet build NavisHelper.McpServer/NavisHelper.McpServer.csproj -c Release"
SERVER_DLL = "NavisHelper.McpServer.dll"
SERVER_EXE = "NavisHelper.McpServer.exe"
CONFIGURATOR_EXE = "NavisHelper.McpConfigurator.exe"

# The nine clients McpConfigurator writes, with the config file each one reads. The
# configurator's adapter list is the authority for both; Claude Code is deliberately
# absent because its servers live in its own settings rather than in one of these files.
CLIENT_CONFIG_LAYOUT = (
    ("claude-desktop", "APPDATA", "Claude/claude_desktop_config.json"),
    ("codex", "USERPROFILE", ".codex/config.toml"),
    ("cursor", "USERPROFILE", ".cursor/mcp.json"),
    ("opencode", "APPDATA", "OpenCode/opencode.json"),
    ("kimi", "USERPROFILE", ".kimi-code/mcp.json"),
    ("zcode", "USERPROFILE", ".zcode/cli/config.json"),
    ("antigravity", "USERPROFILE", ".gemini/config/mcp_config.json"),
    ("qwen", "USERPROFILE", ".qwen/settings.json"),
    ("deepseek", "USERPROFILE", ".dsh/profiles/desktop/cordis.patch.yml"),
)

# Taken from the environment rather than resolved once, so the self-test can point the
# whole client section at a fixture tree.
CLIENT_ROOTS = {name: os.environ.get(name, "") for name in ("APPDATA", "USERPROFILE")}

# A drive-letter path or a POSIX absolute path, as JSON and TOML both quote one, up to
# the server it names. It may run through spaces -- `C:\Users\Jane Doe\...` and
# `/tmp/srv/...` alike -- but never through a quote or a line end, so it cannot leave
# the string that holds it and swallow a neighbouring one. Matched instead of parsed:
# parsing would put every other server in the file -- and whatever credentials sit
# beside it -- within reach of this report.
SERVER_PATH_RE = re.compile(
    r"(?:[A-Za-z]:[\\/]|/)[^\"'\r\n]*?NavisHelper\.McpServer\.(?:exe|dll)")


def default_bundle_root() -> Path:
    appdata = os.environ.get("APPDATA")
    if not appdata:
        # POSIX, or a stripped environment. Say so rather than inventing a path.
        return Path()
    return Path(appdata) / "Autodesk" / "ApplicationPlugins" / "NavisHelper.bundle"


def sha(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def tree_files(folder: Path) -> dict[str, str]:
    """The root may be the active McpServer junction. Entries below it must be plain."""
    files: list[str] = []

    def collect(directory: Path) -> None:
        for entry in directory.iterdir():
            attributes = entry.lstat()
            if (stat.S_ISLNK(attributes.st_mode) or
                    getattr(attributes, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT):
                raise OSError(f"Reparse points are not supported in an MCP server tree: {entry}")
            if stat.S_ISDIR(attributes.st_mode):
                collect(entry)
            else:
                files.append(entry.relative_to(folder).as_posix())

    collect(folder)
    return {name: sha(folder / name) for name in files}


def tree_sha(folder: Path) -> str:
    return files_digest(tree_files(folder))


def files_digest(files: dict[str, str]) -> str:
    digest = hashlib.sha256()
    # Ordinal by UTF-16 code unit, as C# StringComparer.Ordinal sorts; plain sorted()
    # orders by code point and puts U+E000..U+FFFF before non-BMP characters.
    for relative in sorted(files, key=lambda path: path.encode("utf-16-be", "surrogatepass")):
        digest.update((relative + "\0" + files[relative] + "\n").encode("utf-8"))
    return digest.hexdigest()


def describe(path: Path) -> str:
    stat = path.stat()
    written = datetime.fromtimestamp(stat.st_mtime, timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    return "%s  %8d  %s" % (sha(path)[:12], stat.st_size, written)


def expected_server_version() -> str | None:
    """Read the server version shared by the checkout's bundle manifest."""
    try:
        return ElementTree.parse(REPO_BUNDLE / "PackageContents.xml").getroot().attrib["AppVersion"]
    except (KeyError, OSError, ElementTree.ParseError):
        return None


def installed_server_versions(folder: Path) -> list[str]:
    """Return package versions recorded in one server's .deps.json."""
    deps = folder / "NavisHelper.McpServer.deps.json"
    try:
        with deps.open("r", encoding="utf-8") as handle:
            targets = json.load(handle)["targets"]
    except (KeyError, OSError, TypeError, UnicodeError, json.JSONDecodeError):
        return []

    prefix = "NavisHelper.McpServer/"
    versions: set[str] = set()
    if isinstance(targets, dict):
        dictionaries = [targets]
        dictionaries.extend(value for value in targets.values() if isinstance(value, dict))
        for entries in dictionaries:
            for key in entries:
                if isinstance(key, str) and key.startswith(prefix):
                    versions.add(key[len(prefix):])
    return sorted(versions)


def checkout_server_dll() -> Path:
    """The server build this checkout produced; its parent tree hash is the reference for both
    the installed servers and the server each client is configured to run."""
    return ROOT / "NavisHelper.McpServer" / "bin" / "Release" / "net10.0" / SERVER_DLL


def check_server_installs() -> tuple[bool, Path | None]:
    """Inventory local MCP servers and verify at least one by whole-tree hash.

    Returns whether the inventory drifted, and the installed folder that matches the
    checkout build -- the one a client should be pointed at, when there is one.
    """
    expected = expected_server_version()
    checkout_dll = checkout_server_dll()
    folders: list[Path] = []
    if SERVER_ROOT and str(SERVER_ROOT) != "." and SERVER_ROOT.is_dir():
        folders = sorted(
            (path for path in SERVER_ROOT.iterdir()
             if path.is_dir() and (path.name == "McpServer" or path.name.startswith("McpServer-"))),
            key=lambda path: path.name.lower())

    installs = [(folder, installed_server_versions(folder)) for folder in folders]
    if installs:
        print("installed MCP servers:")
        for folder, versions in installs:
            shown = ", ".join(versions) if versions else "version unreadable"
            print(f"  {folder.name}: {shown}")
    else:
        print(f"installed MCP servers: none under {SERVER_ROOT}")

    if not expected:
        print("note: checkout MCP server version is unreadable from PackageContents.xml;")
        print("      installed versions are inventory only; hash verification continues.")

    if not checkout_dll.is_file():
        print()
        print("MCP SERVER NOTHING VERIFIED, which is not the same as no drift.")
        print(f"Checkout server DLL is absent: {checkout_dll}")
        print("Build the server, install it, point the MCP client at that install, and")
        print("restart the client:")
        print(f"  {BUILD_SERVER}")
        print(f"  {INSTALL_SERVER}")
        return True, None

    checkout_hash = tree_sha(checkout_dll.parent)
    matching = []
    stale = []
    for folder, versions in installs:
        installed_dll = folder / SERVER_DLL
        if installed_dll.is_file() and tree_sha(folder) == checkout_hash:
            matching.append((folder, versions))
        else:
            stale.append((folder, versions, installed_dll.is_file()))

    if not matching:
        print()
        print("MCP SERVER DRIFT: no installed server matches the checkout build by SHA-256.")
        for folder, versions, has_dll in stale:
            shown = ", ".join(versions) if versions else "version unreadable"
            if expected and expected in versions:
                detail = "version matches, code differs" if has_dll else "version matches, DLL missing"
            else:
                detail = "code differs" if has_dll else "DLL missing"
            print(f"  {folder.name}: {shown} ({detail})")
        print(f"  {INSTALL_SERVER}")
        print("  Then point the MCP client at that install and restart the client.")
        return True, None

    if stale:
        descriptions = []
        for folder, versions, has_dll in stale:
            shown = ", ".join(versions) if versions else "version unreadable"
            detail = "code differs" if has_dll else "DLL missing"
            descriptions.append(f"{folder.name} ({shown}; {detail})")
        print("note: stale MCP server installs beside the hash-matched install: "
              f"{', '.join(descriptions)}")
    names = ", ".join(folder.name for folder, _ in matching)
    print(f"MCP server verified by SHA-256: {names}.")
    return False, matching[0][0]


def client_config_paths() -> list[tuple[str, Path | None]]:
    """Each client's config file, in the order the configurator lists its adapters.

    `None` where the environment does not carry the root the file lives under, which is
    a machine this guard cannot read rather than a client with no config.
    """
    paths = []
    for client, root_name, relative in CLIENT_CONFIG_LAYOUT:
        root = CLIENT_ROOTS.get(root_name, "")
        path = Path(root) / relative if root else None
        if client == "opencode":
            override = os.environ.get("OPENCODE_CONFIG", "")
            profile = CLIENT_ROOTS.get("USERPROFILE", "")
            standard = Path(profile) / ".config/opencode/opencode.json" if profile else None
            candidates = [candidate for candidate in
                          (standard, standard.with_suffix(".jsonc") if standard else None, path) if candidate is not None]
            path = (Path(override) if override.strip() else
                    next((candidate for candidate in candidates if candidate.is_file()), standard or path))
        paths.append((client, path))
    return paths


def _yaml_scalar(value: str) -> str:
    value = value.strip()
    if value.startswith('"'):
        scalar, end = json.JSONDecoder().raw_decode(value)
    elif value.startswith("'"):
        match = re.match(r"'((?:[^']|'')*)'", value)
        if match is None:
            raise ValueError("Unclosed YAML scalar")
        scalar, end = match[1].replace("''", "'"), match.end()
    else:
        return re.split(r"\s+#", value, maxsplit=1)[0].rstrip()
    if value[end:].strip() and not value[end:].lstrip().startswith("#"):
        raise ValueError("Unsupported YAML scalar")
    return scalar


def _deepseek_server(text: str) -> dict:
    """Read the supported block layout without loading unrelated patch entries."""
    items = re.split(r"(?m)^(?=- )", text)
    for item in items:
        lines = [line for line in item.splitlines() if line.strip() and not line.lstrip().startswith("#")]
        if not any(re.match(r"^(?:- |  )id:\s*", line) and
                   _yaml_scalar(line.split(":", 1)[1]) == "mcp" for line in lines):
            continue
        stack = []
        server = {}
        for line in lines:
            indent = len(line) - len(line.lstrip(" "))
            body = line.strip()
            while stack and (stack[-1][0] > indent or
                             (stack[-1][0] == indent and not (stack[-1][1] == "args" and body.startswith("- ")))):
                stack.pop()
            parent = [key for _, key in stack]
            if parent == ["config", "servers", "navishelper", "args"] and body.startswith("- "):
                server.setdefault("args", []).append(_yaml_scalar(body[2:]))
                continue
            key, separator, value = body.partition(":")
            if not separator:
                continue
            if parent == ["config", "servers", "navishelper"] and key in ("command", "args"):
                if key == "command":
                    server[key] = _yaml_scalar(value)
                elif value.strip().startswith("["):
                    # Preserve quoted commas while reading dotnet exec options and the DLL path.
                    remaining = value.strip()[1:]
                    server[key] = []
                    while remaining:
                        token = re.match(r'''\s*("(?:[^"\\]|\\.)*"|'(?:[^']|'')*'|[^,\]]+)''', remaining)
                        if not token:
                            break
                        server[key].append(_yaml_scalar(token[1]))
                        remaining = remaining[token.end():].lstrip()
                        if not remaining.startswith(","):
                            break
                        remaining = remaining[1:]
            if not value.strip() or value.lstrip().startswith("#"):
                stack.append((indent, key))
        return server
    return {}


def strip_json_comments(text: str) -> str:
    """JSON with // and /* */ comments, as Qwen Code reads settings.json (#829), made plain JSON.

    Comments inside strings are kept; a comment becomes spaces and newlines so offsets stay put.
    """
    out: list[str] = []
    index, length = 0, len(text)
    in_string = False
    while index < length:
        char = text[index]
        if in_string:
            out.append(char)
            if char == "\\" and index + 1 < length:
                out.append(text[index + 1])
                index += 2
                continue
            if char == '"':
                in_string = False
            index += 1
            continue
        if char == '"':
            in_string = True
            out.append(char)
            index += 1
            continue
        if text.startswith("//", index):
            end = text.find("\n", index)
            end = length if end < 0 else end
            out.append(" " * (end - index))
            index = end
            continue
        if text.startswith("/*", index):
            end = text.find("*/", index + 2)
            end = length if end < 0 else end + 2
            out.append("".join(c if c == "\n" else " " for c in text[index:end]))
            index = end
            continue
        out.append(char)
        index += 1
    return "".join(out)


def configured_server_folders(config: Path, client: str | None = None) -> list[Path]:
    """Read only the NavisHelper launch binding; never emit configuration text."""
    try:
        text = config.read_text(encoding="utf-8-sig")
        if config.suffix.lower() in (".yml", ".yaml"):
            server = _deepseek_server(text)
        elif client != "opencode" and config.suffix.lower() == ".toml":
            server = tomllib.loads(text).get("mcp_servers", {}).get("navishelper", {})
        else:
            # OpenCode and Qwen Code accept JSONC even when their file extension is .json.
            accepts_comments = client in ("qwen", "opencode") or config.suffix.lower() == ".jsonc"
            if accepts_comments:
                text = strip_json_comments(text)
                # Consume complete strings so commas inside values remain untouched.
                def strip_trailing_comma(match: re.Match[str]) -> str:
                    if match[1] is not None:
                        return match[1]
                    previous = match.start() - 1
                    while previous >= 0 and text[previous].isspace():
                        previous -= 1
                    return match[2] if previous >= 0 and text[previous] not in "{[," else match[0]

                text = re.sub(r'("(?:\\.|[^"\\])*")|,(\s*[}\]])', strip_trailing_comma, text)
            root = json.loads(text)
            mcp = root.get("mcp", {})
            if not isinstance(mcp, dict):
                mcp = {}
            native = mcp.get("servers", {})
            if not isinstance(native, dict) or (
                    native.get("type") in ("local", "remote") or isinstance(native.get("command"), list) or
                    isinstance(native.get("url"), str) or isinstance(native.get("enabled"), bool)):
                native = {}
            native_entry = native.get("navishelper")
            use_native = isinstance(native_entry, dict) and isinstance(native_entry.get("disabled", False), bool) and (
                native_entry.get("type") == "local" and isinstance(native_entry.get("command"), list) and
                all(isinstance(arg, str) for arg in native_entry["command"]) or
                native_entry.get("type") == "remote" and isinstance(native_entry.get("url"), str))
            if client == "opencode":
                server = native_entry if use_native else mcp.get("navishelper", {})
                if (not isinstance(server, dict) or
                        (server.get("disabled", False) is not False if use_native else server.get("enabled", True) is not True) or
                        any(key in server for key in ("url", "httpUrl", "serverUrl", "sseUrl", "args")) or
                        server.get("type", "local") != "local" or not isinstance(server.get("command"), list)):
                    return []
            else:
                groups = ((root.get("mcpServers", {}), mcp, mcp.get("servers", {})) if client is None else
                          (mcp.get("servers", {}),) if client == "zcode" else (root.get("mcpServers", {}),))
                server = next((group["navishelper"] for group in groups
                               if isinstance(group, dict) and "navishelper" in group), {})
        command = server.get("command")
        args = server.get("args", [])
        if isinstance(command, list):
            command, args = (command[0], command[1:]) if command else (None, [])
        if not isinstance(command, str):
            return []
        if PureWindowsPath(command).name.lower() in ("dotnet", "dotnet.exe"):
            if isinstance(args, list) and args and args[0] == "exec":
                args = args[1:]
            while isinstance(args, list) and args and isinstance(args[0], str) and args[0] in (
                    "--runtimeconfig", "--depsfile", "--additionalprobingpath", "--additional-deps",
                    "--fx-version", "--roll-forward"):
                if len(args) < 2 or not isinstance(args[1], str):
                    return []
                args = args[2:]
            command = args[0] if isinstance(args, list) and args else None
            if not isinstance(command, str) or PureWindowsPath(command).name.lower() != SERVER_DLL.lower():
                return []
        elif PureWindowsPath(command).name.lower() != SERVER_EXE.lower():
            return []
        path = PureWindowsPath(command) if PureWindowsPath(command).drive else PurePosixPath(command)
        return [Path(str(path.parent))] if path.is_absolute() else []
    except (OSError, UnicodeError, ValueError, TypeError, AttributeError, KeyError):
        return []


def server_verdict(folder: Path, checkout_hash: str | None) -> str:
    """Is the server in that folder the one this checkout built?"""
    installed_dll = folder / SERVER_DLL
    if not installed_dll.is_file():
        return "missing"
    return "matches" if checkout_hash is not None and tree_sha(folder) == checkout_hash \
        else "differs"


def configure_command(clients: list[str], server_folder: Path | None) -> str:
    """The configurator run that repoints those clients, naming the server to point at."""
    root = SERVER_ROOT if str(SERVER_ROOT) != "." else Path("%LOCALAPPDATA%") / "NavisHelper"
    command = (f'"{root / "McpConfigurator" / CONFIGURATOR_EXE}" --configure '
               f'--clients {",".join(clients)}')
    if server_folder is not None:
        command += f' --mcp-server "{server_folder / SERVER_EXE}"'
    return command


def claude_desktop_extensions() -> list[Path]:
    """Find NavisHelper extensions without inspecting other vendors' folders.

    Matched by name alone: a NavisHelper extension that lost its server executable is
    still the one Desktop would try to start, so it is reported as missing rather than
    dropped, which would let the config verdict claim a match.
    """
    appdata = CLIENT_ROOTS.get("APPDATA", "")
    if not appdata:
        return []
    root = Path(appdata) / "Claude" / "Claude Extensions"
    if not root.is_dir():
        return []
    return sorted(
        (path for path in root.iterdir()
         if "navishelper" in path.name.lower() and path.is_dir()),
        key=lambda path: path.name.lower())


def check_client_configs(matching_install: Path | None, release_hash: str | None = None) -> bool:
    """Report the server each MCP client is configured to run, and whether it is this build.

    `matching_install` is the inventory's answer -- the installed folder whose whole tree hashes
    to the checkout build -- so the fix can name a server that is actually there.
    """
    checkout_dll = checkout_server_dll()
    checkout_hash = release_hash or (tree_sha(checkout_dll.parent) if checkout_dll.is_file() else None)
    extensions = claude_desktop_extensions()

    print()
    print("MCP clients, by their extension server or the server their config names:"
          if extensions else "MCP clients, by the server their config names:")
    drifted: list[str] = []
    named = 0
    for client, config in client_config_paths():
        extension_client = client == "claude-desktop" and bool(extensions)
        prefix = f"note: {client}" if extension_client else f"  {client}"
        if extension_client:
            named += 1
            for extension in extensions:
                verdict = ("missing" if not (extension / "server" / SERVER_EXE).is_file()
                           else server_verdict(extension / "server", checkout_hash))
                print(f"  {client}: {verdict} (extension)  {extension}")
                if verdict in ("differs", "missing"):
                    drifted.append(client)
        if config is None:
            print(f"{prefix}: its config root is not in the environment, so it cannot")
            print("      be located; nothing about this client is verified.")
            continue
        if not config.is_file():
            print(f"{prefix}: no config")
            continue
        folders = configured_server_folders(config, client)
        if not folders:
            print(f"{prefix}: not configured")
            continue
        if extension_client:
            for folder in folders:
                print(f"{prefix}: config names {folder} (Desktop rewrites this file)")
            continue
        named += 1
        for folder in folders:
            verdict = server_verdict(folder, checkout_hash)
            print(f"  {client}: {verdict}  {folder}")
            if verdict in ("differs", "missing"):
                drifted.append(client)
    print("note: Claude Code keeps its servers in its own settings, not in a file this")
    print("      guard reads, so it is not checked.")
    if named and checkout_hash is None:
        print(f"note: {checkout_dll} is absent, so no client can be 'matches' and")
        print("      'differs' here means 'not shown to be this checkout's build'.")

    if not drifted:
        return False

    print()
    print("MCP CLIENT DRIFT: " + ", ".join(dict.fromkeys(drifted)))
    if release_hash:
        print("These clients do not match the supplied release. Check their server paths and installed extensions.")
        return True
    print("would not run this checkout's server. Nothing else reports this: the build,")
    print("the server installer and the client each succeed on their own, and a client")
    print("that is already running keeps the server process it started.")
    config_drifted = [client for client in dict.fromkeys(drifted)
                      if not (client == "claude-desktop" and extensions)]
    if config_drifted:
        if matching_install is None:
            print(f"  {INSTALL_SERVER}")
            print("  No installed server matches this checkout's build, so install one first.")
        print(f"  {configure_command(config_drifted, matching_install)}")
        print("  Then restart those clients.")
    if extensions and "claude-desktop" in drifted:
        server_folder = matching_install if matching_install is not None else checkout_dll.parent
        if checkout_hash is None:
            print(f"  {BUILD_SERVER}")
        print(f'  python scripts/build_mcpb.py --server-dir "{server_folder}" '
              '--output "NavisHelper.mcpb"')
        print("  Then reinstall that .mcpb in Claude Desktop.")
    return True


def build_dir_for(version: str) -> Path | None:
    """The build output directory for one Navisworks version.

    `Release` and `Release2026` both target 2026 -- BUILD_BUNDLE_RULES.md says so -- so
    2026 is looked for under either name, newest first, rather than assumed.
    """
    candidates = [ROOT / "NavisHelper" / "bin" / "x64" / ("Release" + version)]
    if version == "2026":
        candidates.append(ROOT / "NavisHelper" / "bin" / "x64" / "Release")
    existing = [path for path in candidates if (path / PLUGIN_DLL).is_file()]
    if not existing:
        return None
    return max(existing, key=lambda path: (path / PLUGIN_DLL).stat().st_mtime)


class Report:
    def __init__(self) -> None:
        self.drift: dict = {}
        self.failures: list[str] = []
        self.notes: list[str] = []
        self.matched: set = set()
        self.verified: list[str] = []

    def differs(self, relative: str, version: str, left: Path, right: Path,
                left_label: str, right_label: str) -> None:
        # Grouped rather than repeated: the same file usually differs identically in all
        # four version folders, and twelve copies of one fact is not a report. The first
        # version of this guard printed exactly that.
        # Labelled by role, not by age: an earlier version printed 'newer'/'older',
        # which asserts an ordering this guard never checks.
        key = (relative, f'{left_label} {describe(left)}', f'{right_label} {describe(right)}')
        self.drift.setdefault(key, []).append(version)


def compare_tree(source: Path, target: Path, version: str, report: Report,
                 missing_message: str) -> None:
    for source_file in sorted(source.rglob("*")):
        if not source_file.is_file():
            continue
        relative = source_file.relative_to(source)
        target_file = target / relative
        if not target_file.is_file():
            report.failures.append(f"{version}: {relative} {missing_message}\n      {REINSTALL}")
            continue
        if sha(source_file) != sha(target_file):
            report.differs(str(relative), version, source_file, target_file,
                           'in bundle', 'installed')
        else:
            report.matched.add(str(relative))


def check_version(version: str, bundle_root: Path, report: Report) -> None:
    repo_dir = REPO_BUNDLE / "Contents" / version
    installed_dir = bundle_root / "Contents" / version
    build_dir = build_dir_for(version)

    if not repo_dir.is_dir():
        report.notes.append(f"{version}: no bundle folder in this checkout; nothing to compare.")
        return

    repo_plugin = repo_dir / PLUGIN_DLL
    built_link_ok = False

    # Link 1: did the build reach the bundle in this checkout? Every file the bundle
    # carries that the build also produces is compared, not the plugin DLL alone --
    # NavisHelper.Contracts.dll and ru/NavisHelper.resources.dll are copied by the same
    # target and a stale one of those invalidates evidence just as thoroughly.
    if build_dir is None:
        report.notes.append(
            f"{version}: not built in this checkout, so nothing about its binaries is verified.")
    elif not repo_plugin.is_file():
        report.failures.append(
            f"{version}: built, but {PLUGIN_DLL} is missing from the checkout's bundle.\n"
            f"      built at {build_dir}\n"
            f"      Rebuild this configuration; the build is what refreshes the bundle.")
    else:
        for repo_file in sorted(repo_dir.rglob("*")):
            if not repo_file.is_file():
                continue
            relative = repo_file.relative_to(repo_dir)
            built_file = build_dir / relative
            if not built_file.is_file():
                # Tracked content such as .dll.config and icons has no build counterpart.
                continue
            if sha(built_file) != sha(repo_file):
                report.differs(f"{relative} (build -> checkout bundle)", version,
                               built_file, repo_file, 'built    ', 'in bundle')
        built_link_ok = sha(build_dir / PLUGIN_DLL) == sha(repo_plugin)

    # Link 2: did the install reach the machine?
    if not installed_dir.is_dir():
        if build_dir is not None:
            report.failures.append(
                f"{version}: built here but absent from the installed bundle.\n"
                f"      Navisworks {version} would load nothing from this checkout.\n"
                f"      {REINSTALL}")
        else:
            report.notes.append(f"{version}: neither built nor installed.")
        return

    compare_tree(repo_dir, installed_dir, version, report,
                 "is in the checkout's bundle and not installed.")

    installed_plugin = installed_dir / PLUGIN_DLL
    installed_link_ok = (
        repo_plugin.is_file() and installed_plugin.is_file()
        and sha(repo_plugin) == sha(installed_plugin))
    if built_link_ok and installed_link_ok:
        report.verified.append(version)


def check_release(archive: Path, digest: str, bundle: Path, server: Path) -> int:
    """Compare installed bytes to a pinned archive without executing or unpacking it."""
    expected = {"NavisHelper.bundle": {}, "McpServer": {}}
    try:
        # Read one immutable snapshot, so an in-place change cannot race verification.
        with io.BytesIO(archive.read_bytes()) as handle:
            if hashlib.sha256(handle.getbuffer()).hexdigest() != digest.lower():
                raise ValueError("Release ZIP SHA-256 mismatch")
            with zipfile.ZipFile(handle) as package:
                seen = set()
                roots = {root.casefold() for root in expected}
                for entry in package.infolist():
                    if entry.is_dir():
                        continue
                    root, _, name = entry.filename.replace("\\", "/").partition("/")
                    if root.casefold() not in roots:
                        continue
                    if root not in expected:
                        raise ValueError(f"Noncanonical release root {root!r}")
                    key = (root, name.casefold())
                    if key in seen or ":" in name or any(not part or part.endswith((" ", ".")) for part in name.split("/")):
                        raise ValueError(f"Ambiguous release entry {entry.filename!r}")
                    seen.add(key)
                    with package.open(entry) as stream:
                        expected[root][name] = hashlib.file_digest(stream, "sha256").hexdigest()
        plugins = expected["NavisHelper.bundle"]
        if ("PackageContents.xml" not in plugins or
                any(f"Contents/{year}/{PLUGIN_DLL}" not in plugins for year in VERSIONS) or
                not {SERVER_DLL, SERVER_EXE}.issubset(expected["McpServer"])):
            raise ValueError("Expected the complete NavisHelper distribution ZIP")
        failed = False
        for root, folder in (("NavisHelper.bundle", bundle), ("McpServer", server)):
            if folder == Path() or not folder.is_dir():
                print(f"{root} is missing")
                failed = True
                continue
            actual = tree_files(folder)
            wanted = expected[root]
            for name in sorted(actual.keys() | wanted.keys()):
                if actual.get(name) == wanted.get(name):
                    continue
                reason = "missing" if name not in actual else "extra" if name not in wanted else "changed"
                print(f"{root}/{name}: {reason}")
                failed = True
            if actual == wanted:
                print(f"{root}: {len(wanted)} files match the release ZIP")
        client_drift = check_client_configs(None, files_digest(expected["McpServer"]))
        return int(failed or client_drift)
    except (OSError, ValueError, zipfile.BadZipFile, RuntimeError, zlib.error, EOFError) as error:
        print(f"Release check failed: {error}")
        return 1


def main(argv: list[str]) -> int:
    if any(arg.startswith("--release-zip") or arg.startswith("--sha256") for arg in argv):
        parser = argparse.ArgumentParser(description="Check the published distribution, independent of checkout builds")
        parser.add_argument("--release-zip", required=True, type=Path)
        parser.add_argument("--sha256", required=True)
        args = parser.parse_args(argv)
        if SERVER_ROOT == Path():
            print("LOCALAPPDATA is not set")
            return 1
        return check_release(args.release_zip, args.sha256, default_bundle_root(), SERVER_ROOT / "McpServer")
    bundle_root = Path(argv[0]) if argv else default_bundle_root()
    if not bundle_root or str(bundle_root) == ".":
        print("APPDATA is not set, so the per-user bundle root cannot be located.")
        print("Pass the bundle root as an argument on a machine where it is installed.")
        server_drift, matching_install = check_server_installs()
        client_drift = check_client_configs(matching_install)
        return 1 if server_drift or client_drift else 0

    print(f"checkout bundle : {REPO_BUNDLE}")
    print(f"installed bundle: {bundle_root}")
    server_drift, matching_install = check_server_installs()
    client_drift = check_client_configs(matching_install)

    if not bundle_root.is_dir():
        print()
        print("No bundle is installed there, which is not drift -- it is nothing to compare.")
        print(f"Install one before a live window: {REINSTALL}")
        return 1 if server_drift or client_drift else 0

    report = Report()
    # The manifest at the bundle root, outside Contents/: it selects each Navisworks
    # series and its ModuleName, so an install can point away from the plugin while every
    # file under Contents/ matches.
    for root_file in sorted(REPO_BUNDLE.glob("*")):
        if not root_file.is_file():
            continue
        installed_file = bundle_root / root_file.name
        if not installed_file.is_file():
            report.failures.append(
                f"bundle root: {root_file.name} is not installed.\n      {REINSTALL}")
        elif sha(root_file) != sha(installed_file):
            report.differs(root_file.name, "bundle root", root_file, installed_file,
                           'in bundle', 'installed')

    for version in VERSIONS:
        check_version(version, bundle_root, report)

    print()
    for note in report.notes:
        print(f"note: {note}")

    if report.drift or report.failures:
        plugin_drifted = any(relative.startswith(PLUGIN_DLL) for relative, _, _ in report.drift)
        print()
        print("DRIFT: what Navisworks loads is not what this checkout built.")
        print("Live evidence gathered now would describe a different binary, and the build,")
        print("the installer and the host handshake would each still report success.")
        print()
        for (relative, left, right), versions in sorted(report.drift.items()):
            print(f"  {relative}   differs in {', '.join(versions)}")
            print(f"      {left}")
            print(f"      {right}")
        for failure in report.failures:
            print(f"  {failure}")
        if report.drift and not plugin_drifted and PLUGIN_DLL in report.matched:
            print()
            print(f"  {PLUGIN_DLL} itself matches, so this is a stale install rather than")
            print("  different plugin code -- a rebuild changes an assembly's hash even when")
            print("  nothing inside it changed. The remedy is the same either way.")
        print()
        print(f"  {REINSTALL}")
        print("  Navisworks must be closed before installing.")
        print()
        print("  This says nothing about the code. It is about this machine, and a build")
        print("  alone is enough to cause it -- so it does not block a commit, and it is")
        print("  not part of the pre-commit guard sweep. It blocks a live window.")
        return 1

    if not report.verified:
        print()
        print("NOTHING VERIFIED, which is not the same as no drift.")
        print(f"No version had {PLUGIN_DLL} compared on both links, so this run says nothing")
        print("about the binary Navisworks would load. Only nine files in the bundle are")
        print("tracked by git -- the per-version .dll.config, the icon notes and the")
        print("manifest -- so a checkout whose DLLs were never built compares those, finds")
        print("them equal, and would otherwise have reported success.")
        print()
        print("Build the configurations you intend to exercise, install, and run this again:")
        print("  MSBuild NavisHelper.sln -restore -p:Configuration=Release2027 -p:Platform=x64")
        print(f"  {REINSTALL}")
        return 1

    print()
    print(f"No drift. Verified end to end: {', '.join(report.verified)}.")
    print("For each, the built plugin matches the checkout's bundle and the installed copy,")
    print("and every other file in those folders matches the install.")
    return 1 if server_drift or client_drift else 0



def selftest() -> int:
    """Drive the branches this machine's state cannot reach, on fabricated trees.

    Link 2 (bundle -> install) is provable against a real machine: cause drift, see it
    named, reinstall, see it gone. Link 1 (build -> bundle) is not, without editing the
    checkout, and the branch that matters most -- refusing to approve a checkout whose
    DLLs were never built -- only shows up when nothing else is wrong.

    So they are driven here against temp directories, by pointing this module's own path
    constants at them. Nothing real is read or written, which is why this half can run in
    CI while the machine check cannot.

    The client section is in the same position: the only way to see it name a stale
    server on a real machine is to reconfigure a real client, which this guard has no
    business doing. So its five verdicts are driven against fixture config files under
    redirected roots, including one that carries another server's secret beside the
    NavisHelper path, to prove that only the folder comes back out.
    """
    import io as _io
    import tempfile

    global ROOT, REPO_BUNDLE, SERVER_ROOT, CLIENT_ROOTS, sha, tree_sha
    failures = 0

    def build_tree(root: Path, *, plugin_in_build=b"BUILT", plugin_in_bundle=b"BUILT",
                   plugin_installed=b"BUILT", satellite=b"RU", install_satellite=True):
        build = root / "NavisHelper" / "bin" / "x64" / "Release2027"
        bundle = root / "NavisHelper.bundle"
        installed = root / "installed"
        for path in (build / "ru", bundle / "Contents" / "2027" / "ru",
                     installed / "Contents" / "2027" / "ru"):
            path.mkdir(parents=True, exist_ok=True)
        if plugin_in_build is not None:
            (build / PLUGIN_DLL).write_bytes(plugin_in_build)
        (build / "ru" / "NavisHelper.resources.dll").write_bytes(satellite)
        if plugin_in_bundle is not None:
            (bundle / "Contents" / "2027" / PLUGIN_DLL).write_bytes(plugin_in_bundle)
        (bundle / "Contents" / "2027" / "ru" / "NavisHelper.resources.dll").write_bytes(satellite)
        (bundle / "PackageContents.xml").write_bytes(b"<manifest/>")
        (installed / "PackageContents.xml").write_bytes(b"<manifest/>")
        if plugin_installed is not None:
            (installed / "Contents" / "2027" / PLUGIN_DLL).write_bytes(plugin_installed)
        if install_satellite:
            (installed / "Contents" / "2027" / "ru" / "NavisHelper.resources.dll").write_bytes(satellite)
        return bundle, installed

    def client_roots(root: Path) -> dict[str, str]:
        """The two environment roots the client section reads, redirected into a fixture."""
        return {"APPDATA": str(root / "clients" / "AppData"),
                "USERPROFILE": str(root / "clients" / "UserProfile")}

    def run(root: Path, bundle: Path, installed: Path, server_root: Path | None = None,
            clients: dict[str, str] | None = None):
        global ROOT, REPO_BUNDLE, SERVER_ROOT, CLIENT_ROOTS
        ROOT, REPO_BUNDLE, SERVER_ROOT = root, bundle, server_root or root / "servers"
        CLIENT_ROOTS = client_roots(root)
        # Written through the layout table rather than by hand, so a case cannot pass
        # while the table points somewhere no client reads.
        for client, text in (clients or {}).items():
            config = dict(client_config_paths())[client]
            config.parent.mkdir(parents=True, exist_ok=True)
            config.write_text(text, encoding="utf-8")
        captured = _io.StringIO()
        stdout, sys.stdout = sys.stdout, captured
        try:
            code = main([str(installed)])
        finally:
            sys.stdout = stdout
        return code, captured.getvalue()

    def write_server_tree(folder: Path, version: str, contents: bytes | None) -> None:
        folder.mkdir(parents=True, exist_ok=True)
        deps = {"targets": {".NETCoreApp,Version=v9.0": {
            "NavisHelper.McpServer/" + version: {}}}}
        (folder / "NavisHelper.McpServer.deps.json").write_text(
            json.dumps(deps), encoding="utf-8")
        (folder / SERVER_EXE).write_bytes(b"EXE")
        (folder / "NavisHelper.McpServer.runtimeconfig.json").write_bytes(b"{}")
        (folder / "runtimes").mkdir(exist_ok=True)
        (folder / "runtimes" / "native.dll").write_bytes(b"NATIVE")
        if contents is not None:
            (folder / SERVER_DLL).write_bytes(contents)

    def write_server_build(root: Path, contents: bytes = b"SERVER",
                           version: str = "2.10.0.0") -> None:
        server_build = root / "NavisHelper.McpServer" / "bin" / "Release" / "net10.0"
        write_server_tree(server_build, version, contents)

    def write_server_install(server_root: Path, folder_name: str, version: str,
                             contents: bytes | None = b"SERVER") -> None:
        write_server_tree(server_root / folder_name, version, contents)

    with tempfile.TemporaryDirectory(prefix="drift-vector-selftest-") as tmp:
        vector = Path(tmp)
        for relative, contents in (
            ("NavisHelper.McpServer.deps.json",
             b'{"targets":{".NETCoreApp,Version=v9.0":{"NavisHelper.McpServer/2.10.0.0":{}}}}'),
            (SERVER_DLL, b"dll A"), (SERVER_EXE, b"exe A"),
            ("runtimes/native.dll", b"native A"),
        ):
            path = vector / relative
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(contents)
        measured = tree_sha(vector)
        expected = "cfaffae2f1fea18b17f179584f491c59d50cfc4f1293a6b316d431661f72bb3c"
        if measured != expected:
            failures += 1
            print(f"  FAIL  fixed tree hash vector -- {measured}, expected {expected}")
        else:
            print(f"  PASS  fixed tree hash vector -- {measured}")

    with tempfile.TemporaryDirectory(prefix="drift-order-selftest-") as tmp:
        # C# StringComparer.Ordinal puts the surrogate pair (0xD83D...) before U+E000.
        order = Path(tmp)
        (order / "\uE000.dll").write_bytes(b"P")
        (order / "\U0001F600.dll").write_bytes(b"E")
        expected = hashlib.sha256("".join(
            name + "\0" + hashlib.sha256(data).hexdigest() + "\n"
            for name, data in (("\U0001F600.dll", b"E"), ("\uE000.dll", b"P"))
        ).encode("utf-8")).hexdigest()
        if tree_sha(order) != expected:
            failures += 1
            print("  FAIL  tree hash orders paths by UTF-16 code unit, as C# does")
        else:
            print("  PASS  tree hash orders paths by UTF-16 code unit, as C# does")

    cases = (
        ("build differs from the checkout bundle",
         dict(plugin_in_bundle=b"STALE", plugin_installed=b"STALE"), 1,
         "build -> checkout bundle", None),
        ("built, but the bundle has no plugin",
         dict(plugin_in_bundle=None, plugin_installed=None), 1,
         "missing from the checkout's bundle", None),
        ("nothing built at all",
         dict(plugin_in_build=None, plugin_in_bundle=None, plugin_installed=None), 1,
         "NOTHING VERIFIED", None),
        ("everything agrees", dict(), 0, "Verified end to end: 2027", "DRIFT"),
        ("the install lacks a file the bundle carries",
         dict(install_satellite=False), 1, "not installed", None),
    )
    real_root, real_bundle, real_server_root = ROOT, REPO_BUNDLE, SERVER_ROOT
    real_client_roots = CLIENT_ROOTS
    try:
        for label, kwargs, expected_code, expected, absent in cases:
            with tempfile.TemporaryDirectory(prefix="drift-selftest-") as tmp:
                root = Path(tmp)
                bundle, installed = build_tree(root, **kwargs)
                server_root = root / "servers"
                write_server_build(root)
                write_server_install(server_root, "McpServer", "2.10.0.0")
                code, output = run(root, bundle, installed, server_root)
                for ok, detail in (
                    (code == expected_code, "exit %d, expected %d" % (code, expected_code)),
                    (expected in output, "output lacks %r" % expected),
                    (absent is None or absent not in output, "output contains %r" % absent),
                ):
                    if not ok:
                        failures += 1
                        print("  FAIL  %s -- %s" % (label, detail))
                        print(output)
                        break
                else:
                    print("  PASS  %s" % label)
    finally:
        ROOT, REPO_BUNDLE, SERVER_ROOT = real_root, real_bundle, real_server_root
        CLIENT_ROOTS = real_client_roots

    server_cases = (
        ("checkout server not built", None,
         (("McpServer", "2.10.0.0", b"SERVER"),), 1,
         ("MCP SERVER NOTHING VERIFIED", BUILD_SERVER, INSTALL_SERVER), None),
        ("MCP server same version with different bytes", b"CHECKOUT",
         (("McpServer", "2.10.0.0", b"INSTALLED"),), 1,
         ("McpServer: 2.10.0.0", "version matches, code differs", INSTALL_SERVER,
          "point the MCP client at that install and restart the client"), None),
        ("MCP server same DLL with different deps.json", b"SAME",
         (("McpServer", "2.10.0.0", b"SAME"),), 1,
         ("MCP SERVER DRIFT", "version matches, code differs"), None),
        ("MCP server hash match", b"SAME",
         (("McpServer", "2.9.0.0", b"SAME"),), 0,
         ("McpServer: 2.9.0.0", "MCP server verified by SHA-256: McpServer."),
         "MCP SERVER DRIFT"),
        ("MCP server hash match with a stale install", b"SAME",
         (("McpServer-2.10.0.0", "2.10.0.0", b"SAME"),
          ("McpServer", "2.9.0.0", b"STALE")), 0,
         ("stale MCP server installs beside the hash-matched install: "
          "McpServer (2.9.0.0; code differs)",), "MCP SERVER DRIFT"),
    )
    try:
        for label, checkout_bytes, installs, expected_code, expected_parts, absent in server_cases:
            with tempfile.TemporaryDirectory(prefix="drift-server-selftest-") as tmp:
                root = Path(tmp)
                bundle, installed = build_tree(root)
                (bundle / "PackageContents.xml").write_text(
                    '<ApplicationPackage AppVersion="2.10.0.0"/>', encoding="utf-8")
                (installed / "PackageContents.xml").write_text(
                    '<ApplicationPackage AppVersion="2.10.0.0"/>', encoding="utf-8")
                server_root = root / "servers"
                server_root.mkdir()
                if checkout_bytes is not None:
                    write_server_build(root, checkout_bytes, installs[0][1])
                for folder_name, version, contents in installs:
                    write_server_install(server_root, folder_name, version, contents)
                if label == "MCP server same DLL with different deps.json":
                    deps = server_root / "McpServer" / "NavisHelper.McpServer.deps.json"
                    deps.write_bytes(deps.read_bytes() + b"\n")
                code, output = run(root, bundle, installed, server_root)
                for ok, detail in (
                    (code == expected_code, "exit %d, expected %d" % (code, expected_code)),
                    (all(part in output for part in expected_parts),
                     "output lacks one of %r" % (expected_parts,)),
                    (absent is None or absent not in output, "output contains %r" % absent),
                ):
                    if not ok:
                        failures += 1
                        print("  FAIL  %s -- %s" % (label, detail))
                        print(output)
                        break
                else:
                    print("  PASS  %s" % label)
    finally:
        ROOT, REPO_BUNDLE, SERVER_ROOT = real_root, real_bundle, real_server_root
        CLIENT_ROOTS = real_client_roots

    FIXTURE_MATCHING = "McpServer-2.10.0.0"
    FIXTURE_STALE = "McpServer-d28e8b7"
    # A folder name with a space, so the space-in-the-path case is exercised on Windows
    # (drive-letter path) and POSIX (temp-path prefix) alike.
    FIXTURE_SPACED = "McpServer-2.10.0.0 with space"
    # A POSIX absolute path that exists on no machine, so the case asserts the verdict
    # of a matched-but-absent folder rather than relying on what the runner has on disk.
    POSIX_SERVER_PATH = "/nowhere-navishelper-selftest/no srv/NavisHelper.McpServer.exe"
    FIXTURE_SECRET = "sk-selftest-0000000000"

    def json_config(folder: Path, with_other_server: bool = False) -> str:
        """A config in the JSON shape Claude Desktop, Cursor, OpenCode and Kimi keep.

        `json.dumps` doubles every backslash in the path, which is how those clients
        write one, so the fixture exercises the unescaping rather than assuming it.
        """
        servers = {"navishelper": {"command": str(folder / SERVER_EXE)}}
        if with_other_server:
            # Another tenant of the same file, carrying the kind of value that must never
            # reach this report: a client config holds every server that client runs.
            servers["other"] = {"command": "other-mcp.exe",
                                "headers": {"Authorization": "Bearer " + FIXTURE_SECRET}}
        return json.dumps({"mcpServers": servers})

    def toml_config(folder: Path) -> str:
        """The same entry as Codex keeps it: a TOML string with doubled backslashes."""
        return '[mcp_servers.navishelper]\ncommand = "%s"\n' % str(
            folder / SERVER_EXE).replace("\\", "\\\\")

    def zcode_config(folder: Path) -> str:
        """The same entry as ZCode keeps it: nested under mcp.servers, beside plugins."""
        return json.dumps({"mcp": {"servers": {"navishelper": {
            "command": str(folder / SERVER_EXE)}}},
            "plugins": {"marketplace": True}})

    client_cases = (
        ("a TOML config with doubled backslashes, pointing at the matching install",
         b"CHECKOUT", {"codex": lambda servers: toml_config(servers / FIXTURE_MATCHING)}, 0,
         ("codex: matches", "kimi: no config"), "MCP CLIENT DRIFT"),
        ("a client pointed at a stale install", b"CHECKOUT",
         {"claude-desktop": lambda servers: json_config(servers / FIXTURE_STALE)}, 1,
         ("claude-desktop: differs", "MCP CLIENT DRIFT: claude-desktop",
          "--clients claude-desktop", '--mcp-server "{matching}"'), None),
        ("a client with the same DLL but different deps.json", b"CHECKOUT",
         {"codex": lambda servers: toml_config(servers / FIXTURE_STALE)}, 1,
         ("codex: differs", "MCP CLIENT DRIFT: codex"), None),
        ("a client pointed at a folder that holds no server", b"CHECKOUT",
         {"cursor": lambda servers: json_config(servers / "McpServer-removed")}, 1,
         ("cursor: missing", "MCP CLIENT DRIFT: cursor"), None),
        ("a config whose server path runs through a space", b"CHECKOUT",
         {"cursor": lambda servers: json_config(servers / FIXTURE_SPACED)}, 0,
         ("cursor: matches",), None),
        ("a config that names the server by a POSIX absolute path", b"CHECKOUT",
         {"kimi": lambda servers: json.dumps({"mcpServers": {"navishelper": {
             "command": POSIX_SERVER_PATH}}})}, 1,
         ("kimi: missing", "MCP CLIENT DRIFT: kimi"), None),
        ("a config that names no NavisHelper server", b"CHECKOUT",
         {"opencode": lambda servers: json.dumps(
             {"mcpServers": {"other": {"command": "other-mcp.exe"}}})}, 0,
         ("opencode: not configured",), "MCP CLIENT DRIFT"),
        ("a ZCode config pointing at the matching install", b"CHECKOUT",
         {"zcode": lambda servers: zcode_config(servers / FIXTURE_MATCHING)}, 0,
         ("zcode: matches",), "MCP CLIENT DRIFT"),
        ("a ZCode config pointing at a stale install", b"CHECKOUT",
         {"zcode": lambda servers: zcode_config(servers / FIXTURE_STALE)}, 1,
         ("zcode: differs", "MCP CLIENT DRIFT: zcode"), None),
        ("a ZCode config pointing at a folder that holds no server", b"CHECKOUT",
         {"zcode": lambda servers: zcode_config(servers / "McpServer-removed")}, 1,
         ("zcode: missing", "MCP CLIENT DRIFT: zcode"), None),
        ("a DeepSeek Harness patch layer pointing at the matching install", b"CHECKOUT",
         {"deepseek": lambda servers: "- id: mcp\n  config:\n    servers:\n      navishelper:\n"
          "        transport: stdio\n        command: '"
          + str(servers / FIXTURE_MATCHING / SERVER_EXE).replace("'", "''") + "'\n"}, 0,
         ("deepseek: matches",), "MCP CLIENT DRIFT"),
        ("no client config at all", b"CHECKOUT", {}, 0,
         ("claude-desktop: no config", "codex: no config", "cursor: no config",
          "opencode: no config", "kimi: no config", "zcode: no config", "antigravity: no config",
          "qwen: no config", "deepseek: no config", "Claude Code"),
         "MCP CLIENT DRIFT"),
        ("another server's secret beside the NavisHelper path", b"CHECKOUT",
         {"claude-desktop": lambda servers: json_config(servers / FIXTURE_MATCHING,
                                                       with_other_server=True)}, 0,
         ("claude-desktop: matches",), FIXTURE_SECRET),
        ("checkout server not built, so no client can match", None,
         {"claude-desktop": lambda servers: json_config(servers / FIXTURE_STALE)}, 1,
         ("claude-desktop: differs", "no client can be 'matches'",
          "MCP CLIENT DRIFT: claude-desktop", INSTALL_SERVER, "install one first"), None),
    )
    try:
        for label, checkout_bytes, configs, expected_code, expected_parts, absent in client_cases:
            with tempfile.TemporaryDirectory(prefix="drift-client-selftest-") as tmp:
                root = Path(tmp)
                bundle, installed = build_tree(root)
                server_root = root / "servers"
                server_root.mkdir()
                if checkout_bytes is not None:
                    write_server_build(root, checkout_bytes)
                write_server_install(server_root, FIXTURE_MATCHING, "2.10.0.0", checkout_bytes)
                write_server_install(server_root, FIXTURE_STALE, "2.9.0.0", b"OLDER")
                write_server_install(server_root, FIXTURE_SPACED, "2.10.0.0", checkout_bytes)
                if label == "a client with the same DLL but different deps.json":
                    write_server_install(server_root, FIXTURE_STALE, "2.10.0.0", checkout_bytes)
                    deps = server_root / FIXTURE_STALE / "NavisHelper.McpServer.deps.json"
                    deps.write_bytes(deps.read_bytes() + b"\n")
                parts = tuple(
                    part.replace("{matching}", str(server_root / FIXTURE_MATCHING / SERVER_EXE))
                    for part in expected_parts)
                code, output = run(root, bundle, installed, server_root,
                                   {client: make(server_root) for client, make in configs.items()})
                for ok, detail in (
                    (code == expected_code, "exit %d, expected %d" % (code, expected_code)),
                    (all(part in output for part in parts),
                     "output lacks one of %r" % (parts,)),
                    (absent is None or absent not in output, "output contains %r" % absent),
                ):
                    if not ok:
                        failures += 1
                        print("  FAIL  %s -- %s" % (label, detail))
                        print(output)
                        break
                else:
                    print("  PASS  %s" % label)
    finally:
        ROOT, REPO_BUNDLE, SERVER_ROOT = real_root, real_bundle, real_server_root
        CLIENT_ROOTS = real_client_roots

    # Claude Desktop runs NavisHelper from its .mcpb extension, not from the server its
    # config names (#266). Each extension is a folder under `Claude Extensions`; only a
    # NavisHelper one may be looked into, and another extension's folder is never read.
    EXT_MATCHING = "local.mcpb.navishelper-contributors.navishelper"
    EXT_STALE = "local.mcpb.navishelper-old.navishelper"
    EXT_NO_DLL = "local.mcpb.navishelper-broken.navishelper"
    EXT_NO_EXE = "local.mcpb.navishelper-noexe.navishelper"
    EXT_OTHER = "local.mcpb.other-vendor.other"
    EXT_SECRET = "sk-extension-selftest-1111111111"

    def write_extension(root: Path, name: str, contents: bytes | None) -> Path:
        folder = Path(client_roots(root)["APPDATA"]) / "Claude" / "Claude Extensions" / name
        write_server_tree(folder / "server", "2.10.0.0", contents)
        if name == EXT_NO_EXE:
            (folder / "server" / SERVER_EXE).unlink()
        (folder / "manifest.json").write_text(
            json.dumps({"name": name, "token": EXT_SECRET}), encoding="utf-8")
        return folder

    extension_cases = (
        ("1 a matching extension, while the config names a stale server",
         {EXT_MATCHING: b"CHECKOUT"}, FIXTURE_STALE, 0,
         ("claude-desktop: matches (extension)", EXT_MATCHING), "MCP CLIENT DRIFT"),
        ("2 a differing extension, while the config names the matching server",
         {EXT_STALE: b"OLDER"}, FIXTURE_MATCHING, 1,
         ("claude-desktop: differs (extension)", "MCP CLIENT DRIFT: claude-desktop",
          "python scripts/build_mcpb.py", "Claude Desktop"),
         "claude-desktop: matches (extension)"),
        ("2b an extension whose server has no DLL", {EXT_NO_DLL: None}, FIXTURE_MATCHING, 1,
         ("claude-desktop: missing (extension)", "MCP CLIENT DRIFT: claude-desktop"), None),
        ("2c a NavisHelper extension whose server has no executable",
         {EXT_NO_EXE: b"CHECKOUT"}, FIXTURE_MATCHING, 1,
         ("claude-desktop: missing (extension)", "MCP CLIENT DRIFT: claude-desktop"),
         "claude-desktop: matches"),
        ("3 no extension falls back to the config verdict", {}, FIXTURE_MATCHING, 0,
         ("claude-desktop: matches",), "(extension)"),
        ("4 two NavisHelper extensions, one differing: both reported, drift wins",
         {EXT_MATCHING: b"CHECKOUT", EXT_STALE: b"OLDER"}, FIXTURE_MATCHING, 1,
         ("claude-desktop: matches (extension)", "claude-desktop: differs (extension)",
          EXT_MATCHING, EXT_STALE, "MCP CLIENT DRIFT: claude-desktop"), None),
        ("5 another extension beside it is ignored and not read",
         {EXT_MATCHING: b"CHECKOUT", EXT_OTHER: b"CHECKOUT"}, FIXTURE_MATCHING, 0,
         ("claude-desktop: matches (extension)",), (EXT_OTHER, EXT_SECRET)),
    )
    import builtins as _builtins
    real_open, real_iterdir, real_sha, real_tree_sha = _io.open, Path.iterdir, sha, tree_sha
    touched: list[Path] = []

    def note_touch(path) -> None:
        try:
            touched.append(Path(os.fsdecode(path)).resolve())
        except (TypeError, ValueError, OSError):
            pass

    def recording_open(file, *args, **kwargs):
        note_touch(file)
        return real_open(file, *args, **kwargs)

    def recording_iterdir(self):
        note_touch(self)
        return real_iterdir(self)

    def recording_sha(path):
        note_touch(path)
        return real_sha(path)

    def recording_tree_sha(folder):
        note_touch(folder)
        return real_tree_sha(folder)

    try:
        for label, extensions, config_folder, expected_code, expected_parts, absent \
                in extension_cases:
            with tempfile.TemporaryDirectory(prefix="drift-extension-selftest-") as tmp:
                root = Path(tmp)
                bundle, installed = build_tree(root)
                server_root = root / "servers"
                server_root.mkdir()
                write_server_build(root, b"CHECKOUT")
                write_server_install(server_root, FIXTURE_MATCHING, "2.10.0.0", b"CHECKOUT")
                write_server_install(server_root, FIXTURE_STALE, "2.9.0.0", b"OLDER")
                folders = {name: write_extension(root, name, contents)
                           for name, contents in extensions.items()}
                touched.clear()
                _io.open = _builtins.open = recording_open
                Path.iterdir = recording_iterdir
                sha, tree_sha = recording_sha, recording_tree_sha
                try:
                    code, output = run(root, bundle, installed, server_root,
                                       {"claude-desktop": json_config(server_root / config_folder)})
                finally:
                    _io.open = _builtins.open = real_open
                    Path.iterdir = real_iterdir
                    sha, tree_sha = real_sha, real_tree_sha
                other = folders.get(EXT_OTHER)
                read_other = [path for path in touched
                              if other is not None and path.is_relative_to(other.resolve())]
                absents = absent if isinstance(absent, tuple) else (absent,)
                for ok, detail in (
                    (code == expected_code, "exit %d, expected %d" % (code, expected_code)),
                    (all(part in output for part in expected_parts),
                     "output lacks one of %r" % (expected_parts,)),
                    (all(part is None or part not in output for part in absents),
                     "output contains one of %r" % (absents,)),
                    (EXT_SECRET not in output, "output contains an extension manifest value"),
                    (not read_other, "another extension was read: %r" % read_other[:3]),
                ):
                    if not ok:
                        failures += 1
                        print("  FAIL  extension %s -- %s" % (label, detail))
                        print(output)
                        break
                else:
                    print("  PASS  extension %s" % label)
    finally:
        _io.open = _builtins.open = real_open
        Path.iterdir = real_iterdir
        sha, tree_sha = real_sha, real_tree_sha
        ROOT, REPO_BUNDLE, SERVER_ROOT = real_root, real_bundle, real_server_root
        CLIENT_ROOTS = real_client_roots

    if failures:
        print("%d self-test assertion(s) failed" % failures)
        return 1
    print("self-test passed: every branch fires, and the agreeing case still exits 0")
    return 0


if __name__ == "__main__":
    if "--selftest" in sys.argv[1:]:
        raise SystemExit(selftest())
    raise SystemExit(main(sys.argv[1:]))
