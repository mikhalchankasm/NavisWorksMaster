"""Curator acceptance test for #785 item 3: the catalog reads only the tool's own [Description].

A tool method without a method-level [Description] must not borrow the help text of its
first parameter; the catalog shows "(no Description attribute)" for it instead.
"""

from __future__ import annotations

import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))

import check_mcp_command_catalog as catalog  # noqa: E402

SOURCE = '''namespace X;
public sealed class SampleTools
{
    [McpServerTool]
    [Description("Tool one " +
        "wrapped.")]
    public string ToolOne(
        [Description("Parameter help one.")] string a) => a;

    [McpServerTool]
    public string ToolTwo(
        [Description("Parameter help two.")] string b) => b;
}
'''


class CatalogDescriptionTests(unittest.TestCase):
    def _tools(self) -> dict[str, str]:
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            tools = root / "NavisHelper.McpServer" / "Tools"
            tools.mkdir(parents=True)
            (tools / "SampleTools.cs").write_text(SOURCE, encoding="utf-8")
            return {tool.tool_name: tool.description for tool in catalog.extract_tools(root)}

    def test_wrapped_method_description_is_read_whole(self) -> None:
        self.assertEqual(self._tools()["tool_one"], "Tool one wrapped.")

    def test_parameter_help_is_never_the_tool_description(self) -> None:
        self.assertEqual(self._tools()["tool_two"], "(no Description attribute)")


class ReferenceTableTests(unittest.TestCase):
    """#830 (audit Z11-04): every registered tool has one well-formed row in both full references."""

    def _errors(self, english: str, russian: str | None = None) -> list[str]:
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            reference = root / "docs" / "reference"
            reference.mkdir(parents=True)
            (reference / "README_FULL.md").write_text(english, encoding="utf-8")
            (reference / "README_FULL.ru.md").write_text(russian if russian is not None else english, encoding="utf-8")
            return catalog.check_reference_tables(root, {"tool_one", "tool_two"})

    ROWS = "| `tool_one` | One. | <code>a: string</code> [default=\"\"] |\n| `tool_two` | Two. | None. |\n"

    def test_complete_tables_pass(self) -> None:
        self.assertEqual(self._errors(self.ROWS), [])

    def test_missing_row_is_reported_per_language(self) -> None:
        errors = self._errors(self.ROWS, "| `tool_one` | Один. | None. |\n")
        self.assertEqual(len(errors), 1)
        self.assertIn("README_FULL.ru.md", errors[0])
        self.assertIn("tool_two", errors[0])

    def test_unknown_and_duplicate_rows_are_reported(self) -> None:
        errors = self._errors(self.ROWS + "| `tool_two` | Again. | None. |\n| `tool_old` | Gone. | None. |\n", self.ROWS)
        self.assertTrue(any("unknown MCP tool tool_old" in error for error in errors))
        self.assertTrue(any("more than one row for MCP tool tool_two" in error for error in errors))

    def test_unescaped_pipe_in_a_default_breaks_the_row(self) -> None:
        broken = self.ROWS.replace('[default=""]', "[default=\"{index|zeroPad:3}\"]")
        self.assertNotEqual(broken, self.ROWS)
        self.assertTrue(any("unescaped" in error for error in self._errors(broken)))
        escaped = self.ROWS.replace('[default=""]', "[default=\"{index\\|zeroPad:3}\"]")
        self.assertEqual(self._errors(escaped), [])

    def test_repository_tables_cover_every_tool(self) -> None:
        names = {tool.tool_name for tool in catalog.extract_tools(ROOT)}
        self.assertEqual(catalog.check_reference_tables(ROOT, names), [])


if __name__ == "__main__":
    unittest.main()
