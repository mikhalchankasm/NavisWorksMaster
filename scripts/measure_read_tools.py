#!/usr/bin/env python3
"""Measure read-tool latency or response sizes on a live Navisworks.

"The table" (39 rows) was measured once, on 2026-09-20, by one-off harnesses that
were never committed. This script makes it re-runnable:

* ``--plan`` prints the planned calls as JSON -- one entry per table row, in the
  table's order, each ``{"group", "tool", "case", "arguments"}``. It needs no
  Navisworks and no MCP server. Argument values that exist only at run time are
  placeholders written as strings starting with ``$`` (for example ``$ROOT_HANDLE``
  or ``$ZONE_MIN``); every tool with an ``apply`` parameter passes ``apply: false``.
* Without ``--plan`` the script starts Navisworks on ``--model`` with
  ``start_navisworks`` (``--navisworks-version``), records the host's plugin
  identity (``pluginAssemblyLength`` / ``pluginAssemblyLastWriteUtc``), resolves
  the run-time placeholders, calls every planned row twice, writes one JSON line
  per call to ``--out`` and prints a Markdown table with the doc's columns:
  group, tool (with case), status, first (host ms), warm (host ms), warm (wall ms).
* ``--sizes`` instead calls every read-only tool once at default arguments and
  once at maximum limits, records ``response_bytes`` from the timing envelope,
  and prints tool, case, status, response bytes, budget, and host ms. The budget
  is 84,000 bytes. ``--plan --sizes`` prints this separate plan without a host.
  Size mode selects the root before measurement and resolves ``$SCENARIO_ID``
  from the first saved scenario (or a fixed missing ID) and
  ``$NO_SUCH_OPERATION`` to a fixed missing operation ID.

Placeholder resolution, in order:

* ``$ROOT_NAME``   -- display name of the first ``list_root_items`` item;
* ``$ROOT_HANDLE`` -- the match handle for that root from ``find_root_items_by_name``;
* ``$PATH_2`` / ``$PATH_7`` -- model-tree paths two and seven levels deep, found by
  descending with ``list_item_children`` from that root (fewer levels if the tree
  is shallower; the run says so and uses the deepest path it reached);
* ``$CHILD_NAME``  -- display name of the item at ``$PATH_2`` (the select_by_search row
  selects that item under the root);
* ``$ZONE_MIN`` / ``$ZONE_MAX`` -- a 200-unit cube centred on the root's bounding box,
  read from ``selection_status`` with the root selected and ``includeBoundingBox``.

Selection order follows the table: the zone resolution selects the root and the
selection is cleared again before the measured rows, so the
``selection_status (empty selection)`` row really sees an empty selection; the
measured ``select_items`` row then establishes the table's "one root item
selected" invariant for the selection rows that follow.

The run fails closed: it refuses to start unless it has ruled out an
already-running ``Roamer.exe`` — when the ``tasklist`` check cannot run at all,
the run stops before starting anything and says why. Once ``start_navisworks``
has returned a ready host, that host is closed with ``close_navisworks``
``mode=discard`` from a ``finally`` block (the document is never saved), so a
failure in placeholder resolution, ``--out`` or serialization still closes what
this run started. Standard library only, plus ``McpClient`` from
``scripts/navishelper_mcp_smoke.py`` (this checkout's built MCP server over stdio).
"""

from __future__ import annotations

import argparse
import json
import shutil
import subprocess
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from navishelper_mcp_smoke import McpClient  # noqa: E402

DEFAULT_NAVISWORKS_VERSION = "2027"
DEFAULT_OUT = "read_tools_latency.jsonl"

# The zone row of the table: "200-unit cube" around the root's bounding-box centre.
ZONE_HALF_EXTENT = 100.0
# The deepest path the table drives (its "7-level path" row); the root itself is level 1.
PATH_7_STEPS = 6
# A name that cannot exist as an item display name; select_by_search with
# replaceSelection=true and zero matches clears the selection (CopyFrom of an
# empty collection). There is no dedicated clear-selection tool.
NO_SUCH_ITEM_NAME = "NAVISHELPER-T34-NO-SUCH-ITEM-NAME-c1a97f2e"
# One tool call may legitimately take tens of seconds (a launch, a capped spatial
# scan); the per-request timeout is well above the server's own 10-second budget.
CALL_TIMEOUT_SECONDS = 300
SIZE_MAX_LIMIT = 1_000_000
RESPONSE_BUDGET_BYTES = 84_000

