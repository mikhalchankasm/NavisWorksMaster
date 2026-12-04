#!/usr/bin/env python3
"""Check that AGENTS.md's list of files over 80 KB matches the repository.

AGENTS.md section 3 says which files are over 80 KB and must only get targeted
patches, never a whole rewrite. Nothing checked that sentence: a file can grow
past the limit unnoticed, and a file that gets split stays listed forever. Over
80 KB an agent cannot read and repair a file in one session, so the list is a
working constraint, not prose.

Size is the working-tree file's bytes as git stores them, so a Windows and a
Linux checkout of the same commit measure the same. A CRLF pair counts as one
byte only where git converts it: `git ls-files --eol` shows the text attribute
without `-text` and the index eol as `i/lf` or `i/none`. Everywhere else the
pair is two bytes as stored -- index eol `i/crlf`, binary `i/-text`, and any
`attr/-text` file such as `licenses/**`. The limit is 81 920 bytes (80 KiB,
what `find -size +80k` means).

The bullet's backticked tokens name the covered files: a token ending in `/`
names a directory whose over-limit files are covered as a class; every other
token is a path or `*` glob relative to the repository root, matched against
`git ls-files`. A path or glob token must match at least one tracked file, and
every tracked file it matches must be over the limit. A directory token must
cover at least one tracked file over the limit. A missing bullet fails
loudly, so the guard can never pass by reading an empty list.

Run with --selftest to exercise the checker against fixtures.
"""

from __future__ import annotations

import argparse
import fnmatch
import re
import subprocess
import sys
from pathlib import Path

BULLET_MARKER = "- Files over 80 KB"

LIMIT = 80 * 1024

CS_LINE_LIMIT = 200

CS_EXCLUDED_SUFFIXES = (".designer.cs", ".g.cs", ".g.i.cs")

CS_ALLOWLIST_REL = Path("scripts") / "csharp_line_length_allowlist.txt"

CS_LINE_BREAK_RE = re.compile(r"\r\n|\n|\r")

TOKEN_RE = re.compile(r"`([^`]+)`")

GLOB_CHARS = set("*?[")

EOL_LINE_RE = re.compile(
    rb"^i/(?P<index>\S*)\s+w/(?P<worktree>\S*)\s+attr/(?P<attr>.*?)\s*\t(?P<path>.*)$",
    re.DOTALL,
)


def repo_root() -> Path:
    return Path(__file__).resolve().parents[1]


def extract_tokens(text: str) -> tuple[list[str], list[str]]:
    """The bullet's backticked tokens, plus problems found while parsing it."""
    problems: list[str] = []
    lines = text.splitlines()
    bullet: list[str] = []
    for index, line in enumerate(lines):
        if line.lstrip().startswith(BULLET_MARKER):
            bullet.append(line)
            after = index + 1
            while after < len(lines) and lines[after].startswith("  "):
                bullet.append(lines[after])
                after += 1
            break
    if not bullet:
        problems.append(
            f"AGENTS.md has no '{BULLET_MARKER}' bullet, so there is no list to check "
            "against -- this guard refuses to pass by reading an empty list"
        )
        return [], problems
    tokens = [token.strip() for token in TOKEN_RE.findall("\n".join(bullet))]
    tokens = [token for token in tokens if token]
    if not tokens:
        problems.append(
            f"the '{BULLET_MARKER}' bullet names no backticked paths, globs or directories"
        )
    return tokens, problems


def token_matches(token: str, path: str) -> bool:
    if token.endswith("/"):
        return path.startswith(token)
    if GLOB_CHARS & set(token):
        return fnmatch.fnmatchcase(path, token)
    return path == token


def collapses_crlf(index_eol: str, attr: str) -> bool:
    """Does a CRLF pair in this file count as one byte, the way git stores it?

    `index_eol` and `attr` come from `git ls-files --eol`: the eol recorded in
    the index (`lf`, `crlf`, `mixed`, `-text` for binary, `none` for a file
    with no line endings) and the effective text attribute (empty when
    unspecified, `-text` when the file is marked binary, `text=auto`, ...).
    Git converts CRLF to LF only for files it treats as text whose stored
    content is LF, so the pair collapses exactly there; with index eol `crlf`
    or binary content, and on any `attr/-text` file such as `licenses/**`,
    git keeps both bytes and so does the guard.
    """
    if "-text" in attr:
        return False
    return index_eol in ("lf", "none")


