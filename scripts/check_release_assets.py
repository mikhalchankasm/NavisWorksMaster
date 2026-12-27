#!/usr/bin/env python3
"""Check the five files of a release before publishing them, and again after downloading them.

Read-only, except that --write-sums creates SHA256SUMS.txt. The process around it is
docs/RELEASE_PROCESS.md.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import subprocess
import sys
import zipfile
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
MIB = 1024 * 1024
SUMS = "SHA256SUMS.txt"
RECEIPT = "release-receipt.json"

# Allowed sizes in MiB. Releases 2.20-2.50 stayed within 2.1-2.4 (mcpb), 42.8-44.5 (zip) and
# 30.9-32.4 (exe). A file outside its range is explained in the PR that changes the range.
SIZE_RANGES = {"mcpb": (1.5, 3.5), "zip": (33, 56), "exe": (24, 41)}

# The same list as Get-PluginMatrixHashes in tools/package_distribution.ps1.
PLUGIN_FILES = {
    f"NavisHelper.bundle/Contents/{year}/{name}"
    for year in (2024, 2025, 2026, 2027)
    for name in ("NavisHelper.dll", "NavisHelper.Contracts.dll", "ru/NavisHelper.resources.dll")
}

# What the extension must start; the path of the server in the MCPB.
ENTRY_POINT = "server/NavisHelper.McpServer.exe"


def asset_names(version: str) -> dict[str, str]:
    return {
        "mcpb": f"NavisHelper-{version}.mcpb",
        "zip": f"NavisHelper-full-win-x64-framework-dependent-{version}.zip",
        "exe": f"NavisHelperSetup-{version}.exe",
    }


def summed_names(version: str) -> list[str]:
    return sorted([*asset_names(version).values(), RECEIPT])


def sha256(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def sums_text(folder: Path, version: str) -> str:
    return "".join(f"{sha256(folder / name)}  {name}\n" for name in summed_names(version))


def size_problems(folder: Path, version: str) -> list[str]:
    problems = []
    for kind, name in asset_names(version).items():
        size = (folder / name).stat().st_size / MIB
        low, high = SIZE_RANGES[kind]
        if not low <= size <= high:
            problems.append(f"{name} is {size:.1f} MiB, expected {low}-{high}: find out what was added or lost")
    return problems


def content_problems(name: str, archive: zipfile.ZipFile) -> list[str]:
    damaged = archive.testzip()
    problems = [f"{name} is damaged at {damaged}"] if damaged else []
    if any(entry.lower().endswith(".pdb") for entry in archive.namelist()):
        problems.append(f"{name} contains debug symbols (.pdb)")
    return problems


def archive_entries(name: str, archive: zipfile.ZipFile) -> tuple[dict[str, str], list[str]]:
    """Files by their path with forward slashes: Windows PowerShell writes backslashes into the entry names."""
    stored = [entry for entry in archive.namelist() if not entry.endswith(("/", "\\"))]
    entries = {entry.replace("\\", "/"): entry for entry in stored}
    unique = {path.lower() for path in entries}  # Windows unpacks "Server/" and "server/" into one folder
    return entries, [] if len(unique) == len(stored) else [f"{name} holds the same path twice"]


def server_files(archive: zipfile.ZipFile, entries: dict[str, str], folder: str) -> dict[str, str]:
    return {path[len(folder):]: hashlib.sha256(archive.read(entry)).hexdigest()
            for path, entry in entries.items() if path.lower().startswith(folder.lower())}


def extension_problems(name: str, manifest: dict, entries: dict[str, str], packed: dict[str, str],
                       expected: dict[str, str]) -> list[str]:
    """The extension starts the file its manifest names and holds the server of the full ZIP (#1217)."""
    problems = []
    server = manifest.get("server") or {}
    entry_point = server.get("entry_point")
    command = (server.get("mcp_config") or {}).get("command")
    if entry_point != ENTRY_POINT or command != "${__dirname}/" + ENTRY_POINT:
        problems.append(f"{name} starts {entry_point} with {command}, expected {ENTRY_POINT}")
    if ENTRY_POINT not in entries and "NavisHelper.McpServer.exe" not in expected:
        problems.append(f"{name} has no {ENTRY_POINT}, its entry point")
    if not expected:
        problems.append("the full ZIP has no McpServer/ files to compare with")
    for path in sorted(expected.keys() | packed.keys()):
        if path not in packed:
            problems.append(f"{name} has no server/{path}")
        elif path not in expected:
            problems.append(f"{name} has server/{path}, which is not in McpServer/ of the full ZIP")
        elif packed[path] != expected[path]:
            problems.append(f"server/{path} in {name} differs from McpServer/ in the full ZIP")
    return problems


def archive_problems(folder: Path, version: str, commit: str) -> list[str]:
    problems = []
    receipt = json.loads((folder / RECEIPT).read_text(encoding="utf-8-sig"))
    if receipt.get("source_commit") != commit:
        problems.append(f"{RECEIPT} names commit {receipt.get('source_commit')}, not {commit}")
    if receipt.get("fixture") is not False:
        problems.append(f"{RECEIPT} describes a fixture, not a real build")
    files = receipt.get("files") or {}
    if set(files) != PLUGIN_FILES:
        problems.append(f"{RECEIPT} lists other plugin files: {sorted(PLUGIN_FILES.symmetric_difference(files))}")

    names = asset_names(version)
    with zipfile.ZipFile(folder / names["zip"]) as archive:
        problems += content_problems(names["zip"], archive)
        entries, repeated = archive_entries(names["zip"], archive)
        problems += repeated
        server = server_files(archive, entries, "McpServer/")
        for path, expected in files.items():
            if path not in entries:
                problems.append(f"{names['zip']} has no {path}")
            elif hashlib.sha256(archive.read(entries[path])).hexdigest().upper() != expected.upper():
                problems.append(f"{path} in {names['zip']} differs from {RECEIPT}")
        if "manifest.json" not in entries:
            problems.append(f"{names['zip']} has no manifest.json")
        else:
            source = json.loads(archive.read(entries["manifest.json"]).decode("utf-8-sig")).get("source") or {}
            if source.get("commit") != commit or source.get("worktree_clean") is not True:
                problems.append(f"{names['zip']} was not built from a clean {commit}: {source}")

    with zipfile.ZipFile(folder / names["mcpb"]) as extension:
        problems += content_problems(names["mcpb"], extension)
        major, minor, patch, revision = version.split(".")
        expected = f"{major}.{minor}.{patch}" + (f"+{revision}" if revision != "0" else "")
        manifest = json.loads(extension.read("manifest.json"))
        if manifest.get("version") != expected:
            problems.append(f"{names['mcpb']} has version {manifest.get('version')}, expected {expected}")
        entries, repeated = archive_entries(names["mcpb"], extension)
        problems += repeated
        packed = server_files(extension, entries, "server/")
        problems += extension_problems(names["mcpb"], manifest, entries, packed, server)
    return problems


def check(folder: Path, version: str, commit: str) -> list[str]:
    missing = [name for name in [*summed_names(version), SUMS] if not (folder / name).is_file()]
    if missing:
        return [f"missing {name}" for name in missing]
    problems = size_problems(folder, version)
    if (folder / SUMS).read_text(encoding="utf-8").splitlines() != sums_text(folder, version).splitlines():
        problems.append(f"{SUMS} does not match the files")
    try:
        problems += archive_problems(folder, version, commit)
    except (AttributeError, KeyError, RuntimeError, TypeError, ValueError, zipfile.BadZipFile, zlib.error) as error:
        problems.append(f"unreadable archive or receipt: {error}")
    return problems


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dir", required=True, type=Path, help="folder with the release files")
    parser.add_argument("--version", required=True, help="four numeric parts, for example 2.50.0.0")
    parser.add_argument("--commit", default="HEAD", help="commit or tag the files were built from (default: HEAD)")
    parser.add_argument("--write-sums", action="store_true", help=f"create {SUMS} first; refuses to replace one")
    args = parser.parse_args(argv)
    parts = args.version.split(".")
    if len(parts) != 4 or not all(part.isdecimal() for part in parts):
        parser.error("--version needs four numeric parts")

    commit = subprocess.run(["git", "rev-parse", "--verify", "--end-of-options", args.commit + "^{commit}"],
                            cwd=ROOT, capture_output=True, text=True, check=True).stdout.strip()
    if args.write_sums and all((args.dir / name).is_file() for name in summed_names(args.version)):
        with (args.dir / SUMS).open("x", encoding="utf-8", newline="\n") as stream:
            stream.write(sums_text(args.dir, args.version))

    problems = check(args.dir, args.version, commit)
    for problem in problems:
        print(f"  - {problem}")
    print("RELEASE_FILES " + ("NOT_READY" if problems else f"READY {args.version} from {commit}"))
    return 1 if problems else 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
