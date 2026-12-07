#!/usr/bin/env python3
"""Check or update the generated MCP tool index in docs/NAVISWORKS_MCP_COMMAND_CATALOG.md."""

from __future__ import annotations

import argparse
import re
import sys
from dataclasses import dataclass
from pathlib import Path


BEGIN_MARKER = "<!-- BEGIN GENERATED MCP TOOL INDEX -->"
END_MARKER = "<!-- END GENERATED MCP TOOL INDEX -->"


@dataclass(frozen=True)
class ToolInfo:
    tool_name: str
    method_name: str
    source_path: str
    description: str


def repo_root() -> Path:
    return Path(__file__).resolve().parents[1]


def pascal_to_snake(value: str) -> str:
    value = re.sub(r"(.)([A-Z][a-z]+)", r"\1_\2", value)
    value = re.sub(r"([a-z0-9])([A-Z])", r"\1_\2", value)
    return value.lower()


def unescape_description(value: str) -> str:
    return (
        value.replace(r"\"", '"')
        .replace(r"\\", "\\")
        .replace("|", r"\|")
        .replace("\r", " ")
        .replace("\n", " ")
        .strip()
    )


def extract_tools(root: Path) -> list[ToolInfo]:
    tools_dir = root / "NavisHelper.McpServer" / "Tools"
    if not tools_dir.exists():
        raise FileNotFoundError(f"Tools directory not found: {tools_dir}")

    tools: list[ToolInfo] = []
    method_regex = re.compile(r"\bpublic\s+(?:async\s+)?[\w<>,\[\]\.\s]+\s+(?P<name>[A-Z]\w*)\s*\(")
    literal = r'"(?:\\.|[^"\\])*"'
    description_regex = re.compile(r'\[Description\((?P<text>' + literal + r'(?:\s*\+\s*' + literal + r')*)\)\]')

    # rglob so that moving a tool container into a subdirectory cannot make
    # this catalog silently cover fewer tools while still passing.
    for path in sorted(tools_dir.rglob("*.cs")):
        lines = path.read_text(encoding="utf-8-sig").splitlines()
        index = 0
        while index < len(lines):
            if "[McpServerTool" not in lines[index]:
                index += 1
                continue

            description = ""
            method_name = ""
            for lookahead in range(index + 1, min(index + 30, len(lines))):
                method_match = method_regex.search(lines[lookahead])
                if method_match:
                    method_name = method_match.group("name")
                    break

            if not method_name:
                raise ValueError(f"Could not find public tool method after [McpServerTool] in {path}:{index + 1}")

            description_match = description_regex.search("\n".join(lines[index + 1:lookahead]))
            if description_match:
                parts = re.findall(literal, description_match.group("text"))
                description = unescape_description("".join(part[1:-1] for part in parts))

            relative_path = path.relative_to(root).as_posix()
            tools.append(
                ToolInfo(
                    tool_name=pascal_to_snake(method_name),
                    method_name=method_name,
                    source_path=relative_path,
                    description=description or "(no Description attribute)",
                )
            )
            index = lookahead + 1

    duplicate_names = sorted({tool.tool_name for tool in tools if sum(1 for item in tools if item.tool_name == tool.tool_name) > 1})
    if duplicate_names:
        raise ValueError("Duplicate MCP tool names after snake_case conversion: " + ", ".join(duplicate_names))

    return sorted(tools, key=lambda item: item.tool_name)


def check_documented_tool_counts(root: Path, tool_count: int) -> list[str]:
    # Each pattern identifies one current prose claim. Historical verification
    # snapshots in the READMEs are intentionally outside this check.
    claims = {
        "README.md": [
            (r"The source registers \*\*(\d+) distinct MCP tools\*\*", tool_count),
            (r"from the (\d+) `\[McpServerTool\]` methods", tool_count),
            (r"generated (\d+)-row index", tool_count),
        ],
        "README.ru.md": [
            (r"В исходниках зарегистрировано \*\*(\d+) разн(?:ый|ых) MCP-инструмент(?:а|ов)?\*\*", tool_count),
            (r"из (\d+) метод(?:а|ов) `\[McpServerTool\]`", tool_count),
            (r"индекс из (\d+) строк(?:и)?", tool_count),
        ],
        "docs/MCP_CLIENT_GUIDE.md": [
            (r"The full surface is (\d+) tools and", tool_count),
            (r"^\| unset, or `all` \| (\d+) \|", tool_count),
        ],
        "docs/reference/README_FULL.md": [
            (r"Not required for the (\d+) registered MCP tools", tool_count),
            (r"The current server registers (\d+) tools\.", tool_count),
        ],
        "docs/reference/README_FULL.ru.md": [
            (r"Не требуется для (\d+) зарегистрированн(?:ого|ых) MCP-инструмент(?:а|ов)", tool_count),
            (r"Текущий сервер регистрирует (\d+) инструмент(?:а|ов)?\.", tool_count),
        ],
    }
    errors = []
    for relative_path, patterns in claims.items():
        path = root / relative_path
        content = path.read_text(encoding="utf-8-sig")
        for pattern, expected in patterns:
            matches = list(re.finditer(pattern, content, flags=re.MULTILINE))
            if not matches:
                errors.append(f"{relative_path}:1: missing tool count claim matching {pattern!r}; expected {expected}")
            for match in matches:
                actual = int(match.group(1))
                if actual != expected:
                    line = content.count("\n", 0, match.start()) + 1
                    errors.append(f"{relative_path}:{line}: documented {actual} tools; expected {expected}")
    return errors