# One entry per row of "The table" in docs/MCP_TOOL_BASELINE.md, in the table's
# order. "case" is the row's text after the tool name, empty when there is none.
# Placeholders are strings starting with "$" and are resolved at run time.
PLAN = [
    {"group": "diagnostics", "tool": "host_status", "case": "", "arguments": {}},
    {"group": "diagnostics", "tool": "mcp_health_check", "case": "", "arguments": {"rootItemLimit": 10}},
    {"group": "diagnostics", "tool": "mcp_diagnostics", "case": "", "arguments": {}},
    {"group": "diagnostics", "tool": "mcp_error_contract", "case": "", "arguments": {}},
    {"group": "diagnostics", "tool": "mcp_recent_calls", "case": "", "arguments": {}},
    {"group": "diagnostics", "tool": "list_navisworks_hosts", "case": "", "arguments": {}},
    {"group": "diagnostics", "tool": "list_recent_navisworks_files", "case": "", "arguments": {}},
    {"group": "query", "tool": "active_model_context", "case": "", "arguments": {"rootItemLimit": 100, "includeSavedItemsSummary": True}},
    {"group": "query", "tool": "list_root_items", "case": "", "arguments": {"limit": 1000, "includeAliases": False}},
    {"group": "query", "tool": "find_root_items_by_name", "case": "", "arguments": {"names": ["$ROOT_NAME"], "comparison": "equals", "previewLimit": 10}},
    {"group": "query", "tool": "list_item_children", "case": "(2-level path)", "arguments": {"parentPath": "$PATH_2", "limit": 200}},
    {"group": "query", "tool": "list_item_children", "case": "(7-level path)", "arguments": {"parentPath": "$PATH_7", "limit": 200}},
    {"group": "query", "tool": "find_items", "case": "whole_model, all, countOnly", "arguments": {"query": "$ROOT_NAME", "comparison": "equals", "matchDepth": "all", "countOnly": True}},
    {"group": "query", "tool": "find_items", "case": "scoped, all, countOnly", "arguments": {"query": "$ROOT_NAME", "comparison": "equals", "scope": "under_handle", "scopeHandle": "$ROOT_HANDLE", "matchDepth": "all", "countOnly": True}},
    {"group": "query", "tool": "find_items", "case": "scoped, first", "arguments": {"query": "$ROOT_NAME", "comparison": "equals", "scope": "under_handle", "scopeHandle": "$ROOT_HANDLE", "matchDepth": "first", "previewLimit": 10}},
    {"group": "query", "tool": "find_items_by_bbox", "case": "200³ zone, 100k scan cap", "arguments": {"min": "$ZONE_MIN", "max": "$ZONE_MAX", "maxScannedItems": 100000}},
    {"group": "selection", "tool": "selection_status", "case": "(empty selection)", "arguments": {"includeBoundingBox": True}},
    {"group": "selection", "tool": "select_items", "case": "", "arguments": {"matchHandles": ["$ROOT_HANDLE"]}},
    {"group": "selection", "tool": "selection_status", "case": "(1 item, with bbox)", "arguments": {"includeBoundingBox": True}},
    {"group": "selection", "tool": "selected_items_preview", "case": "", "arguments": {"limit": 20, "includeBoundingBoxes": False}},
    {"group": "selection", "tool": "selected_items_tree", "case": "", "arguments": {"maxItems": 10000, "format": "tree", "includeBoundingBoxes": False}},
    {"group": "selection", "tool": "selected_items_ancestry", "case": "", "arguments": {"limit": 20, "includeBoundingBoxes": False}},
    {"group": "selection", "tool": "selection_copy_names", "case": "", "arguments": {"limit": 10000, "includePaths": False, "includeSourceFiles": False}},
    {"group": "selection", "tool": "select_by_search", "case": "descendants_of", "arguments": {"conditions": [{"category": "Item", "property": "Name", "operator": "equals", "value": "$CHILD_NAME"}], "scope": "descendants_of", "parentConditions": [{"category": "Item", "property": "Name", "operator": "equals", "value": "$ROOT_NAME"}], "replaceSelection": True}},
    {"group": "reports", "tool": "selection_distinct_property_values", "case": "", "arguments": {"itemLimit": 100, "valueLimit": 1000}},
    {"group": "reports", "tool": "selection_property_report", "case": "", "arguments": {"itemLimit": 100, "propertyLimitPerItem": 1000, "rowLimit": 10000}},
    {"group": "properties", "tool": "item_properties_by_handle", "case": "", "arguments": {"matchHandles": ["$ROOT_HANDLE"], "itemLimit": 5, "propertyLimit": 50}},
    {"group": "view", "tool": "current_viewpoint_info", "case": "", "arguments": {}},
    {"group": "view", "tool": "list_saved_viewpoints", "case": "", "arguments": {"limit": 200}},
    {"group": "view", "tool": "zoom_to_selection", "case": "", "arguments": {}},
    {"group": "view", "tool": "focus_on_selection", "case": "", "arguments": {}},
    {"group": "view", "tool": "fit_all", "case": "", "arguments": {}},
    {"group": "sections", "tool": "get_current_section_box", "case": "", "arguments": {}},
    {"group": "sets", "tool": "list_selection_sets", "case": "", "arguments": {"limit": 200}},
    {"group": "scenarios", "tool": "list_scenarios", "case": "", "arguments": {}},
    {"group": "scenarios", "tool": "scenario_capabilities", "case": "", "arguments": {}},
    {"group": "clash", "tool": "clash_bbox_pair_plan", "case": "sourceMode=selection", "arguments": {"sourceMode": "selection", "apply": False}},
    {"group": "visibility", "tool": "hide_selected", "case": "apply=false", "arguments": {"apply": False}},
    {"group": "visibility", "tool": "show_all", "case": "", "arguments": {"apply": False}},
]