def check(tokens: list[str], tracked: list[str], sizes: dict[str, int],
          problems: list[str]) -> list[str]:
    problems = list(problems)
    tracked = sorted(tracked)

    for path in tracked:
        if sizes.get(path, 0) > LIMIT and not any(token_matches(t, path) for t in tokens):
            problems.append(
                f"{path} is {sizes[path]} bytes, over the {LIMIT}-byte limit, but nothing "
                "in AGENTS.md's list covers it -- add it to the bullet"
            )

    for token in tokens:
        matched = [path for path in tracked if token_matches(token, path)]
        if token.endswith("/"):
            if not any(sizes.get(path, 0) > LIMIT for path in matched):
                problems.append(
                    f"AGENTS.md lists `{token}`, which covers no tracked file over the "
                    f"{LIMIT}-byte limit -- remove it from the bullet"
                )
            continue
        if not matched:
            problems.append(
                f"AGENTS.md lists `{token}`, which matches no tracked file -- remove it "
                "from the bullet"
            )
            continue
        for path in matched:
            if sizes.get(path, 0) <= LIMIT:
                problems.append(
                    f"AGENTS.md lists `{token}`, but {path} is {sizes.get(path, 0)} bytes, "
                    "at or under the limit -- remove it from the list"
                )
    return problems


def eol_table(root: Path) -> tuple[dict[str, tuple[str, str]], list[str]]:
    """Index eol and text attribute per tracked path, from `git ls-files --eol`."""
    problems: list[str] = []
    table: dict[str, tuple[str, str]] = {}
    listed = subprocess.run(["git", "ls-files", "--eol", "-z"], cwd=root,
                            capture_output=True)
    if listed.returncode != 0:
        detail = listed.stderr.decode("utf-8", errors="replace").strip()
        problems.append(f"git ls-files --eol failed: {detail}")
        return table, problems
    for record in listed.stdout.split(b"\0"):
        match = EOL_LINE_RE.match(record)
        if match:
            path = match.group("path").decode("utf-8", errors="replace")
            table[path] = (match.group("index").decode("utf-8", errors="replace"),
                           match.group("attr").decode("utf-8", errors="replace"))
    return table, problems


def tracked_sizes(root: Path) -> tuple[list[str], dict[str, int], list[str]]:
    """Tracked paths from `git ls-files` and their stored sizes, plus problems."""
    problems: list[str] = []
    listed = subprocess.run(["git", "ls-files", "-z"], cwd=root, capture_output=True)
    if listed.returncode != 0:
        detail = listed.stderr.decode("utf-8", errors="replace").strip()
        problems.append(f"git ls-files failed: {detail}")
        return [], {}, problems
    tracked = [path.decode("utf-8", errors="replace")
               for path in listed.stdout.split(b"\0") if path]
    eols, eol_problems = eol_table(root)
    problems.extend(eol_problems)
    sizes: dict[str, int] = {}
    for path in tracked:
        on_disk = root / path
        if on_disk.is_file():
            data = on_disk.read_bytes()
            # A path missing from the eol table is measured raw: overcounting
            # fails loudly, undercounting would let a file slip under the limit.
            index_eol, attr = eols.get(path, ("", ""))
            if collapses_crlf(index_eol, attr):
                data = data.replace(b"\r\n", b"\n")
            sizes[path] = len(data)
    return tracked, sizes, problems


def is_checked_cs_path(path: str) -> bool:
    """True for C# files subject to the line-length guard (case-insensitive, excluding generated)."""
    lowered = path.replace("\\", "/").lower()
    return lowered.endswith(".cs") and not lowered.endswith(CS_EXCLUDED_SUFFIXES)


def decode_cs_bytes(data: bytes) -> str:
    """Decode C# source bytes, honoring UTF-16 and UTF-8 BOMs."""
    if data.startswith((b"\xff\xfe", b"\xfe\xff")):
        return data.decode("utf-16", errors="replace")
    return data.decode("utf-8-sig", errors="replace")


def read_cs_text(path: Path) -> str:
    return decode_cs_bytes(path.read_bytes())


