"""Resolve repository-relative Markdown links after staging the two distribution doc trees."""

import os
from pathlib import Path
import re
import sys
from urllib.parse import quote, unquote, urlsplit


ROOT = Path(__file__).resolve().parents[1]
LINK = re.compile(r'(?P<open>(?:!?\[[^\]\n]*)?\]\()(?P<path>[^\s()]+)(?P<end>(?:\s+"[^"\n]*")?\))')
FENCE = re.compile(r"^ {0,3}(\x60{3,}|~{3,})")
INLINE = re.compile(r"(\x60+[^\x60]*\x60+)")


def rewrite(tree: Path, commit: str, repo: Path = ROOT) -> None:
    if not re.fullmatch("[0-9a-f]{40}", commit):
        raise ValueError("Expected a full source commit")
    for page in sorted((tree / "docs").glob("*.md")):
        original = repo / ("README.md" if page.name == "PROJECT_README.md" else "docs/" + page.name)
        if not original.is_file():
            continue
        def resolve(match: re.Match) -> str:
            url = urlsplit(match["path"])
            if url.scheme or url.netloc or not url.path or url.path.startswith("/"):
                return match[0]
            target = (original.parent / unquote(url.path)).resolve()
            relative = target.relative_to(repo.resolve())
            if not target.exists():
                raise ValueError(f"Broken source link in {original.name}: {match['path']}")
            local = tree / ("docs/PROJECT_README.md" if relative.as_posix() == "README.md" else relative)
            if local.exists():
                dest = Path(os.path.relpath(local, page.parent)).as_posix()
            elif match["open"].startswith("!"):
                dest = f"https://raw.githubusercontent.com/mikhalchankasm/NavisWorksMaster/{commit}/{relative.as_posix()}"
            else:
                kind = "tree" if target.is_dir() else "blob"
                dest = f"https://github.com/mikhalchankasm/NavisWorksMaster/{kind}/{commit}/{relative.as_posix()}"
            suffix = match["path"][len(url.path):]
            return match["open"] + quote(dest, safe="/:") + suffix + match["end"]

        before = page.read_text(encoding="utf-8")
        chunks = []
        fence = ""
        for line in before.splitlines(keepends=True):
            marker = FENCE.match(line)
            if fence:
                if marker and marker[1].startswith(fence) and not line[marker.end():].strip():
                    fence = ""
            elif marker:
                fence = marker[1]
            elif not line.startswith(("    ", "\t")):
                line = "".join(span if i % 2 else LINK.sub(resolve, span) for i, span in enumerate(INLINE.split(line)))
            chunks.append(line)
        after = "".join(chunks)
        if after != before:
            page.write_text(after, encoding="utf-8")


if __name__ == "__main__":
    package = Path(sys.argv[1]).resolve()
    for root in (package, package / "McpServer"):
        rewrite(root, sys.argv[2])