# Subject arguments and size knobs for the readOnlyHint tools. The host clamps
# numeric limits; tools without size knobs still get both cases for comparison.
SIZE_PLAN = [
    {"tool": tool, "case": case, "arguments": {
        **subject,
        **({knob: True if knob.startswith("include") else SIZE_MAX_LIMIT
            for knob in knobs.split()} if case == "max" else {}),
        **({"format": "flat"} if tool == "selected_items_tree" and case == "max" else {}),
        # TimeLiner rejects limits above 200 instead of clamping them.
        **({"limit": 200} if tool == "timeliner_list_tasks" and case == "max" else {}),
        **({"limit": 100, "includeVariables": True} if tool == "quantification_list_items" and case == "max" else {}),
        **({"limit": 100} if tool == "animator_list_scenes" and case == "max" else {}),
    }}
    for tool, subject, knobs in [
        ("active_model_context", {}, "rootItemLimit includeRootAliases includeSavedItemsSummary"),
        ("background_job_status", {"operationId": "$NO_SUCH_OPERATION"}, ""),
        ("clash_list_clusters", {}, "limit previewRowsPerCluster maxResults includeAllStatuses includeIgnored"),
        ("clash_list_results", {}, "limit includeAllStatuses includeItemNames includeItemPaths includeAssignedTo includeComments includeIgnored"),
        ("clash_list_tests", {}, "limit includeStatusCounts includeSummaryMetrics"),
        ("clash_report_status", {}, ""),
        ("clash_root_matrix", {}, "limit includeAllStatuses"),
        ("clash_run_status", {"operationId": "$NO_SUCH_OPERATION"}, ""),
        ("current_viewpoint_info", {}, ""),
        ("datasmith_export_status", {"operationId": "$NO_SUCH_OPERATION"}, ""),
        ("fbx_export_status", {"operationId": "$NO_SUCH_OPERATION"}, ""),
        ("find_duplicate_geometry", {"matchHandles": ["$ROOT_HANDLE"]}, "maxGroups previewPerGroup"),
        ("find_items", {"query": "$ROOT_NAME", "comparison": "equals"}, "previewLimit"),
        ("find_items_by_bbox", {"min": "$ZONE_MIN", "max": "$ZONE_MAX"},
         "maxScannedItems maxResults previewLimit includeHidden includeContainers"),
        ("find_items_status", {"operationId": "$NO_SUCH_OPERATION"}, ""),
        ("find_root_items_by_name", {"names": ["$ROOT_NAME"]}, "previewLimit"),
        ("get_current_section_box", {}, ""),
        ("get_item_texture_mapping", {"matchHandles": ["$ROOT_HANDLE"]}, "maxItems"),
        ("get_scenario", {"scenarioId": "$SCENARIO_ID"}, ""),
        ("get_view_display_settings", {}, ""),
        ("host_status", {}, ""),
        ("item_appearance", {"matchHandles": ["$ROOT_HANDLE"]}, "maxItems"),
        ("item_properties_by_handle", {"matchHandles": ["$ROOT_HANDLE"]}, "itemLimit propertyLimit includeInternalNames"),
        ("last_operation_status", {}, ""),
        ("list_item_children", {"parentPath": "$PATH_2"}, "limit includeHidden"),
        ("measure_points", {"operation": "distance", "points": [[0, 0, 0], [1, 0, 0]]}, ""),
        ("find_navisworks_action", {"query": "reset"}, ""),
        ("list_navisworks_hosts", {}, ""),
        ("list_recent_navisworks_files", {}, "limit"),
        ("list_root_items", {}, "limit includeAliases"),
        ("list_saved_viewpoints", {}, "limit includeItemIds"),
        ("list_scenarios", {}, "limit"),
        ("list_selection_sets", {}, "limit includeItemIds"),
        ("match_handle_items", {"matchHandle": "$ROOT_HANDLE"}, "limit includePaths includeSourceFiles"),
        ("measure_min_distance", {"matchHandleA": "$ROOT_HANDLE", "matchHandleB": "$ROOT_HANDLE"}, ""),
        ("mcp_diagnostics", {}, ""),
        ("mcp_error_contract", {}, ""),
        ("mcp_health_check", {}, "rootItemLimit includeViewpointCheck"),
        ("mcp_recent_calls", {}, "lineCount"),
        ("resolve_scenario", {"scenarioId": "$SCENARIO_ID"}, ""),
        ("save_document_status", {"operationId": "$NO_SUCH_OPERATION"}, ""),
        ("scenario_capabilities", {}, ""),
        ("selected_items_ancestry", {}, "limit includeBoundingBoxes"),
        ("selected_items_preview", {}, "limit includeBoundingBoxes"),
        ("selected_items_tree", {}, "maxItems includeBoundingBoxes"),
        ("selection_copy_names", {}, "limit includePaths includeSourceFiles"),
        ("selection_distinct_property_values", {}, "itemLimit valueLimit includeEmptyValues"),
        ("selection_property_report", {}, "itemLimit propertyLimitPerItem rowLimit includeInternalNames includeEmptyValues"),
        ("selection_status", {}, "includeBoundingBox"),
        ("timeliner_list_tasks", {}, ""),
        ("quantification_list_items", {}, ""),
        ("animator_list_scenes", {}, ""),
        ("world_markers_list", {}, ""),
    ]
    for case in ("default", "max")
]


