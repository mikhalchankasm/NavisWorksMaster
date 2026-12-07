"""Curator acceptance test for #830 (post-2.31 audit Z11-02).

docs/MCP_AGENT_SETUP.md groups tools by what they do. The groups must agree with the
[ToolCapabilities] effects the server declares, so a tool that writes files or changes the
document can never again be listed under "Read-Only Workflows".
"""

from __future__ import annotations

import re
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))

import check_mcp_tool_capabilities as capabilities  # noqa: E402

GUIDE = ROOT / "docs" / "MCP_AGENT_SETUP.md"
TOOL = re.compile(r"`([a-z][a-z0-9_]*)`")

# Section title -> the effects a tool listed there may declare.
ALLOWED = {
    "Read-Only Workflows": {"None"},
    "File Exports": {"Files", "LocalState"},
}


def section(text: str, title: str) -> str:
    start = text.index("## " + title + "\n")
    end = text.find("\n## ", start + 3)
    return text[start:end if end >= 0 else len(text)]


def listed_tools(body: str) -> list[str]:
    names: list[str] = []
    for line in body.splitlines():
        if line.startswith("- "):
            names.extend(TOOL.findall(line.split("(")[0]))
    return names


class AgentSetupGuideTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.text = GUIDE.read_text(encoding="utf-8-sig").replace("\r\n", "\n")
        cls.tools = {tool.name: tool for tool in capabilities.extract_tools(ROOT)}

    def test_sections_list_only_tools_with_matching_effects(self) -> None:
        for title, allowed in ALLOWED.items():
            names = listed_tools(section(self.text, title))
            self.assertTrue(names, title + " lists no tools")
            for name in names:
                with self.subTest(section=title, tool=name):
                    self.assertIn(name, self.tools)
                    self.assertLessEqual(set(self.tools[name].effects), allowed)

    # Z11-01: agent instructions never configure every client, and "all" never creates configs.
    def test_agent_instructions_configure_only_the_agent_client(self) -> None:
        for relative in ("docs/prompts/SETUP_PROMPT.md", "docs/prompts/UPDATE_PROMPT.md", "docs/MCP_AGENT_SETUP.md"):
            text = (ROOT / relative).read_text(encoding="utf-8-sig")
            with self.subTest(file=relative):
                self.assertNotRegex(text, r"-ConfigureMcp(?!\s+-Clients)")
        package = (ROOT / "tools" / "package_distribution.ps1").read_text(encoding="utf-8-sig")
        agent = package[package.index("## Agent install from this ZIP"):]
        self.assertRegex(agent, r"-ConfigureMcp -Clients [a-z-]+")
        self.assertNotIn("--clients $Clients --create-missing", package)
        self.assertRegex(package, r'if \(\$Clients -ne "all"\) \{\s*\$configureArgs \+= "--create-missing"')

    def test_every_listed_tool_exists(self) -> None:
        for name in listed_tools(self.text):
            with self.subTest(tool=name):
                self.assertIn(name, self.tools)


if __name__ == "__main__":
    unittest.main()