def parse_cs_allowlist(text: str, limit: int = CS_LINE_LIMIT) -> tuple[dict[str, tuple[int, int]], list[str]]:
    """Parse `path=count:max_length` entries for grandfathered overlong C# lines."""
    allowlist: dict[str, tuple[int, int]] = {}
    problems: list[str] = []
    for line_no, raw in enumerate(text.splitlines(), 1):
        stripped = raw.strip()
        if not stripped or stripped.startswith("#"):
            continue
        if "=" not in stripped:
            problems.append(f"allowlist line {line_no}: expected 'path=count:max_length', got {stripped!r}")
            continue
        path, spec = stripped.split("=", 1)
        path = path.strip().replace("\\", "/")
        if not path or ":" not in spec:
            problems.append(f"allowlist line {line_no}: expected 'path=count:max_length', got {stripped!r}")
            continue
        count_raw, max_raw = spec.split(":", 1)
        try:
            count = int(count_raw.strip())
            max_len = int(max_raw.strip())
        except ValueError:
            problems.append(f"allowlist line {line_no}: invalid integer in {stripped!r}")
            continue
        if count <= 0 or max_len <= limit:
            problems.append(f"allowlist line {line_no}: {path} requires count > 0 and max_length > {limit}")
            continue
        if path in allowlist:
            problems.append(f"allowlist line {line_no}: duplicate entry for {path}")
            continue
        allowlist[path] = (count, max_len)
    return allowlist, problems


def overlong_cs_lines(text: str, limit: int = CS_LINE_LIMIT) -> list[tuple[int, int]]:
    """Return `(line_no, length)` for lines exceeding `limit` characters (without splitting on \\f/\\v)."""
    return [(i, len(line)) for i, line in enumerate(CS_LINE_BREAK_RE.split(text), 1) if len(line) > limit]


def check_cs_line_lengths(
    cs_texts: dict[str, str], allowlist: dict[str, tuple[int, int]], limit: int = CS_LINE_LIMIT,
) -> list[str]:
    """Check tracked `.cs` files against `limit`, honoring exact grandfathered `(count, max_len)` caps."""
    problems: list[str] = []
    checked_paths: set[str] = set()
    overlong_by_path: dict[str, list[tuple[int, int]]] = {}

    for path in sorted(cs_texts):
        if not is_checked_cs_path(path):
            continue
        checked_paths.add(path)
        over = overlong_cs_lines(cs_texts[path], limit)
        if not over:
            continue
        overlong_by_path[path] = over
        first_line, first_len = over[0]
        longest_line, longest_len = max(over, key=lambda item: item[1])
        if path not in allowlist:
            problems.append(
                f"{path}:{first_line} is {first_len} characters (max {limit}; "
                f"{len(over)} overlong line(s)) -- wrap instead of packing code"
            )
            continue
        allowed_count, allowed_max = allowlist[path]
        if len(over) > allowed_count:
            problems.append(
                f"{path} has {len(over)} line(s) over {limit} characters "
                f"(allowlist allows {allowed_count}; first at line {first_line} with {first_len} chars)"
            )
        if longest_len > allowed_max:
            problems.append(f"{path}:{longest_line} is {longest_len} characters (allowlist max {allowed_max})")
        if len(over) < allowed_count or longest_len < allowed_max:
            problems.append(
                f"C# line-length allowlist for {path} is loose ({allowed_count}:{allowed_max}); "
                f"tighten it to {len(over)}:{longest_len}"
            )

    for path in sorted(allowlist):
        if path not in checked_paths:
            problems.append(f"C# line-length allowlist lists {path}, not a checked tracked .cs file -- remove it")
        elif path not in overlong_by_path:
            problems.append(f"C# line-length allowlist lists {path}, now has no lines over {limit} -- remove it")
    return problems


def load_tracked_cs_texts(root: Path, tracked: list[str]) -> dict[str, str]:
    return {
        path: read_cs_text(root / path)
        for path in tracked
        if is_checked_cs_path(path) and (root / path).is_file()
    }