def pick(payload, *names):
    """First non-None value among the given keys, tolerating casing drift."""
    if not isinstance(payload, dict):
        return None
    for name in names:
        if payload.get(name) is not None:
            return payload[name]
    return None


def utc_now_iso() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds")


def roamer_running():
    """True/False on Windows, None when the check cannot run."""
    if sys.platform != "win32":
        return None
    # Resolve tasklist explicitly: CreateProcess would still find a System32
    # tasklist through its own search order even with an empty PATH, and that
    # must not turn an unrunnable check into a silent pass.
    tasklist = shutil.which("tasklist")
    if tasklist is None:
        return None
    try:
        result = subprocess.run(
            [tasklist, "/FI", "IMAGENAME eq Roamer.exe", "/FO", "CSV", "/NH"],
            capture_output=True, text=True, errors="replace",
        )
    except OSError:
        return None
    if result.returncode != 0:
        return None
    return "roamer.exe" in result.stdout.lower()


def timed_call(client, tool, arguments, timeout=CALL_TIMEOUT_SECONDS):
    """One tools/call with the timing envelope and the client wall clock recorded.

    Uses the raw request rather than McpClient.call_tool so a failing call still
    yields its navishelper_timing (call_tool raises before the caller can read
    it). A top-level JSON-RPC ``error`` object is a failure too, recorded as
    ``status: "error"`` with its message, not as ``unknown``.
    """
    started_at = utc_now_iso()
    started = time.perf_counter()
    try:
        response = client.request(
            "tools/call", {"name": tool, "arguments": arguments}, timeout=timeout)
    except Exception as exc:  # transport failure, timeout, or server exit
        wall_ms = round((time.perf_counter() - started) * 1000, 1)
        return {
            "status": "client_error", "elapsedMs": None, "wallMs": wall_ms,
            "toolOk": None, "errorCode": None, "message": f"{type(exc).__name__}: {exc}",
            "startedAtUtc": started_at, "responseBytes": None,
        }
    wall_ms = round((time.perf_counter() - started) * 1000, 1)

    rpc_error = response.get("error")
    if rpc_error is not None:
        message = pick(rpc_error, "message")
        return {
            "status": "error", "elapsedMs": None, "wallMs": wall_ms,
            "toolOk": None, "errorCode": pick(rpc_error, "code"),
            "message": (str(message) if message is not None
                        else json.dumps(rpc_error, ensure_ascii=False))[:500],
            "startedAtUtc": started_at, "responseBytes": None,
        }

    result = response.get("result") or {}
    timing = None
    meta = result.get("_meta") or result.get("meta") or {}
    if isinstance(meta, dict):
        timing = meta.get("navishelper_timing")
    payload = None
    content = result.get("content") or []
    if content and isinstance(content[0], dict):
        try:
            payload = json.loads(content[0].get("text", ""))
        except (ValueError, TypeError):
            payload = None
    if timing is None and isinstance(payload, dict):
        timing = payload.get("navishelper_timing")
    timing = timing if isinstance(timing, dict) else {}

    message = None
    if result.get("isError"):
        message = (content[0].get("text", "") if content and isinstance(content[0], dict) else "")[:500]
    return {
        "status": timing.get("status") or ("error" if result.get("isError") else "unknown"),
        "elapsedMs": timing.get("elapsed_ms"),
        "responseBytes": timing.get("response_bytes"),
        "wallMs": wall_ms,
        "toolOk": timing.get("tool_ok"),
        "errorCode": timing.get("tool_error_code"),
        "message": message,
        "startedAtUtc": started_at,
    }


