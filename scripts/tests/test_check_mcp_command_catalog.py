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


if __name__ == "__main__":
    unittest.main()