FIXTURES = {
    "agreeing": (
        ["NavisHelper/Properties/Resources*.resx",
         "NavisHelper.McpServer/Services/ScenarioLibraryService.cs", "docs/"],
        ["NavisHelper/Properties/Resources.resx", "NavisHelper/Properties/Resources.ru.resx",
         "NavisHelper.McpServer/Services/ScenarioLibraryService.cs",
         "docs/reference/README_FULL.md", "scripts/host_command_names_baseline.txt"],
        {"NavisHelper/Properties/Resources.resx": 138006,
         "NavisHelper/Properties/Resources.ru.resx": 165528,
         "NavisHelper.McpServer/Services/ScenarioLibraryService.cs": 110844,
         "docs/reference/README_FULL.md": 81965,
         "scripts/host_command_names_baseline.txt": 2048},
    ),
    "a file grown past the limit unnoticed": (
        ["NavisHelper/Properties/Resources*.resx", "docs/"],
        ["NavisHelper/Properties/Resources.resx", "NavisHelper/Properties/Resources.ru.resx",
         "docs/reference/README_FULL.md", "scripts/host_command_names_baseline.txt"],
        {"NavisHelper/Properties/Resources.resx": 138006,
         "NavisHelper/Properties/Resources.ru.resx": 165528,
         "docs/reference/README_FULL.md": 81965,
         "scripts/host_command_names_baseline.txt": LIMIT + 1024},
    ),
    "a listed file that no longer exists": (
        ["NavisHelper/Properties/Resources*.resx", "NavisHelper/NoSuchFile.cs"],
        ["NavisHelper/Properties/Resources.resx", "NavisHelper/Properties/Resources.ru.resx"],
        {"NavisHelper/Properties/Resources.resx": 138006,
         "NavisHelper/Properties/Resources.ru.resx": 165528},
    ),
    "a listed file back under the limit": (
        ["NavisHelper.McpServer/Services/ScenarioLibraryService.cs"],
        ["NavisHelper.McpServer/Services/ScenarioLibraryService.cs"],
        {"NavisHelper.McpServer/Services/ScenarioLibraryService.cs": 1024},
    ),
    "a directory token covering nothing over the limit": (
        ["docs/"],
        ["docs/reference/README_FULL.md"],
        {"docs/reference/README_FULL.md": 2048},
    ),
    "a directory token naming no tracked directory": (
        ["NavisHelper/NoSuchDir/"],
        [],
        {},
    ),
}

AGENTS_WITHOUT_THE_BULLET = """# Agents

- Files under 80 KB: rewrite freely.
"""