def resolve_arguments(value, values):
    """Replace "$PLACEHOLDER" strings anywhere in the argument structure."""
    if isinstance(value, str):
        if value.startswith("$"):
            key = value[1:]
            if key not in values:
                raise RuntimeError(f"Unknown placeholder ${key} in the plan.")
            return values[key]
        return value
    if isinstance(value, list):
        return [resolve_arguments(item, values) for item in value]
    if isinstance(value, dict):
        return {key: resolve_arguments(item, values) for key, item in value.items()}
    return value


def descend_paths(client, root_path, notes):
    """Paths below the root, one list_item_children descent per level."""
    paths = {}
    names = {}
    current = root_path
    for step in range(1, PATH_7_STEPS + 1):
        children = client.call_tool(
            "list_item_children", {"parentPath": current, "limit": 200})
        items = pick(children, "children", "Children") or []
        if not items:
            break
        first = items[0]
        current = pick(first, "path", "Path")
        if not current:
            raise RuntimeError(f"list_item_children returned a child without a path: {first}")
        paths[step + 1] = current  # the root itself is level 1
        names[step + 1] = pick(first, "displayName", "DisplayName", "display_name")
    deepest = max(paths) if paths else 1
    if 7 not in paths:
        notes.append(
            f"the model tree under the first root is only {deepest} level(s) deep; "
            f"$PATH_7 fell back to the depth-{deepest} path")
    return paths, names