REFERENCE_TABLES = ("docs/reference/README_FULL.md", "docs/reference/README_FULL.ru.md")
REFERENCE_ROW = re.compile(r"^\| `([a-z][a-z0-9_]*)` \|")
UNESCAPED_PIPE = re.compile(r"(?<!\\)\|")


def check_reference_tables(root: Path, implemented_names: set[str]) -> list[str]:
    """Every registered tool has exactly one well-formed row in each full reference table."""
    errors = []
    for relative_path in REFERENCE_TABLES:
        content = (root / relative_path).read_text(encoding="utf-8-sig")
        documented: list[str] = []
        for number, line in enumerate(content.splitlines(), start=1):
            match = REFERENCE_ROW.match(line)
            if not match:
                continue
            documented.append(match.group(1))
            # | `name` | description | parameters |  ->  five pieces around the unescaped pipes.
            if len(UNESCAPED_PIPE.split(line.rstrip())) != 5:
                errors.append(f"{relative_path}:{number}: row for {match.group(1)} has an unescaped '|' or a missing cell")
        for name in sorted(implemented_names - set(documented)):
            errors.append(f"{relative_path}:1: no row for implemented MCP tool {name}")
        for name in sorted(set(documented) - implemented_names):
            errors.append(f"{relative_path}:1: row for unknown MCP tool {name}")
        for name in sorted({name for name in documented if documented.count(name) > 1}):
            errors.append(f"{relative_path}:1: more than one row for MCP tool {name}")
    return errors


def render_index(tools: list[ToolInfo]) -> str:
    lines = [
        BEGIN_MARKER,
        "## Generated Implemented MCP Tool Index",
        "",
        "This section is generated from `NavisHelper.McpServer/Tools/*.cs` by `scripts/check_mcp_command_catalog.py --update`.",
        "It prevents the curated Russian command catalog from drifting behind the actual `[McpServerTool]` surface.",
        "",
        "| Tool | C# method | Source | Description |",
        "|---|---|---|---|",
    ]
    for tool in tools:
        lines.append(
            f"| `{tool.tool_name}` | `{tool.method_name}` | `{tool.source_path}` | {tool.description} |"
        )
    lines.extend(["", END_MARKER])
    return "\n".join(lines)


def replace_generated_section(catalog_text: str, generated: str) -> str:
    if BEGIN_MARKER in catalog_text or END_MARKER in catalog_text:
        pattern = re.compile(
            re.escape(BEGIN_MARKER) + r".*?" + re.escape(END_MARKER),
            flags=re.DOTALL,
        )
        return pattern.sub(lambda _match: generated, catalog_text)

    anchor = "\n## Что уже реально подтверждено"
    if anchor in catalog_text:
        return catalog_text.replace(anchor, "\n" + generated + "\n" + anchor, 1)

    return catalog_text.rstrip() + "\n\n" + generated + "\n"


def extract_catalog_tool_names(catalog_text: str) -> set[str]:
    return set(re.findall(r"\|\s*`([a-z][a-z0-9_]*)`\s*\|", catalog_text))


def extract_generated_tool_names(catalog_text: str) -> set[str]:
    if BEGIN_MARKER not in catalog_text or END_MARKER not in catalog_text:
        raise ValueError("Generated MCP tool index markers are missing from the catalog")
    start = catalog_text.index(BEGIN_MARKER)
    end = catalog_text.index(END_MARKER, start)
    return extract_catalog_tool_names(catalog_text[start:end])


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--update", action="store_true", help="rewrite the generated tool index in the catalog")
    args = parser.parse_args(argv)

    root = repo_root()
    catalog_path = root / "docs" / "NAVISWORKS_MCP_COMMAND_CATALOG.md"
    tools = extract_tools(root)
    count_errors = check_documented_tool_counts(root, len(tools))
    count_errors += check_reference_tables(root, {tool.tool_name for tool in tools})
    if count_errors:
        for error in count_errors:
            print(error)
        return 1
    generated = render_index(tools)
    catalog_text = catalog_path.read_text(encoding="utf-8-sig")

    if args.update:
        updated = replace_generated_section(catalog_text, generated)
        if updated != catalog_text:
            catalog_path.write_text(updated, encoding="utf-8", newline="\n")
            print(f"Updated {catalog_path} with {len(tools)} implemented MCP tools.")
        else:
            print(f"{catalog_path} is already up to date with {len(tools)} implemented MCP tools.")
        return 0

    catalog_names = extract_generated_tool_names(catalog_text)
    implemented_names = {tool.tool_name for tool in tools}
    missing = sorted(implemented_names - catalog_names)
    stale = sorted(catalog_names - implemented_names)
    if missing:
        print("Catalog is missing implemented MCP tools:")
        for name in missing:
            print(f"  - {name}")
        print("Run: python scripts/check_mcp_command_catalog.py --update")
        return 1
    if stale:
        print("Generated catalog contains stale MCP tools:")
        for name in stale:
            print(f"  - {name}")
        print("Run: python scripts/check_mcp_command_catalog.py --update")
        return 1

    print(f"Catalog covers all {len(tools)} implemented MCP tools.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