def selftest() -> int:
    cases = [
        ("a tree where the list matches reality", "agreeing", ""),
        ("a file grown past the limit unnoticed", "a file grown past the limit unnoticed",
         "scripts/host_command_names_baseline.txt"),
        ("a listed file that no longer exists", "a listed file that no longer exists",
         "NoSuchFile.cs"),
        ("a listed file back under the limit", "a listed file back under the limit",
         "remove it from the list"),
        ("a directory token covering nothing over the limit",
         "a directory token covering nothing over the limit", "covers no tracked file over"),
        ("a directory token naming no tracked directory",
         "a directory token naming no tracked directory", "NoSuchDir"),
    ]
    failures = 0
    for name, fixture, expected in cases:
        tokens, tracked, sizes = FIXTURES[fixture]
        problems = check(tokens, tracked, sizes, [])
        ok = (not problems) if expected == "" else any(expected in p for p in problems)
        print(f"  {'ok  ' if ok else 'FAIL'}  {name}")
        if not ok:
            failures += 1
            print(f"        expected {expected!r}, got: {problems or '(none)'}")

    eol_cases = [
        # (index eol from `git ls-files --eol`, effective text attribute, collapses?)
        ("lf", "", True),            # text file, git stores LF: one byte per pair
        ("lf", "text=auto", True),   # declared text: still LF in the index
        ("none", "", True),          # no line endings stored: nothing kept double
        ("crlf", "", False),         # stored with CRLF: the pair is two bytes as stored
        ("-text", "-text", False),   # binary content: git converts nothing
        ("lf", "-text", False),      # `licenses/**`-style `-text`: every CRLF byte kept
    ]
    for index_eol, attr, expected in eol_cases:
        got = collapses_crlf(index_eol, attr)
        ok = got == expected
        shown = attr if attr else "(unset)"
        print(f"  {'ok  ' if ok else 'FAIL'}  i/{index_eol} attr/{shown}: "
              f"CRLF counts as {'one byte' if expected else 'two bytes'}")
        if not ok:
            failures += 1
            print(f"        expected {expected}, got {got}")

    tokens, problems = extract_tokens(AGENTS_WITHOUT_THE_BULLET)
    ok = not tokens and any("refuses to pass" in p for p in problems)
    print(f"  {'ok  ' if ok else 'FAIL'}  AGENTS.md with the bullet removed")
    if not ok:
        failures += 1
        print(f"        expected a loud failure, got: {problems or '(none)'}")

    line_2000 = ("var x = 1; " * 200)[:2000]
    line_120 = ("var x = 1; " * 20)[:120]
    line_200, line_201 = "a" * CS_LINE_LIMIT, "a" * (CS_LINE_LIMIT + 1)
    line_240, line_260 = "a" * 240, "a" * 260
    cs_cases = [
        ("2,000-character C# line fails", {"NavisHelper/Packed.cs": line_2000 + "\n"}, {}, "2000 characters"),
        ("120-character C# line passes", {"NavisHelper/Clean.cs": line_120 + "\n"}, {}, ""),
        ("200-character C# line at the limit passes", {"NavisHelper/Boundary.cs": line_200 + "\n"}, {}, ""),
        ("201-character C# line fails", {"NavisHelper/Boundary.cs": line_201 + "\n"}, {}, "201 characters"),
        ("excluded .Designer.cs resource file passes",
         {"NavisHelper/Properties/Resources.Designer.cs": line_2000 + "\n"}, {}, ""),
        ("allowlisted file within count and max_length passes",
         {"NavisHelper/Legacy.cs": line_240 + "\n"}, {"NavisHelper/Legacy.cs": (1, 240)}, ""),
        ("allowlisted file with an extra overlong line fails",
         {"NavisHelper/Legacy.cs": f"{line_240}\n{line_240}\n"}, {"NavisHelper/Legacy.cs": (1, 240)},
         "allowlist allows 1"),
        ("allowlisted file whose existing line grew past max_length fails",
         {"NavisHelper/Legacy.cs": line_260 + "\n"}, {"NavisHelper/Legacy.cs": (1, 240)}, "allowlist max 240"),
        ("loose allowlist entry fails so wrapped lines ratchet down",
         {"NavisHelper/Legacy.cs": line_240 + "\n"}, {"NavisHelper/Legacy.cs": (2, 260)}, "tighten it to 1:240"),
        ("form feed cannot hide an overlong line and uppercase .CS is checked",
         {"NavisHelper/Sneaky.CS": "// " + ("a" * 110) + "\f" + ("b" * 110) + "\n"}, {}, "224 characters"),
        ("stale allowlist entry for a cleaned file fails",
         {"NavisHelper/Legacy.cs": line_120 + "\n"}, {"NavisHelper/Legacy.cs": (1, 240)}, "now has no lines over"),
        ("stale allowlist entry for a missing file fails",
         {"NavisHelper/Clean.cs": line_120 + "\n"}, {"NavisHelper/Deleted.cs": (1, 240)},
         "not a checked tracked .cs file"),
    ]
    for name, cs_texts, allowlist, expected in cs_cases:
        cs_problems = check_cs_line_lengths(cs_texts, allowlist)
        ok = (not cs_problems) if expected == "" else any(expected in p for p in cs_problems)
        print(f"  {'ok  ' if ok else 'FAIL'}  {name}")
        if not ok:
            failures += 1
            print(f"        expected {expected!r}, got: {cs_problems or '(none)'}")

    _, parse_problems = parse_cs_allowlist("NavisHelper/A.cs=1:250\nNavisHelper/A.cs=1:250\nbadline\n")
    ok = len(parse_problems) == 2
    print(f"  {'ok  ' if ok else 'FAIL'}  malformed and duplicate allowlist lines fail loudly")
    if not ok:
        failures += 1
        print(f"        expected 2 parse problems, got: {parse_problems or '(none)'}")

    total = len(cases) + len(eol_cases) + 1 + len(cs_cases) + 1
    print(f"{total - failures} of {total} self-test cases passed")
    return 1 if failures else 0


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--selftest", action="store_true",
                        help="exercise the checker against fixtures and exit")
    args = parser.parse_args(argv)

    if args.selftest:
        return selftest()

    root = repo_root()
    tokens, problems = extract_tokens((root / "AGENTS.md").read_text(encoding="utf-8"))
    tracked, sizes, found = tracked_sizes(root)
    problems = check(tokens, tracked, sizes, problems + found)

    allowlist_path = root / CS_ALLOWLIST_REL
    if not allowlist_path.is_file():
        problems.append(f"{CS_ALLOWLIST_REL.as_posix()} is missing")
        allowlist: dict[str, tuple[int, int]] = {}
    else:
        allowlist, allowlist_problems = parse_cs_allowlist(
            allowlist_path.read_text(encoding="utf-8-sig")
        )
        problems.extend(allowlist_problems)
    cs_texts = load_tracked_cs_texts(root, tracked)
    problems.extend(check_cs_line_lengths(cs_texts, allowlist))

    if problems:
        print("Source-size / C# line-length check failed:")
        for problem in problems:
            print(f"  - {problem}")
        return 1

    over = sum(1 for path in tracked if sizes.get(path, 0) > LIMIT)
    print(f"AGENTS.md's list of files over 80 KB matches the repository: "
          f"{over} tracked file(s) over the {LIMIT}-byte limit, "
          f"covered by {len(tokens)} token(s); "
          f"{len(cs_texts)} tracked .cs file(s) checked against the {CS_LINE_LIMIT}-char line limit "
          f"({len(allowlist)} allowlisted).")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