def resolve_placeholders(client, notes):
    """Resolve every run-time placeholder the plan refers to."""
    values = {}

    roots = client.call_tool("list_root_items", {"limit": 1000, "includeAliases": False})
    items = pick(roots, "items", "Items") or []
    if not items:
        raise RuntimeError("list_root_items returned no items; nothing to measure against.")
    root = items[0]
    root_name = pick(root, "displayName", "DisplayName", "display_name") \
        or pick(root, "fileName", "FileName", "file_name") \
        or pick(root, "path", "Path")
    if not root_name:
        raise RuntimeError(f"the first root item carries no usable name: {root}")
    values["ROOT_NAME"] = root_name

    found = client.call_tool(
        "find_root_items_by_name",
        {"names": [root_name], "comparison": "equals", "previewLimit": 10})
    results = pick(found, "results", "Results") or []
    matches = results[0].get("matches", []) if results and isinstance(results[0], dict) else []
    root_handle = matches[0].get("matchHandle") if matches and isinstance(matches[0], dict) else None
    if not root_handle:
        raise RuntimeError(
            f"find_root_items_by_name returned no match handle for {root_name!r}: {found}")
    root_handle_items = matches[0].get("itemCount", matches[0].get("item_count"))
    if root_handle_items != 1:
        notes.append(
            f"the handle for {root_name!r} holds {root_handle_items} items; "
            "the '1 item' selection rows will measure that many")
    values["ROOT_HANDLE"] = root_handle

    paths, names = descend_paths(client, pick(root, "path", "Path") or root_name, notes)
    if 2 not in paths:
        raise RuntimeError(
            "the first root item has no children, so no 2-level path exists; "
            "the table cannot be re-run on this model as written")
    values["PATH_2"] = paths[2]
    values["PATH_7"] = paths.get(7, paths[max(paths)])
    if 2 not in names or not names[2]:
        raise RuntimeError(f"the item at {paths[2]} has no display name for $CHILD_NAME.")
    values["CHILD_NAME"] = names[2]

    # The zone: 200-unit cube centred on the root's bounding box. Reading it
    # needs the root selected; the selection is cleared again right after.
    selected = client.call_tool("select_items", {"matchHandles": [root_handle]})
    selected_count = pick(selected, "selectedItemCount", "selected_item_count")
    if not selected_count:
        raise RuntimeError(f"select_items did not select the root: {selected}")
    status = client.call_tool("selection_status", {"includeBoundingBox": True})
    box = pick(status, "boundingBox", "bounding_box", "BoundingBox") or {}
    center = pick(box, "center", "Center") or {}
    cx, cy, cz = (pick(center, "x", "X"), pick(center, "y", "Y"), pick(center, "z", "Z"))
    if cx is None or cy is None or cz is None:
        raise RuntimeError(f"selection_status returned no bounding-box centre: {status}")
    values["ZONE_MIN"] = {"x": cx - ZONE_HALF_EXTENT, "y": cy - ZONE_HALF_EXTENT, "z": cz - ZONE_HALF_EXTENT}
    values["ZONE_MAX"] = {"x": cx + ZONE_HALF_EXTENT, "y": cy + ZONE_HALF_EXTENT, "z": cz + ZONE_HALF_EXTENT}

    # No dedicated clear-selection tool exists; a whole-model search that matches
    # nothing replaces the selection with an empty collection.
    client.call_tool("select_by_search", {
        "conditions": [{"category": "Item", "property": "Name", "operator": "equals", "value": NO_SUCH_ITEM_NAME}],
        "scope": "whole_model",
        "replaceSelection": True,
    })
    cleared = client.call_tool("selection_status", {"includeBoundingBox": False})
    cleared_count = pick(cleared, "selectedItemCount", "selected_item_count")
    if cleared_count:
        raise RuntimeError(
            f"clearing the selection left {cleared_count} item(s) selected; "
            "the (empty selection) row would not be honest")

    return values


def row_status(calls):
    """The doc's status column, without the refusal-reads-as-success trap."""
    statuses = []
    for call in calls:
        if call["status"] == "ok" and call["toolOk"] is False and call["errorCode"]:
            statuses.append(f"refused:{call['errorCode']}")
        else:
            statuses.append(str(call["status"]))
    distinct = list(dict.fromkeys(statuses))
    return "+".join(distinct)


def print_markdown_table(rows):
    header = ("group", "tool", "status", "first (host ms)", "warm (host ms)", "warm (wall ms)")
    print()
    print("| " + " | ".join(header) + " |")
    print("| " + " | ".join("---" for _ in header) + " |")
    for entry, calls in rows:
        label = f"`{entry['tool']}`" + (f" {entry['case']}" if entry["case"] else "")
        first = calls[0]["elapsedMs"]
        warm = calls[1]["elapsedMs"]
        warm_wall = calls[1]["wallMs"]
        print(f"| {entry['group']} | {label} | {row_status(calls)} | {first} | {warm} | {warm_wall} |")


def print_size_table(rows):
    header = ("tool", "case", "status", "response bytes", "budget", "host ms")
    print()
    print("| " + " | ".join(header) + " |")
    print("| " + " | ".join("---" for _ in header) + " |")
    for entry, record in rows:
        size = record["responseBytes"]
        budget = "unknown" if size is None else (
            "over" if size > RESPONSE_BUDGET_BYTES else "within")
        print(f"| `{entry['tool']}` | {entry['case']} | {row_status([record])} | "
              f"{size} | {budget} | {record['elapsedMs']} |")


def run_measurements(args):
    sizes = getattr(args, "sizes", False)
    plan = SIZE_PLAN if sizes else PLAN
    call_numbers = (1,) if sizes else (1, 2)
    running = roamer_running()
    if running is None:
        print(
            "refusing to run: could not check for an already-running Roamer.exe "
            "(tasklist is missing, failed, or this is not Windows). This run "
            "would close Navisworks with close_navisworks mode=discard, so it "
            "must first rule out a host it did not start; failing closed.",
            file=sys.stderr,
        )
        return 2
    if running:
        print(
            "refusing to start: a Roamer.exe process is already running. "
            "Close it (or let it be measured, not launched) and re-run.",
            file=sys.stderr,
        )
        return 2

    repo_root = Path(__file__).resolve().parents[1]
    notes = []
    client = McpClient(repo_root)
    host_started = False
    try:
        client.initialize()

        started = client.call_tool("start_navisworks", {
            "navisworksVersion": args.navisworks_version,
            "filePath": args.model,
            "waitForHost": True,
        })
        outcome = pick(started, "outcome")
        if outcome != "host_ready":
            raise RuntimeError(
                f"start_navisworks did not reach host_ready (outcome={outcome!r}, "
                f"failureReason={pick(started, 'failureReason')!r})")
        host_started = True

        host_status = client.call_tool("host_status", {})
        plugin = {
            "pluginAssemblyLength": pick(host_status, "pluginAssemblyLength", "plugin_assembly_length"),
            "pluginAssemblyLastWriteUtc": pick(host_status, "pluginAssemblyLastWriteUtc", "plugin_assembly_last_write_utc"),
        }

        values = resolve_placeholders(client, notes)
        if sizes:
            values["NO_SUCH_OPERATION"] = "navishelper-427-no-such-operation"
            scenarios = client.call_tool("list_scenarios", {})
            items = pick(scenarios, "scenarios", "Scenarios") or []
            # ScenarioListResponse.Scenarios contains ScenarioListItem.ScenarioId.
            values["SCENARIO_ID"] = (
                pick(items[0], "scenario_id", "scenarioId", "ScenarioId") if items else None
            ) or "00000000-0000-0000-0000-000000000427"
            selected = client.call_tool("select_items", {"matchHandles": [values["ROOT_HANDLE"]]})
            if not pick(selected, "selectedItemCount", "selected_item_count"):
                raise RuntimeError(f"select_items did not select the root: {selected}")

        with open(args.out, "w", encoding="utf-8", newline="\n") as out:
            header = {
                "kind": "run",
                "startedAtUtc": utc_now_iso(),
                "model": args.model,
                "navisworksVersion": args.navisworks_version,
                "startOutcome": outcome,
                "startupElapsedMs": pick(started, "startupElapsedMs", "startup_elapsed_ms"),
                "elapsedMs": pick(started, "elapsedMs"),
                **plugin,
                "placeholders": values,
                "notes": notes,
                "columns": ["kind", "index", "call", "group", "tool", "case",
                            "arguments", "status", "elapsedMs", "wallMs", "toolOk",
                            "errorCode", "message", "startedAtUtc", "responseBytes"],
            }
            out.write(json.dumps(header, ensure_ascii=False) + "\n")

            rows = []
            for index, entry in enumerate(plan, start=1):
                arguments = resolve_arguments(entry["arguments"], values)
                calls = []
                for call_number in call_numbers:
                    record = timed_call(client, entry["tool"], arguments)
                    record.update({
                        "kind": "call", "index": index, "call": call_number,
                        "group": entry.get("group", ""), "tool": entry["tool"],
                        "case": entry["case"], "arguments": arguments,
                    })
                    out.write(json.dumps(record, ensure_ascii=False) + "\n")
                    out.flush()
                    calls.append(record)
                rows.append((entry, calls[0] if sizes else calls))

        print(f"wrote {len(call_numbers) * len(plan) + 2} lines to {args.out}")
        print(f"model: {args.model}")
        print(f"start outcome: {outcome} "
              f"(startup {pick(started, 'startupElapsedMs', 'startup_elapsed_ms')} ms)")
        print(f"plugin: length {plugin['pluginAssemblyLength']}, "
              f"lastWriteUtc {plugin['pluginAssemblyLastWriteUtc']}")
        for note in notes:
            print(f"note: {note}")
        if sizes:
            print_size_table(rows)
        else:
            print_markdown_table(rows)
        return 0
    finally:
        # Once start_navisworks reported host_ready this run owns a Navisworks:
        # whatever failed above (placeholders, --out, serialization), close it
        # with mode=discard — it must not outlive the run, nor ever be saved.
        if host_started:
            close_record = timed_call(client, "close_navisworks",
                                      {"mode": "discard", "apply": True, "confirmClose": True})
            close_record.update({"kind": "close", "tool": "close_navisworks"})
            try:
                with open(args.out, "a", encoding="utf-8", newline="\n") as out:
                    out.write(json.dumps(close_record, ensure_ascii=False) + "\n")
            except OSError as exc:
                print(f"could not append the close record to {args.out} ({exc}): "
                      f"{json.dumps(close_record, ensure_ascii=False)}",
                      file=sys.stderr)
        client.close()


def main(argv=None):
    # A Windows console pipe may default to a legacy code page; every printed
    # character here (³, Cyrillic names) must survive the trip.
    try:
        sys.stdout.reconfigure(encoding="utf-8")
        sys.stderr.reconfigure(encoding="utf-8")
    except (AttributeError, ValueError, OSError):
        pass

    parser = argparse.ArgumentParser(
        description="Measure the baseline latency table or, with --sizes, read-only MCP response sizes.",
        epilog="With --plan no Navisworks is started and no MCP server is contacted: "
               "the plan prints and the process exits. Without --plan a Navisworks is "
               "launched on --model, placeholders ($ROOT_HANDLE, $PATH_2, $PATH_7, "
               "$ZONE_MIN, ...) are resolved against that document, every latency row "
               "is called twice (each size case once with --sizes), the per-call "
               "records go to --out as JSONL, and a latency or size Markdown table "
               "is printed. Size mode selects the root and compares response bytes "
               "with the 84,000-byte budget. The document is "
               "closed with mode=discard and never saved.")
    parser.add_argument("--plan", action="store_true",
                        help="print the planned calls as JSON (one entry per table row, in the table's order) and exit")
    parser.add_argument("--sizes", action="store_true",
                        help="measure every read-only tool at default and maximum limits; use with --plan to print size calls")
    parser.add_argument("--model",
                        help="model file to open; required unless --plan")
    parser.add_argument("--navisworks-version", default=DEFAULT_NAVISWORKS_VERSION,
                        help=f"Navisworks Manage version to start (default: {DEFAULT_NAVISWORKS_VERSION})")
    parser.add_argument("--out", default=DEFAULT_OUT,
                        help=f"JSONL output file, one line per call (default: {DEFAULT_OUT})")
    args = parser.parse_args(argv)

    if args.plan:
        print(json.dumps(SIZE_PLAN if args.sizes else PLAN, indent=2))
        return 0
    if not args.model:
        parser.error("--model is required unless --plan")

    return run_measurements(args)


if __name__ == "__main__":
    raise SystemExit(main())
