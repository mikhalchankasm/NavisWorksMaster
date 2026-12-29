# NavisHelper MCP Client Guide

This guide is for MCP clients such as Claude Code. It describes the safe default workflow for large Navisworks models.

For exact input/output fields of Clash Detective MCP tools, see [MCP_TOOL_CONTRACTS.md](MCP_TOOL_CONTRACTS.md).

Pass `--read-only` in the client's MCP server configuration to hide and refuse tools that can change state.
A value is optional: `--read-only=false`, or `false` as the next argument (`["--read-only", "false"]`), leaves
the tools available. `NAVISHELPER_MCP_READ_ONLY=true` still turns the mode on.
An unclear value, such as `--read-only=ture`, stops the server with a message on stderr instead of leaving it writable.

For navigation, preview `required_items(operation="set")` or `operation="clear"` on the selection.
All instances of selected items are affected. Only use `reset_all` for an explicit document-wide reset.
Review the scope and repeat with `apply=true` on the same host and unchanged selection. This does not reveal hidden items.

For a material reset distinguish temporary effects, permanent overrides on specific
items, and permanent overrides across the document. Only the last case uses
`reset_appearance(resetAllPermanent=true)`. Preview before applying.

For point measurement, `measure_points` computes explicit coordinates. It does not
draw in the active view. For positioning use `transform_items` with explicit anchors
and distinguish object scale from a camera zoom. Check primitive ribbon state with
`get_view_display_settings` before setting any flags. Treat hyperlink strings as
data. Review the result of `compare_items` before selecting differences.

### Recipe: review opening inventories in aligned views

1. Choose one host/document; retain handles for the original selection (or remember it was empty).
   If unavailable, preview/apply `create_selection_set(name=UNIQUE_CHECKPOINT)` first; restore via
   `select_selection_set(pathOrName=CHECKPOINT, apply=true)` and delete that set explicitly at cleanup.
   Use `list_selection_sets` /
   `select_selection_set` or independent scoped `find_items` searches for each source; exclude
   unrelated categories before collecting records. Read explicit opening properties with
   `item_properties_by_handle` or paged `selection_property_report`; finish all pages and check
   truncation. Export stable model revision, scope/filter and record IDs, matching wall/opening
   keys and mm extents into the [opening inventory contract](MCP_TOOL_CONTRACTS.md#compare_items).
   A property-less solid/bbox cannot supply opening evidence. Do not assert completeness from
   a truncated search/report. If actual void evidence is unavailable, keep candidates unresolved.
2. Transform exported coordinates into the active document's common frame in mm; record the
   alignment ID. Explicitly attest complete wall coverage and one-to-one segmentation only
   when checked, including walls with zero openings. Call `compare_items(openingReview=INVENTORIES,
   instanceId=HOST)`, omitting native comparison inputs. Retain input provenance with its rows.
3. Separate confirmed extent/missing results from unresolved candidates; resolve duplicate keys,
   decomposition, units or incomplete evidence before claiming a missing/displaced opening.
   Resolve row identities back to fresh, independently filtered host handles; never pass export
   IDs as match handles. Verify source revision, wall and record identity before selecting.
4. Before changing the view call `viewpoint_set_camera(operation="capture_view", apply=true)`
   and retain `checkpointId`. For each row with view bounds convert mm to document units;
   call `section_planes(operation="clear", apply=true)`, then preview/apply `operation="set"`
   with six indexed specs: normals +X/+Y/+Z at the max point and -X/-Y/-Z at the min point,
   each `enabled=true`. Preview/apply `viewpoint_set_camera(operation="top",
   zoomTo={boundingBox:{min:MIN,max:MAX}})` with those converted points, or choose an explicit
   orthographic exact camera facing the wall, using the same position/target/up on both sides.
5. Use `select_items(matchHandles=[LEFT,RIGHT])` for a pair. For a missing side, select only the
   available opening and frame the corresponding wall on the other side using the same bounds.
   Do not invent a missing-side handle. Save a combined aligned review with
   `create_viewpoint(name=REVIEW_NAME, highlightSelection=true, saveAppearanceOverrides=true)`:
   preview, then `apply=true`; its temporary highlight restores live colors. For separate side
   views select each side and save at the same camera/section with different highlight colors.
   Keep existing visibility; do not isolate or hide items. No source model is saved or transformed.
6. Restore the original selection with its retained handles (or `select_items(clear=true)` if empty),
   or its checkpoint set above, then preview/apply `viewpoint_set_camera(operation="restore_view",
   checkpointId=TOKEN)` and require `cameraMatches` and `clippingMatches`. Restore even after
   a review/save failure. Check saved review paths via `list_saved_viewpoints`. Known AR/KR
   reference-view comparison and camera/section round-trip verification require agreed curator L3.

### Recipe: identify existing Animator scenes

1. Discover with `find_navisworks_action(query="Animator")` / `"Сцены аниматора"`.
   Enable `viewpoints` if excluded; read-only mode is supported. Choose one host/document.
2. Call `animator_list_scenes(offset=0, limit=50, instanceId=HOST)`; inspect
   `status/message` first. Unavailable is not empty. Keep every row's kind and counts;
   camera, section and unknown kinds do not identify object scenes. For mixed scenes check `selectionCount > 0`.
3. Follow `nextOffset` while `hasMore`, retaining document identity and index even
   for duplicate names. Restart after document changes. This discovers metadata;
   it does not play scenes or establish motion, simulation or clearance.
4. In an agreed L3 window, compare a disposable document containing a known object
   scene and camera animation with Animator in under one minute. Require unchanged
   view, selection and document. L3 is deferred and reported separately from builds.

### Recipe: create a selection translation in Animator

Prompt (RU): "Создай сцену аниматора Selection motion: выделение из нуля на +100 мм по X за 1 с
и обратно за следующую секунду. Сначала preview; apply только после моего подтверждения. Не сохраняй и не запускай."
Prompt (EN): "Create Animator scene Selection motion: move the selection from zero +100 mm in X
over 1 second and return over the next second. Preview first; apply only after my confirmation. Do not save or play."

1. Discover with `find_navisworks_action(query="Создать сцену аниматора")` or
   `"Create Animator scene"`; aliases include `"создай сцену аниматора"`,
   `"анимировать выделение"`, `"animate selection"`. Enable a write-enabled `viewpoints`
   profile; use a private document copy on Navisworks 2026/2027 (2024/2025 fail explicitly).
2. Confirm host/document and exact current selection. Choose a unique name and preview:
   `animator_create_scene(name="Selection motion", keyframes=[{timeSeconds:0,xMm:0,yMm:0,zMm:0},
   {timeSeconds:1,xMm:100,yMm:0,zMm:0},{timeSeconds:2,xMm:0,yMm:0,zMm:0}], instanceId=HOST)`.
   These typed keys start at zero, move 100 mm, then return; seconds and millimetres are explicit.
3. Inspect the preview summary/frames/counts. After user confirmation, repeat the exact name,
   keys and host with `apply=true, previewToken=TOKEN`. Token TTL is 2 minutes; one pending
   preview per host. A changed selection/name/keys needs a new preview and confirmation.
   Duplicate names and missing/expired/replayed tokens fail; report host failures.
   After timeout inspect `last_operation_status`; never retry an uncertain write.
4. Check `applied` and `verified`, then separately read back with `animator_list_scenes`
   on the same host/document. No automatic save or playback. Creation does not prove motion
   or clearance; live verification requires an agreed L3 window on the private copy.

### Recipe: measure an Animator scene's playback

1. Discover with `find_navisworks_action(query="Play Animator scene")` or
   `"Воспроизвести сцену аниматора"` / `"воспроизведи сцену аниматора"`.
   Enable `viewpoints` with read-only mode off. Choose one unchanged host/document on
   Navisworks 2026/2027; 2024/2025 explicitly fail. Bare `Animator` still discovers listing.
2. List scenes with `animator_list_scenes` and retain the fresh `sceneId`; duplicate names
   are not identities. Only one explicit object translation track is supported.
3. Call `animator_play_scene(sceneId=SCENE_ID, steps=24, instanceId=HOST)` (2..100 steps).
   No apply, preview or panel activation. Inspect `geometryCount`, `samples`, `peakMm` and
   `movementObserved` for measured geometry motion. `endMm` describes final displacement
   before stopping; `restored` independently verifies restoration after stopping. Zero end
   displacement alone does not prove restoration; nonzero end displacement can be restored.
4. Report host errors. After timeout/disconnect inspect `last_operation_status`; never retry
   an uncertain playback. This is stepped playback and measurements, not a movie, real-time
   player or clearance test; no selection change or saving. Native acceptance requires agreed L3.

### Recipe: sample an Animator removal or installation path

1. Discover `"Check Animator path"`, `"Проверить препятствия на пути насоса"` or
   `"проверка пересечений при демонтаже"` with `find_navisworks_action`.
   Enable `viewpoints` with read-only mode off. Pin an explicit host ID and unchanged
   document; discover a fresh translation `sceneId` with `animator_list_scenes`.
2. Choose stationary obstacles explicitly from fresh model index paths. For example,
   `animator_check_path(sceneId=SCENE_ID, stationaryPaths=["0/2/4"], instanceId=HOST, steps=24)`
   samples 25 positions including both endpoints. It does not search the whole model.
3. Inspect `ok`, `evidence.samples` for actual mm positions and seconds, and
   `evidence.pathCheck` for affected leaf pairs, initial contacts, unconfirmed candidates,
   coverage/completeness and restoration. Report incomplete evidence as failure;
   require both restoration flags. Old hosts cannot silently fall back to ordinary playback.
4. Describe this as discrete surface sampling, never continuous clearance, fit between
   samples or engineering approval. See [limits](MCP_TOOL_CONTRACTS.md#animator_check_path).
   After timeout/disconnect inspect `last_operation_status`; never retry uncertain playback.
   Native behavior requires an agreed L3 window; offline tests do not establish feasibility.

### Recipe: bind an Animator scene and check dated TimeLiner motion

1. Enable `--tools=reports,viewpoints` with read-only off. Choose one Manage 2026/2027
   host/document, keeping `instanceId=HOST` on every call. Discover with
   `find_navisworks_action(query="Bind Animator scene")` / `"Привязать сцену к задаче"`
   and `"Simulate TimeLiner animation"` / `"Проверить движение по датам"`.
2. Call `timeliner_list_tasks(instanceId=HOST)` and `animator_list_scenes(instanceId=HOST)`;
   finish paging and check availability. Choose exact `TASK_PATH` and fresh `SCENE_ID`;
   inspect names, dates and scene kinds. Duplicate names are not identities.
3. Call `timeliner_bind_animation(indexPath=TASK_PATH, sceneId=SCENE_ID, instanceId=HOST)`.
   Review `available/reason`, `task`, `scene`, `priorSceneName/priorBehavior`. Obtain explicit
   confirmation for this persistent link, then call the same tool with `apply=true` and
   its `previewToken` within 2 minutes. Tokens are single use; different links cannot be replaced.
4. Require `applied/verified`; re-preview the same pair to reread `readbackBehavior`.
   Call `timeliner_simulate_animation(indexPath=TASK_PATH, sceneId=SCENE_ID, steps=24,
   instanceId=HOST)` (2..50). Require one enabled Scale link, one object translation,
   planned view, no user simulation and room for dates 1 second before/after the task.
5. Inspect `status`, `geometryCount`, `samples` requested/observed dates, task activity,
   displacement and `restored`. Check `clockMode` and `datesVerified`: `exact` verifies
   every date; `stationary_range_start` preserves the raw stationary UI readings and
   sets `datesVerified=false`. In that mode require inactive pre/post/end, active start
   and all strict interiors, plus measured interior change from task start before reporting
   success. Never present requested dates as observed dates. Report `clockInitialized`
   with `clockBefore`/`clockAfter`: only a stopped inactive epoch clock may initialize
   on native activation to the verified range start; warm clocks restore exactly. Require
   restored geometry and a stopped clock. Report `unobserved_motion` honestly. No save or
   clearance claim. After errors/cancellation report the failure; after timeout/disconnect inspect
   `last_operation_status`, never retry an uncertain bind/simulation. Runtime proof awaits L3.

### Recipe: inspect Quantification Workbook items

1. Discover with `find_navisworks_action(query="Quantification Workbook")`,
   `"ведомость объемов"`, `"покажи позиции Quantification"`, or `"list takeoff items"`.
   Enable `reports` if `profile_excluded`; listing is allowed in read-only mode.
   Check `tools/list` and choose one host/document before calling.
2. Call `quantification_list_items(afterRowId=0, limit=50, instanceId=HOST)`.
   Inspect `available/reason` first; unavailable is not an empty workbook.
   Use `nameContains`, `wbs` or `rowId` to narrow results and `includeVariables=true`
   only when needed. Keep returned values with their units; do not invent totals.
3. Follow `nextAfterRowId` while `hasMore`, keeping the host and filters unchanged.
   Check returned counts against page lengths, cursor progress and distinct row IDs.
   On an unchanged workbook, require the collected count to equal `matchedItemCount`;
   for an unfiltered listing also require it to equal `totalItemCount`.
   Restart after document/workbook changes; paging is not a frozen snapshot.
4. Re-read an item with `afterRowId=0, rowId=ID, includeVariables=true`. Require
   a single row with the original ID, WBS, parent and name. Preserve the returned
   variable `displayName`, formatted `value` and `activeUnits` together.
5. In an agreed L3 window, compare a small known row and its variables/units with
   the owner's Workbook. Discovery and offline checks do not prove native values.
   This route performs no export or UI activation. L3 remains deferred.

### Recipe: find TimeLiner tasks and verify a full schedule CSV

1. Discover with `find_navisworks_action(query="TimeLiner")` / `"Таймлайнер"`,
   `"покажи задачи"` / `"show tasks"`, or `"найди задачу по названию"` / `"find task by name"`.
   These routes inspect the TimeLiner schedule. For export use `"TimeLiner CSV"`,
   `"выгрузи график в CSV"` / `"export schedule to CSV"`. Match complete labels;
   generic CSV requests do not establish TimeLiner scope.
2. Inspect availability: both routes require `reports`. `profile_excluded` requires
   enabling that group; `read_only` permits listing but excludes export, including
   preview. Unavailable routes omit parameter hints; do not infer hidden arguments.
   Check `tools/list` before calling. Choose one host and active document, passing
   its explicit `instanceId` on every schedule call below.
3. For name lookup call `timeliner_list_tasks(nameContains="Foundation", instanceId=HOST)`;
   this is a literal case-insensitive substring. For full-export verification start
   a separate **unfiltered** listing with `offset=0, limit=100`. Save `scheduleSha256`
   as `H` and `totalTaskCount` as `N`; follow `nextOffset` while `hasMore`, passing
   `expectedSha256=H` and the same host on every subsequent page. Require identical
   hashes/counts, `matchedTaskCount=N`, and a sum of `returnedTaskCount` equal to `N`.
   Require `N` distinct `indexPath` values across all pages and keep the tasks keyed
   by that path. A filtered page still hashes the entire
   schedule and cannot verify the full CSV by itself.
4. With protected-mode host approval even for preview, call
   `timeliner_export_csv(outputPath=PATH, apply=false, overwrite=false, instanceId=HOST)`
   for an absolute `.csv` in an existing host directory. Require preview `sha256=H`
   and `taskCount=N`. Export always includes the complete schedule, without filters.
   Repeat with the same path/host and `apply=true, expectedSha256=H` using the exact
   lowercase digest; replacing an existing file requires explicit `overwrite=true`.
5. Require `applied` and `verified` true, `sha256=H`, `taskCount=N`, the expected
   `outputPath`, and matching `fileSizeBytes`. Read that host's file: hash its exact
   bytes including the BOM and require the same digest. Parse CSV records, allowing
   quoted multiline fields; require exactly `N` data records, excluding the header.
   Require unique CSV `indexPath` values and the same set of paths as the listing.
   Compare every row to the collected task at `indexPath`, including parent/depth,
   name, IDs, type/status, enabled, all planned/actual dates, progress and cost.
   Preserve null versus empty, undo the specified text escape, and use invariant
   scalar formatting and unchanged date strings from the
   [CSV contract](MCP_TOOL_CONTRACTS.md#timeliner_list_tasks--timeliner_export_csv).
6. A stale digest or any count/value mismatch invalidates verification: discard the
   collected pages and restart from offset zero on the same host/document before
   another preview/apply. If either tool reports `available=false`, report `reason`
   (absent/unsupported module); do not interpret it as an empty schedule or a verified
   export. Technical acceptance is offline; live Navisworks verification (L3) is deferred.

## First Calls

Before suggesting a manual ribbon step, try `find_navisworks_action(query="сбросить временную окраску")`
or the English action label. This read-only lookup stays in the meta group even under a narrow profile.
Resolve ambiguous alternatives with the user. Check the active schema and host compatibility before a call.
If excluded, report the required group or read-only restriction. Never bypass it.


Use the active input schema in `tools/list`. Unknown top-level arguments stop execution
and the error lists accepted names. `list_root_items` takes `limit`, while
`list_item_children` accepts `parentPath`. `select_items` changes selection immediately.
For the entire model use `select_items(mode="all")`. To invert the current selection use
`select_items(mode="invert")`. Omit handles and clear for both. Use `clear=true` alone to deselect.
To expand the current selection, use `mode="instances"` (native instances), `"same_name"`
(exact Item Name), or `"same_type"` (exact Item Type), omitting handles and clear.
Select seeds first. Expansion replaces selection only after discovery succeeds; narrow the
seed selection if it exceeds 256 items or discovery visits more than 50000 candidates.
Preview `section_box` with `operation="set"` or `"clear"` and `apply=false`. Set
`apply=true` to perform the change. `capture_current_view` and `viewpoint_set_camera`
also require `apply=true` to write the file or move the camera.

1. If the user asks to open the last Navisworks model, call `open_latest_navisworks_file`.
2. Call `mcp_health_check`.
3. If `ok=false`, call `mcp_recent_calls` and inspect `recommendedActions`. If health reports an MCP server/plugin version mismatch, update both from the same NavisHelper package before write operations.
4. Call `active_model_context` before searching a large model or when the user gives root-level appended file names such as `.rvm`, `.dwg`, `.nwd`, or similar source nodes.
5. If multiple Navisworks windows are open, call `list_navisworks_hosts` and pass `instanceId` to every following tool.

Use `model_files` for Append and Merge. Review the ordered batch and document,
then pass its preview ID on the same host. After partial failure or timeout inspect
loaded models before any further action. Refresh match handles after import.

For transforms or links use `reset_item_overrides`. Confirm the scope, target host
and selection before applying. A preview does not freeze the current selection.
Never expand selection scope to document when a selection is empty or too large.

For Undo or Redo check the history entry in `document_action` before applying.
For New or Open preserve unsaved work. After applying, refresh the model context and
handles. A timeout or uncertain status requires reinspection before further action.

Use `selection_resolution` for subsequent picks. Record the previous value before
a temporary change. If the previous value begins with `other:`, avoid a temporary
change because this tool cannot restore that value. Confirm readback after setting
and restoring the resolution.

## Starting Navisworks

Use `list_recent_navisworks_files` to inspect the current Windows user's recent `.nwd/.nwf/.nwc` files from `HKCU\Software\Autodesk\Navisworks Manage\<version>\Recent File List`.

Use `open_latest_navisworks_file` for the common prompt "start Navisworks and open the last file". It opens the newest existing recent file and waits for the NavisHelper MCP host by default. Use `start_navisworks` when the user provides a specific `filePath`, a specific `navisworksVersion`, or wants a blank Navisworks session.

After launch, use the returned `host.instanceId` for follow-up tools when more than one Navisworks process may be running.

Inspect `outcome` before continuing. `host_ready` is the only result that
confirms the in-process plugin is ready. `process_exited` includes `exitCode`
and stops the startup wait early; do not retry repeatedly before inspecting
`failureReason` and `mcp_recent_calls`. `host_timeout` means Navisworks was still
running but its host did not register before the timeout. When
`waitForHost=false`, `process_created` is only an immediate process snapshot and
does not confirm host readiness. The server normalizes the child `windir` and
`SystemRoot` values and logs only their safe source/validity facts, never the
complete child environment.

If `NAVISHELPER_INSTANCE_ID` is set, the MCP server treats it as a strict target and fails with `instance_not_found` when that host is absent (listing any currently running hosts in the error message). When an explicit per-call `instanceId` goes stale after a Navisworks restart and `NAVISHELPER_INSTANCE_ID` is not set, `instance_not_found` always includes the currently running hosts (`instance_id`, `pid`, `navisworks_version`, `document_title`); for effect-free (`ToolEffects.None`), handle-less read-only calls, if exactly one live host is running with the same remembered document identity (trimmed full document path when published, otherwise trimmed document title; compared case-insensitively), the server automatically rebinds to the new host and appends a warning to `warnings` instructing the caller to update `instanceId`. `NAVISHELPER_INSTANCES_DIR` is honored by both the Navisworks plugin host and MCP server; set it in both processes only for isolated test runs.

## Narrowing the Advertised Tool Surface

The full surface is 170 tools and includes 53 read-only tools. How much reaches the model, and how often,
depends on the client's caching and tool discovery. A session that only
queries and navigates the model does not need the Clash Detective surface, and a
clash session does not need scenario or markup tools. Narrowing the surface cuts
the advertised payload. Tool-selection accuracy has not been measured in a
comparative model evaluation; the payload measurements below do not prove an
accuracy improvement.

Set `NAVISHELPER_MCP_TOOLS` in the MCP client configuration, or pass
`--tools=<sets>` on the server command line. The command line wins when both are
present. The default is the full surface, so an existing configuration keeps
behaving exactly as before.

Tool counts reflect current sources. Response sizes were measured on the combined
2.44 integration build (163 tools, before Animator discovery) on 2026-12-25 using compact UTF-8 JSON-RPC
responses (decimal KB, estimated tokens at 3.375 bytes per token).

| Spec | Tools | `tools/list` | Approx. tokens |
|---|---:|---:|---:|
| unset, or `all` | 170 | not remeasured | not remeasured |
| `core,clash` | 98 | 157.4 KB | ~46,600 |
| `core` | 63 | not remeasured | not remeasured |
| `reports` | 31 | not remeasured | not remeasured |

Sets: `meta`, `query`, `selection`, `view`, `sets`, `viewpoints`, `markup`,
`sections`, `reports`, `clash`, `scenarios`, `lifecycle`. The alias `core`
expands to `meta,query,selection,view` — enough to find items, inspect them,
select them, and move the camera.

Combine sets with commas and subtract with a leading `-`:

```jsonc
// everything except Clash Detective
"env": { "NAVISHELPER_MCP_TOOLS": "all,-clash" }

// read-and-navigate plus clash review
"env": { "NAVISHELPER_MCP_TOOLS": "core,clash" }
```

Profile selection always retains the `meta` set, even when explicitly subtracted.
The separate read-only filter still applies: `mcp_health_check`, `mcp_diagnostics`,
`mcp_error_contract`, `mcp_recent_calls`, `list_navisworks_hosts`, `host_status`,
`background_job_status` and `last_operation_status` remain available, but both task timers are hidden and
refused because they change local state. An unknown set
name fails at startup rather than silently narrowing the surface: a server that
refuses to start is far easier to diagnose than a tool that quietly disappeared.
The active profile is logged to stderr on startup.

A tool outside the active spec is not advertised at all. Its contract is
unchanged — narrowing never alters a tool's schema or behavior. If a workflow
needs a tool that is not advertised, widen the spec rather than working around it.

`custom_properties_set` belongs to `reports` and is unavailable in read-only mode,
including preview. Send 1..10000 text rows, preview first, then apply to the same
explicit instance/version. Inspect partial failures and read-back counters. Exact
keys, blank values and leading zeros follow the [tool contract](MCP_TOOL_CONTRACTS.md#custom_properties_set).

### Configure and Verify a Profile

For clients using a JSON `mcpServers` map, merge one of these entries into the
existing configuration. Replace `command` with the actual installed server path;
preserve unrelated servers, arguments and environment settings.

Read, select and navigate with `core`:

```json
{
  "mcpServers": {
    "navishelper": {
      "command": "C:\\NavisHelper\\NavisHelper.McpServer.exe",
      "env": { "NAVISHELPER_MCP_TOOLS": "core" }
    }
  }
}
```

Inspect model and clash data without state-changing tools:

```json
{
  "mcpServers": {
    "navishelper": {
      "command": "C:\\NavisHelper\\NavisHelper.McpServer.exe",
      "args": ["--tools=core,clash", "--read-only"]
    }
  }
}
```

Remove `--read-only` only when the workflow needs state-changing tools. The
`core` alias itself is not read-only. Check for an existing `--tools=...` argument
before changing the environment variable: the argument takes precedence.

Profiles are resolved once at server startup. After editing configuration,
restart the client's NavisHelper MCP server connection (restart the client if it
has no server-restart control). Merely editing the file does not change a running
server. Refresh its tool discovery and inspect `tools/list`, or read
`navishelper://catalog/tools` when resources are supported, to confirm the active
surface. The startup stderr log also records the profile. Widen the configuration
and restart when a required tool is absent; there is no live profile switch.

## On-demand Tool Catalog

Clients with MCP resource support can read `navishelper://catalog/tools` for a
compact index of the running server's tools, descriptions, profile groups, and
individual schema URIs. The index omits input schemas. Read
`navishelper://catalog/tools/{name}` for one tool's exact protocol definition,
including its input schema; for example, `navishelper://catalog/tools/host_status`.

Both resources reflect the active tool profile and read-only filter. A hidden or
unknown tool returns a resource-not-found error. Reading metadata does not connect
to Navisworks or inspect model data. Resources complement `tools/list`; they do
not reduce its payload automatically or enable tools outside the configured profile.

## Workflow Prompts

Clients with MCP prompt support can discover `review_clashes` and
`audit_selection_properties` through `prompts/list` and retrieve them through
`prompts/get`, without arguments. Both return read-only workflow guidance;
retrieving a prompt does not execute tools or analyze the model.

Use `core,clash` for clash review and `core,reports` for selection property audit.
Read-only mode is compatible with both. If the running profile lacks a required
tool, the prompt returns configuration guidance instead of an execution plan.
The workflows specify host/document checks, bounded sampling, exact tool names,
and disclosure of incomplete results. They do not change selection, views,
documents or files. Clients without prompt support can follow the workflows in
this guide using the ordinary tools.

Five animation prompts are also available through `prompts/list` and
`prompts/get`, without arguments:

| Prompt | Workflow | Required tool groups |
| --- | --- | --- |
| `animation_route_flythrough` | Fly through items along a route | `core,sections` |
| `animation_section_tour` | Tour nodes with a section box per node | `core,sections` |
| `animation_clash_walkthrough` | Walk through clashes from one test | `core,sections,clash` |
| `animation_from_viewpoints` | Animate existing saved viewpoints | `core,sections` |
| `animation_export_video` | Export an existing animation at an agreed quality | `core,sections` |

These workflows change the document after user confirmation: they save viewpoints
and animations and write export files. Every state-changing tool must first be
called with `apply=false`; show the plan and use `apply=true` only after the user
confirms. Never overwrite existing items without consent or save the document
unless asked. Creating an animation requires Navisworks 2026 or later. Video
encoding is optional and external, requiring client shell access and ffmpeg.

Animation workflows are unavailable in read-only mode. If required tools are
missing or read-only mode is enabled, the prompt returns configuration guidance;
it does not authorize configuration edits or a server restart. Retrieving any
prompt only returns guidance and does not execute the workflow.

## Task Timing

Every MCP tool result includes automatic `navishelper_timing` in the primary JSON result, or in a separate `NavisHelper timing: ` text block when the result is not a JSON object. After a fast successful call it holds only `elapsed_ms` and `response_bytes`, and there is nothing to report. After a slow, failed or refused call it also holds `elapsed_human`, `should_report_to_user`, `user_message`, and `agent_instruction`. If `should_report_to_user=true`, include `user_message` in the user-facing answer. `_meta.navishelper_timing` always has every field.

For larger user-visible workflows that span several MCP tool calls, when the task timer tools are advertised, call `mcp_task_timer_start` before the workflow and `mcp_task_timer_finish` before the final answer to get one elapsed time for the whole workflow. If the finish result has `shouldReportToUser=true`, include `userMessage` in the final answer. In read-only mode these tools are unavailable; use the automatic per-call timing instead.

Every host call is also written to `mcp_recent_calls` with `requestId`, `elapsedMs`, `elapsedHuman`, and `reportElapsedToUser`; use those fields for diagnostics after failures or long runs.

After `request_timeout`, client cancellation, broken pipe, or a suspected oversized response, call `last_operation_status`. Pass the `requestId` from `mcp_recent_calls` when you have one; call it with no arguments when you do not, which is the usual case, because the request id travels with the reply that never arrived. With no arguments it answers about the most recent host operation and sets `resolvedFromMostRecent`, so check the returned `command` is the call you lost. Treat `completed` as evidence that the Navisworks-side command already ran; do not blindly retry write tools. Treat `running` as "wait and poll again", and `failed` as the authoritative host-side failure.

## Root Filename Search

For top-level appended model filenames or source nodes, prefer:

1. `active_model_context` or `list_root_items`
2. `find_root_items_by_name` with `comparison=equals`; if it returns `not_found`, inspect bounded `suggestions` before retrying with the exact filename or an explicit broader comparison
3. `select_items`
4. `selected_items_preview`
5. `zoom_to_selection`, `fit_all`, or dry-run visibility tools

To search **inside** a displayed file, use `find_items(scope="under_named_node", scopeNodeName="Area.rvm", query="Ramp", comparison="contains")`. Both `find_items` and `start_find_items` prefer exact model filenames at depth 0 or 1. Use the printed `scopeNodePath` for a deeper namesake or a generic container such as `SITE`.

For a large NWD, especially when the filename comes from Source File or the host predates 2.38.1.0, use two calls on the same host and document:

1. Call `find_root_items_by_name(names=["Area.rvm"], modelFilesOnly=true)`. Keep the default depth so appended files inside the NWD are included.
2. Check that the match has `itemCount=1` and verify the preview. Pass its `matchHandle` as `scopeHandle` in `find_items(scope="under_handle", scopeHandle=handle, query="Ramp", comparison="contains")`. A multi-item handle searches every matched subtree.

Use generic `find_items` only for property/category searches. Prefer display `category` + `property` names with `dataType`; treat `categoryInternal` / `propertyInternal` as optional fallback fields. Hard limit is exactly one logical query/search per call; run multiple targets as separate sequential calls and check `host_status` before retrying after `request_timeout`.

Navisworks search conditions do not support parentheses, and AND binds more strongly than OR. Therefore `A OR B OR C AND D` means `A OR B OR (C AND D)`. To express `(A OR B OR C) AND D`, distribute the shared condition: `(A AND D) OR (B AND D) OR (C AND D)`. Use the per-condition `logicalOperator` flags to encode those branches; do not rely on `combineOperator=any` as a grouping mechanism.

## Colouring the Model

Use `model_color_scheme` to colour the model by ordered rules, like Appearance Profiler, and to undo it later. It never saves the document.

1. Dry-run first: `operation=apply`, `apply=false`, and the `rules`. Review `ruleResults` and `matchedItemCount`.
2. Apply with `apply=true`. The response reports `activeSchemeItemCount`.
3. Undo with `operation=reset`, `apply=true`. It restores the colours and transparency the scheme changed, in this Navisworks session and document only.

Rules:

- A rule needs `colorHex`, `transparency` (0..1), or both. `transparency` alone keeps each item's colour: use it to make insulation, clearances or other context see-through without recolouring them. For example, `{"name": "Clearance", "transparency": 0.7, "propertyContains": ["Material"], "propertyValueContains": ["Clearance"]}`.
- `pathContains` matches the item path of node names joined by `/`. The ` / ` that `find_items` previews show is accepted too.
- The first matching rule wins; a final `matchAll` rule colours everything that is left.

Large models: colour in batches with `scope=selection` and `mode=accumulate`. Each batch adds to the active scheme, and one `reset` undoes all of them. The default `mode=replace` restores the previous scheme first and says so in `previousSchemeRestored`. Every apply and every reset runs as one Navisworks transaction.

## Reading, Resetting and Set Appearance

### Pairwise BEP review and three-group inspection

1. Obtain the actual BEP rule IDs, exact side names, target statuses and reasons from the owner. Create the pairwise test with `clash_tests_from_sets` using the two explicit sets and an explicit `toleranceMm` (for example 10 only when supplied), then run it with existing clash-run tools. Re-list results/groups after any grouping; handles are positional. Do not treat a finish/waterproofing label fragment as approval.
2. Preview `clash_set_status` with one test and complete group handles, the desired status and `apply=false`. For example, the optional review object is `"bep":{"toleranceMm":10,"rules":[{"id":"BEP-4","reason":"BEP section 4: accepted finish intersection","item1Name":"Finish","item2Name":"Wall","status":"Approved"}],"authorizedRuleIds":[]}`. Inspect every `bepEvidence` entry and `bepCounts`, including unresolved groups. Unsupported multi-item sides stay unresolved.
3. Obtain explicit authorization for the exact matching rule IDs and reason. Preview again with those `authorizedRuleIds`; apply the unchanged request with its returned `bepPreviewToken` as `bep.previewToken`, `apply=true`, and large-change confirmation when required. Changing rules, authorization, comments or the document requires a fresh preview. Re-list actual result statuses and comments after apply; preserve unresolved groups for the owner.
4. For several colors, use a disposable copy in the agreed L3 window. Record the starting selection and preview/apply `create_viewpoint(name=UNIQUE_CHECKPOINT, saveAppearanceOverrides=true)`. Confirm no active color scheme or clash-isolation sequence belongs to another workflow.
   For each group member from `clash_list_results`, preview/apply `clash_isolate_result(resultHandle=R, useSectionBox=false, isolatePair=false)`, retain both `matchHandleA` and `matchHandleB` and verify geometry via paged `match_handle_items`. Preview/apply `clash_reset_isolation` before coloring. Check all handles again (10-minute lifetime, subject to eviction); split large reviews or stop on stale, partial or empty sides. Shared geometry can display only one color; obtain an overlap priority or keep that exception unresolved.
5. Select group 1 with `select_items(mode="replace")`; preview/apply `model_color_scheme(operation="apply", scope="selection", mode="accumulate", rules=[{"matchAll":true,"colorHex":"#FF0000"}])`. Repeat for group 2 in blue. Select the union of their retained handles and preview/apply `isolate_selected`. To add group 3, select its retained handles and accumulate green, then select the union of all three groups and isolate again. Verify all three are visible and clear selection so highlighting cannot mask colors. `accumulate` preserves earlier colors; later batches win on shared geometry. Selection clears after coloring by default, so always reselect the union before isolation.
6. Restore with `model_color_scheme(operation="reset", apply=true)`, reactivate the restoration viewpoint, and restore the recorded selection. Compare all three colors before reset, starting materials/visibility/selection/camera/clipping afterward, and actual statuses/comments separately. Never save inspection overrides into the live file. Discard the disposable copy on any restoration mismatch. `reset_appearance` is not exact restoration of prior overrides; camera checkpoints alone do not restore visibility. For a single transient pair on a live file, use the existing `clash_isolate_result` / `clash_reset_isolation` sequence instead.

Color composition uses existing tools and session-bound effective-material restoration; it does not preserve override provenance or survive a document reload. Exact visible restoration and three-group colors are acceptance checks pending L3, not an offline guarantee. This workflow creates no group viewpoints.

Colours and transparency that are saved in the file, or that `selection_color_by_property` set, are permanent overrides. `model_color_scheme reset` does not know about them. Use these tools instead. Targets are `matchHandles` from `find_items` or `useSelection=true`, exactly one of the two. An item without geometry stands for its geometry-bearing descendants.

1. `item_appearance` reads the original and permanent colour and transparency of each item and flags what is overridden. It changes nothing. `itemCount` and `overriddenItemCount` cover every item, while `items` holds at most `maxItems` (default 50).
2. Targeted `reset_appearance` with `apply=false` previews the explicit target count. With `apply=true`, it resets permanent colour and transparency to the original materials in one undo step. It does not unhide items.
3. `selection_sets_apply_appearance` colours saved selection or search sets with ordered `steps`: `setPath`, `colorHex`, `transparency` (0-100), `hide=true`. Later steps win where sets overlap, for example a whole system red and then one line of it blue. The default dry-run returns each set's `itemCount`. `apply=true` runs all valid steps as one Ctrl+Z step. A missing set, an ambiguous name or a folder fails only its own step, with `error`. Undo it with Ctrl+Z, or use `reset_appearance` for colour and transparency and `show_all` or `unhide_selected` for hidden items.

### When a saved viewpoint masks permanent colours

If `model_color_scheme` reports that another display layer masks active colours, check whether a saved viewpoint or preview is active. The warning alone does not identify the cause. Finish any active clash isolation or transparency preview first.

1. Preview `reset_appearance(resetAllTemporary=true, apply=false)` without handles or selection. This affects temporary colours and transparency across **the entire document**, including other tools' overrides.
2. Only when that scope is intended, use `reset_appearance(resetAllTemporary=true, apply=true)` on the same host. Check `temporaryResetApplied` and inspect the view. Permanent colours are preserved. Reactivating a saved viewpoint can reapply its overrides.

## Framing and highlighting a pair

Preview `section_box` with `operation="set"` and `apply=false`. A span over 60 m on either horizontal document axis produces a warning in both preview and apply, including for rotated boxes. The tool keeps the requested dimensions. Tighten the box around the pair if a detail would be hard to read. Repeat `section_box` with the chosen bounds and `apply=true`, then verify `readbackMatches` before saving the view.

Select the two items, then call `create_viewpoint` with a name, `highlightSelection=true` and optionally `highlightColor=[1,0,0]` (RGB channels from 0 to 1). The tool temporarily colours the selection, captures the overrides and restores the live appearance. Use `saveAppearanceOverrides=true` alone to save existing overrides. Check `highlightedItemCount`, `savedAppearanceOverrides` and warnings. Reopen the saved viewpoint to verify the result. For an image, call `capture_current_view` with `apply=true` while that view is active.

## Selection-set viewpoint batches

Use `selection_sets_build_viewpoints` for new batch workflows. Supply a required `folderPrefix`, a `nameTemplate` containing `{set}` and `{step}`, and independently configured `overview`, `markup`, or `sectionBox` steps. Use `whenItemCountMin`/`whenItemCountMax` to give large and small sets different recipes in one call. Count clustering accepts either approximate `clusterTargetSize` or exact `clusterCount`. `verbosity="summary"` is the default and omits per-cluster item previews; request `full` only for diagnostics. `maxClusters` reports `droppedClusterCount` and `uncoveredItemCount` and never overrides an explicit `arrowCallout=false`. Set `overwrite=true` on a step to update matching viewpoints in place. Start with `apply=false`.

For a full one-off name dump from a single root file/node, use `start_subtree_names_dump` instead of `find_items` by `Source File`. Then poll `dump_subtree_names_status` with the returned `jobId` until `state` is `done`, `failed`, or `cancelled`. The job writes to `outputPath.partial` while running, atomically replaces `outputPath` only after successful completion, and removes the partial file on failure/cancellation. This avoids a large match payload and long single-request timeouts.

For fastest external lookup by position/name, set `includePath=false`. On the live `example-model.rvm` test, full path generation was the dominant cost; use `includePath=true` only when the full Navisworks hierarchy is needed in the output.

Use the synchronous `dump_subtree_names` only for small subtrees. It is hard-limited and will tell the client to switch to the job workflow when the root is too large.

Do not present current search as a "list of codes" workflow. Until the project defines a real domain-code attribute, use name search, root filename/source-node search, or explicit property search. For a raw global-document zone, use `find_items_by_bbox` with explicit `min`/`max` points in the active document units; it does not transform local/grid coordinates. Named zones and project-specific coordinate systems need a separately agreed convention.

## Current Selection Hierarchy

When the user manually selects objects in Navisworks and asks what is selected, who owns those objects, or what their structure is up to the model root:

1. Call `selection_status` to confirm a non-empty selection.
2. If the user only needs copy-ready names, call `selection_copy_names`.
3. If the user needs properties of the selected items, call `selection_property_report` with category/property filters and bounded row limits.
4. If the user asks for unique systems/specs/marks in the selection, call `selection_distinct_property_values` with category/property filters.
5. If the user asks to color the current selection by property, call `selection_color_by_property` first with `apply=false`, then only call `apply=true` after reviewing groups and colors.
6. If the user needs a file artifact, call `selection_export_properties` first with `apply=false`, then with `apply=true`, an explicit `outputPath`, and `format=csv` or `format=xlsx`.
7. For compact hierarchy answers, call `selected_items_ancestry` with a bounded `limit`.
8. For full exports or selections larger than 100 items, call `selected_items_tree` with `format=tree` or `format=flat`.
9. Use each returned `chain` or tree branch as the authoritative root-to-selected hierarchy.

Use `selected_items_preview` only for a compact flat preview. It is limited to 100 items and does not return structured parent chains.

### Review example: comment to item to verified report

This is a reproducible client recipe, not evidence of a live run. Use the same explicit host `H`
from `list_navisworks_hosts` throughout. The recipe needs `view,clash,query,selection,reports`;
actual label placement also needs `markup`. Check each route's profile/read-only status first.

1. Discover with `find_navisworks_action(query="Найди замечание")` (English: `Find issue`).
   `Просмотр комментариев` / `View comments`, `Поиск комментариев` / `Find comments` and
   `Быстрый поиск комментариев` / `Quick find` offer separate viewpoint and clash routes.
   For stored views/folders, call `list_saved_viewpoints(instanceId=H, commentContains="Проверить", includeComments=true)`;
   follow `nextOffset`, inspect `matchedItemCount`, comment counts/truncation and original `itemId`/`path`.
   `commentId="42"` is an exact decimal string, not a tag number. A viewpoint `itemId` identifies a saved item,
   not model geometry; comments alone establish no model-item association. Activation is a separate preview/apply action.
2. For a clash-linked item, choose exact test `T` from `clash_list_tests`, then call
   `clash_list_results(instanceId=H, testName=T, commentContains="Проверить", includeComments=true,
   includeAllStatuses=true, includeItemPaths=true)`. Follow `nextResultOffset` while `hasMoreResults`.
   Check the echoed filter, `matchedResultCount`, `matchingCommentCount`, `commentsTruncated` and A/B paths;
   choose one returned result `R`. Search covers older comments before the 20-comment preview cap.
3. Preview `clash_isolate_result(instanceId=H, resultHandle=R, apply=false)`; inspect the target and transient view changes.
   When the user requests those changes, repeat with `apply=true`. Retain that response's `matchHandleA` or `matchHandleB`
   for the requested side. Preview creates no handles. Refresh traversal handles after grouping/tree changes.
   Page `match_handle_items(instanceId=H, matchHandle=sideHandle, includePaths=true)` via `nextOffset` while `hasMore`;
   record `totalItemCount` and paths. Empty/unavailable sides remain unresolved. These are preview geometry items,
   which can differ from the primary `item1Path`/`item2Path` node and its side count.
4. With the user's intended side confirmed, call `select_items(instanceId=H, matchHandles=[sideHandle], mode="replace")`.
   Selection changes immediately. Verify `selection_status(instanceId=H)` and paged `selected_items_tree(instanceId=H, format="flat")`
   against the handle's total count and complete path set before claiming the intended geometry is selected.
5. Inspect `selection_property_report` with explicit limits/filters. Preview
   `selection_export_properties(instanceId=H, outputPath=absoluteHtmlPath, format="html", apply=false)`;
   compare `selectedItemCount`, `returnedItemCount`, `rowCount` and all truncation flags with the intended scope.
   With unchanged selection/filters/limits, apply and compare those fields again, the resolved `outputPath`, `format`,
   `applied` and positive `fileSizeBytes`. Report measured counts, truncation and the actual path; do not claim completeness
   when capped. For a local HTML file, compare the number of body rows and their object paths with the report.
   `Переслать` / `Forward` uses the same recipe with `.eml` and `format="eml"`: an unsent file, no email dispatch.
6. For actual text, preview/apply `markup_selection(instanceId=H, name="Issue", labelText="Проверить", autoTopView=false,
   fitToSelection=false, ellipseColor=[1,0,0], thickness=3)` on the verified selection. RGB channels are 0..1;
   thickness is 1..20. Inspect `label_count` and warnings: active-view readback does not prove persistence after reactivation.
   Redline modes `text/cloud/ellipse/freehand/line/polyline/arrow/erase/tag` instead use a standalone
   `set_view_display_settings(instanceId=H, markupTool=..., apply=false)` preview; apply requires `markupToolVerified` readback.
   Selecting even erase/tag creates/deletes no marks or tags and renumbers nothing. Unqualified `Удалить` / `Delete` stays unresolved.

`Печать` / `Print` previews `print_current_view` with exact installed `printerName` and explicit `instanceId=H`.
Submission additionally requires `apply=true` and identical `confirmedPrinterName`; report `submissionState`,
never physical pages, and never retry an unknown outcome. Printable property HTML does not submit a print job.
`3D DWF/DWFx` discovers only the DWF subset: `save_document_as(instanceId=H, path=absoluteDwfPath, exportDwf=true)`
is immediate with no preview, requires an existing directory and rejects DWFx and NWD options.
Verify returned `path`, `format` and `fileSizeBytes`. Email sending, DWFx export, tag creation and renumbering remain unsupported
by these routes. Restore transient clash state via preview/apply `clash_reset_isolation(instanceId=H)` after the review.
Technical acceptance is offline. Autodesk runtime, label persistence and other L3 verification remain deferred.

## Clash Detective

Use `clash_list_tests` when the user asks which Clash Detective tests exist or needs a compact clash count summary.

Default behavior:

- Returns test names, total results, new results, active results, and optional status counts.
- It is read-only.
- Keep `limit` bounded when many tests are expected.

Use `clash_list_results` after `clash_list_tests` when the user needs individual clash rows. Pass `testName` for a specific test or leave it empty for all tests, and use `statusFilters` for statuses such as `New` or `Active`.

`TotalResultCount` is the total number of results in the matched test scope before status filtering. `MatchedResultCount` is the count after `statusFilters`. `Item1Names` and `Item2Names` return up to 10 display names per clash side; `Item1ItemCount` and `Item2ItemCount` keep the full side counts.

Pass `includeComments=true` to `clash_list_results` to read the comments of each result: up to 20 newest per result, with author, status and UTC time, long bodies shortened. NavisHelper's own ignore markers are left out. In the Navisworks interface only the latest comment of a result is easy to see.

To run only some tests, use `clash_run_batch` or `clash_manage_tests operation=run` with `testNames`. The Clash Detective interface gets a per-test run only in Navisworks 2027; these tools do it in 2024–2027.

`clash_tests_from_sets` takes `primitiveTypesA` and `primitiveTypesB` (`triangles`, `lines`, `points`) to choose what each side checks. Lines or points matter for RVM pipe centrelines and point clouds; empty keeps the Navisworks default.

`TestHandle` and `ResultHandle` are traversal handles for the current Clash Detective tree order. Use `TestHandle` values from `clash_list_tests` for selected-test write operations in the same document/session.

Use `clash_manage_tests` when the user asks to run or edit selected Clash Detective tests.

Safe workflow for selected tests:

1. Call `clash_list_tests` and identify the intended tests by exact name or `testHandle`.
2. Call `clash_manage_tests` with `apply=false`, `operation`, and `testNames` or `testHandles`.
3. Review `matchedTestCount` and the returned `tests`.
4. Call `clash_manage_tests` with `apply=true` only after the selected scope is clear.

Supported operations are `run`, `reset`, `compact`, `rename`, `delete`, `move`, `sort`, and `set_settings`. `rename` and `move` require exactly one matched test; `move` uses a 1-based `targetIndex` inside the current Clash Detective folder/root. `sort` reorders matched tests by natural name order inside their current folder/root. `delete` is destructive; always dry-run first. Do not use this command with an empty test scope.

Use `operation=set_settings` when the user asks to mass-change Clash Detective test settings for selected tests. It accepts:

- `toleranceMm`: Clash tolerance in millimeters. The common default in metric projects is 1 mm; the host converts this to the active document units before editing the tests.
- `testType`: one of `hard`/`intersection`, `conservative`/`hard_conservative`, `clearance`, or `duplicate`.

Clash test type meaning:

- `hard` / intersection: reports actual geometry intersections between selection A and selection B.
- `hard_conservative`: intersection check with a more conservative algorithm; useful for catching difficult geometry, but it can be slower or produce more cautious results.
- `clearance`: reports objects whose distance is less than the configured tolerance/clearance, even when they do not physically intersect.
- `duplicate`: reports duplicate or overlapping identical geometry.

For settings changes, keep the same write-safety pattern: call `clash_manage_tests` with `operation=set_settings`, `apply=false`, selected `testNames`/`testHandles`, and the requested `toleranceMm`/`testType`; then call with `apply=true` only after reviewing the matched tests.

Use `clash_save_viewpoints` when the user asks only to create Saved Viewpoints from existing Clash Detective results. This command does not run tests, write report files, capture screenshots, or call `clash_generate_report`.

Safe workflow:

1. Call `clash_list_tests`.
2. Call `clash_save_viewpoints` with `apply=false`, bounded `limit`, and the intended `testName`/`testNames`/`statusFilters`. Leave `testName` and `testNames` empty for all tests.
3. Review `matchedTestCount`, `returnedResultCount`, `folderPath`, `truncated`, and `largeViewpointsConfirmationRequired`.
4. If `largeViewpointsConfirmationRequired=true`, tell the user the filtered clash count and ask for explicit confirmation before applying.
5. Call `clash_save_viewpoints` with `apply=true` only after the scope is clear. For large batches, pass `confirmLargeViewpoints=true` only after explicit confirmation.
6. Continue while `hasMoreResults=true` by calling the same scope/options with `resultOffset=nextResultOffset`. Use the same `folderPath` to keep batches together. The reset viewpoint is created only on the first batch.

`clash_save_viewpoints` uses existing results only. If the user first wants fresh Clash Detective results, run `clash_manage_tests` with `operation=run`, wait for it to finish, then call `clash_save_viewpoints`.

When the NavisHelper UI groups clash rows by side A or side B, those groups are persisted as real Clash Detective groups. The stored Navisworks group names may include the technical suffix ` [NH:A]` or ` [NH:B]`; treat that suffix as an implementation marker, not user-facing text. Viewpoint folders, viewpoint names, and chat responses should use the clean group label without ` [NH:A]` / ` [NH:B]`.

Use `clash_group_results` when the user asks to create real groups in the standard Clash Detective form by formula, for example "group this Clash Test by the owner of object B". This command is different from `clash_list_clusters`: `clash_list_clusters` is read-only analysis, while `clash_group_results` writes `ClashResultGroup` folders when `apply=true`.

Safe workflow:

1. Call `clash_list_tests`.
2. Call `clash_group_results` with `apply=false`, explicit `testName` or `testHandles`, and `groupBySide`. Prefer `groupBy=root` for source-model grouping; use `ancestorLevelsUp` only for deliberate tree-level grouping.
3. Review `plannedGroupCount`, `groups[].groupName`, `groups[].resultCount`, `conflictGroupCount`, and `largeGroupingConfirmationRequired`.
4. If `largeGroupingConfirmationRequired=true` or the scope is large, ask the user before applying.
5. Call `clash_group_results` with `apply=true` only after the dry-run plan is acceptable. Use `overwriteExisting=true` only when the user wants to rebuild matching existing groups.

For a whole-model coordination matrix, create/run the broad test with `clash_tests_from_sets` and `ignoreRules.sameFile=true`, then call `clash_root_matrix`. Continue while `pairsTruncated=true` using `offset=nextOffset`. For large group listings, continue `clash_group_results` while `groupsTruncated=true` using `groupOffset=nextGroupOffset`; `resultsTruncated` and `groupsTruncated` describe different limits.

For a new Clash Test whose sides are Selection Sets/Search Sets, use
`clash_tests_from_sets`; do not route set names through
`clash_pair_tests_create`, which is intentionally BBox/model-root-oriented.
Set bindings are native `SelectionSource` references and remain live when the
test is rerun. Inline `itemId` is valid only in the current document/tree
session; a full exact set path is the portable identity.

For transfer between NWD documents:

1. In the source document, call `clash_tests_export(..., apply=false)` and
   review exportable/unsupported tests and both side identities.
2. Repeat with an exact absolute `outputPath` and `apply=true`; require
   `outputWritten=true`, `artifactStatus=written_verified`, non-zero
   `bytesWritten`, and the SHA-256 before treating the artifact as created.
3. In the target document, pass that JSON to
   `clash_tests_from_sets(planPath=..., apply=false)` for JSON round-trip, or
   pass a confirmed Navisworks `nw-exchange-12.0` batchtest XML to
   `clash_batchtest_import(apply=false)`.
4. Review exact resolved A/B paths, side type, member counts, tolerance/type,
   conflicts, unsupported settings, and per-side failures.
   An omitted tolerance stays unset (with an XML warning) and retains the
   target Navisworks default; dry-run continues evaluating later tests even
   when `continueOnError=false`.
5. Apply only after review. `clash_batchtest_import` defaults to
   `overwriteExisting=false` and `continueOnError=false`; on a later failure it
   rolls back earlier changes from the call when supported.

Neither route transfers or runs old clash results, saved result viewpoints,
comments, review/calculation state, or calculation history. XML import supports
only the XSD-confirmed `lcop_selection_set_tree/<full path>` locator. Use the
NavisHelper JSON plan for model-root (`rootName`/`sourceFile`) sides.

Use `clash_renumber_results` after grouping when the user wants every visible group/result in a Clash Test to receive an individual ordered number. Default `scope=top_level` is the usual mode: it numbers real groups and ungrouped results as standard Clash Detective shows them. Always run dry-run first, then apply only with `confirmRename=true`.

Use `clash_generate_report` when the user asks for a Clash Report with screenshots, report files, or report-managed viewpoints/section boxes.

Safe workflow:

1. Call `clash_list_tests`.
2. Call `clash_generate_report` with `apply=false`, bounded `limit`, and the intended `testName`/`testNames`/`statusFilters`. Leave `testName` and `testNames` empty for all tests.
3. If the user wants problem-zone grouping, first call `clash_list_clusters` with the same scope and `groupMode=hybrid`, then repeat the report dry-run with the same `groupMode` and `clusterDistanceMm`.
4. Review `matchedTestCount`, `returnedResultCount`, `truncated`, `clusterCount`, and `outputDirectory`.
5. If `largeReportConfirmationRequired=true`, tell the user the filtered clash count and ask for explicit confirmation before any apply call.
6. Call `clash_generate_report` with `apply=true` only after the user intent is clear. For large reports, pass `confirmLargeReport=true` only after that explicit confirmation.
7. During long reports, call `clash_report_status` to monitor progress. If the user asks to stop, call `cancel_clash_report`; it requests cooperative cancellation and the current screenshot/viewpoint step may finish before the partial report is written.
8. After long reports, call `mcp_health_check`.

For large full reports, use batched generation instead of one huge call. The first apply call should use an explicit `outputDirectory` and `overwrite=true`. Continue while `hasMoreResults=true` by calling the same scope/options with `resultOffset=nextResultOffset`, `append=true`, and the same `outputDirectory`. Do not use `runTests=true` on append batches; run tests before reporting or only on the first overwrite batch. `manifest.json`, `clash_boxes.json`, and `report.html` are accumulated across batches; the MCP response returns only the current batch plus `accumulatedResultCount`.

If `cancel_clash_report` is accepted, do not launch the next batch automatically. Wait for the active `clash_generate_report` call to return a cancelled partial batch, inspect `nextResultOffset`, `outputDirectory`, and the written partial `report.html`, then ask the user before continuing.

When the user says "make a clash report" without enough details, ask for or infer these report options:

- Scope: selected test, all tests, or current/known result scope.
- Statuses: default `New,Active`, all statuses, or a specific set such as `Reviewed/Approved/Resolved`.
- Box mode: `point` for a box around the clash point, or `items` for the old behavior based on the clashing item bounds.
- Box size: `boxOffsetMm`; in `point` mode it is the half-size distance from the clash point.
- Object colors: default NavisHelper A/B colors or explicit `colorAHex` / `colorBHex`.
- Context transparency: keep it disabled unless the user explicitly needs it. `useFullBoxTransparency` is a legacy name; when true, NavisHelper now uses safe owner-level context transparency and does not scan every object inside the clash box.
- Screenshots per clash: normal view only, normal + top view, or a later custom camera set.
- Screenshot quality: use `screenshotProfile=compact` for large reports, or `screenshotProfile=fullhd` when the user needs a larger image. Avoid `source` unless the user explicitly needs legacy full-size BMP files.
- Marker: whether to include the clash point marker in screenshots/viewpoints.
- Exclusions: optional `excludeItemNameContains`, for example `["Weld"]`, when clashes containing that text in either side's item name or path should be skipped in the final report.
- Output: temp folder by default, or explicit user folder when requested.

If the user does not answer and the task is not destructive, use the safe default: existing results, `New,Active`, `limit` bounded, `boxMode=point`, `boxOffsetMm=1500`, normal screenshot only, dry-run first.

Defaults:

- `statusFilters` defaults to `New,Active`.
- `includeAllStatuses=true` includes every Clash Detective status in the selected scope, including `Reviewed`, `Approved`, and `Resolved`.
- `testName` selects one named test; `testNames` selects several named tests. Exact match is preferred, otherwise contains-match is used.
- `limit` defaults to `100` and is capped at `5000`. For screenshot/viewpoint reports, prefer batches of `500-1000`.
- `resultOffset` defaults to `0`; use `nextResultOffset` from the previous response for pagination.
- `append=false` by default. Use `append=true` for the second and later batches in the same `outputDirectory`; do not combine `append=true` with `overwrite=true`.
- `append=true` cannot be combined with `runTests=true`, because rerunning Clash Detective can change result offsets between batches.
- `confirmLargeReport=false` by default. When the filtered report scope exceeds `10000` clashes, `apply=true` fails until the user confirms and the agent retries with `confirmLargeReport=true`.
- `boxOffsetMm` defaults to `1500`.
- `boxMode` defaults to `point`: `boxOffsetMm` is the half-size distance from the clash point. Use `boxMode=items` only when the user wants the old behavior: the combined bounds of both clash sides plus padding.
- `contextTransparency` defaults to `0.5`.
- `useFullBoxTransparency` defaults to `false`. It is a legacy flag; when true for reports, `contextTransparency` is applied only to nearby owner items of the current clash, without full-model or full-box scanning. If `contextTransparency=0`, no context objects are changed. Saved Viewpoints are always saved without transparency.
- side colors default to NavisHelper clash colors: red for A and blue for B; pass `colorAHex` / `colorBHex` as `#RRGGBB` to override.
- `includeClashPointMarker` defaults to `false`; pass `true` when screenshots should show a red target marker at the clash point.
- `captureTopViewScreenshots` defaults to `false`; pass `true` when each clash should include both the normal camera shot and an orthographic top-view shot.
- `screenshotProfile` defaults to `compact`, which writes JPEG screenshots capped at 1280x720 with JPEG quality 72. This is the recommended profile for large reports.
- `screenshotProfile=fullhd` writes JPEG screenshots capped at 1920x1080 with JPEG quality 82. Use it when the user wants a larger readable report image.
- `screenshotProfile=large` writes JPEG screenshots capped at 2560x1440 with JPEG quality 88.
- `screenshotProfile=source` preserves the legacy full-size BMP behavior and can create very large reports.
- `screenshotFormat` can override the profile format with `jpg`, `png`, or `bmp`; `screenshotMaxWidth`, `screenshotMaxHeight`, and `screenshotJpegQuality` can override profile defaults.
- `runTests=false`; if set to true, it requires `apply=true` because it changes Clash Detective state. With `testName` or `testNames`, it runs only those matched tests; with no test scope, it runs all tests.
- `excludeItemNameContains` defaults to empty. When provided, matching clashes remain in Clash Detective but are excluded from `report.html`, `manifest.json` item rows, screenshots, and viewpoints. The response includes `excludedByItemNameCount` and per-filter `excludedByItemNameCounts`; tell the user how many clashes were filtered.
- `clash_generate_report` returns `operationId` for apply calls; `clash_report_status` and `cancel_clash_report` can use it, or omit it to target the active report. Cancel is cooperative: it stops before the next clash row after the current Navisworks image/viewpoint operation completes, then writes partial artifacts and returns `cancelled=true`.

Artifacts:

- `report.html`
- `manifest.json`
- `clash_boxes.json`
- `images/clash_000001.jpg`, etc. by default when Navisworks image export is available
- `manifest.json` and `report.html` include status summaries for the selected test scope and returned report rows.
- When `groupMode` is not `none`, `manifest.json` and `report.html` include `clusters[]`, and each raw clash row includes `clusterIndex`, `clusterId`, and `clusterName`. Report screenshots and viewpoints are still generated per raw clash.
- In append mode, `manifest.json`, `clash_boxes.json`, and `report.html` contain all accumulated report rows. Screenshot names use six-digit global indexes such as `images/clash_000001.jpg` so later batches do not overwrite earlier images.

Screenshot capture is best-effort through the Navisworks image export plugin. If capture is unavailable, the command still creates viewpoints and report metadata and returns warnings.

When saved viewpoints are created, the first viewpoint in the report folder is `0000 Базовый вид`, captured before per-clash overrides are applied. Clash viewpoints use a fixed Iso1-style orthographic camera for every result, while still applying the requested clash box size, section box, colors, and markers. Saved Viewpoints are saved without transparency.

Saved viewpoints are created with local appearance overrides for clash A/B colors together with camera, section state, and optional redline markers. Context transparency is not saved into Saved Viewpoints. If Navisworks cannot create a saved view, the affected clash row is reported as failed instead of silently creating a plain viewpoint.

The apply workflow runs inside the Navisworks UI thread. For large clash sets, start with a small dry-run/apply `limit`, inspect `hasMoreResults` and `nextResultOffset`, then continue in batches.

Planned extensions:

- True clustered report generation where one screenshot/viewpoint represents one cluster instead of one raw clash.
- Column-level filtering and sorting for the external `report.html` table.
- Excel/XLSX export of clash rows and screenshot metadata.
- More screenshot camera presets beyond normal/top view.

### Clash zones: spheres at the clash locations

Use `clash_zones_export` and `clash_zones_markers` when the user wants to see where
the clashes are in the model, hand a coordinator a workbook, or follow the same
problems from one model iteration to the next. The design note is
[CLASH_ZONES_PLAN.md](CLASH_ZONES_PLAN.md).

What a run is:

- `clash_zones_export` reads saved Clash Detective results (it never runs tests;
  use `clash_manage_tests operation=run` or `clash_run_batch` first when the user
  asks for fresh results) and groups them into **zones**: one object pair, then
  clash points closer than `epsMm` (300), split again above `maxZoneRadiusMm`
  (3000). Each zone gets the smallest sphere around its clash points plus
  `padMm` (100), at least `minRadiusMm` (150). `mode=points` draws one 50 mm
  sphere per clash instead.
- `apply=true` writes one run folder, by default
  `<NWD folder>\clash_zones\<runId>\`: `zones.json` (the machine record),
  `zones.xlsx` (sheets `Run`, `Zones`, `Clashes`) and `zones.ifc` (one named,
  semi-transparent sphere per zone with the `NH_ClashZone` property set).
- New, Active and Reviewed clashes are drawn by default; Approved and Resolved are
  counted, not drawn.

Safe workflow:

1. `clash_list_tests` to confirm saved, non-empty results and pick the tests.
2. `clash_zones_export` with `apply=false`: check `zoneCount`, `largestZones`,
   `weakAssociationCount` and `files`. Weak associations mean the object pair
   came from a coarse fallback; say so before treating a zone as one object pair.
3. `clash_zones_export` with `apply=true`.
4. `clash_zones_markers` with `operation=append`, `markerPath` = the run folder,
   first `apply=false`, then `apply=true`. The spheres appear as a separate model
   named `zones.ifc`; the user selects a zone in the tree or by the `ZoneId`
   property.
5. Neither tool saves the document. Saving is the user's decision: NWF keeps a
   reference to `zones.ifc`, NWD embeds the spheres.

Next iteration (a new NWD of the same project):

- Export again with `previousRunPath` = the previous run folder. Each zone then
  carries `trackId` and `compareState`: `new` (red), `persisting` (orange),
  `moved` (yellow), and zones that vanished are drawn grey as `D<zoneId>` with
  `compareState=disappeared`. A comparison workbook
  `clash_zones_compare_<previous>_<current>.xlsx` lists matches, new and
  disappeared zones.
- Runs made with different parameters are refused unless
  `allowParameterMismatch=true`, which records a warning.
- Swap the loaded spheres with `clash_zones_markers operation=replace`; take them
  out with `operation=remove`. Only models named `zones.ifc` are touched, and the
  first model of the document is never removed.
- `operation=style` with `transparency` (0..1) changes how see-through the
  spheres are.

## Saved Items

Use `list_selection_sets` and `list_saved_viewpoints` before referencing existing saved items.

Pass exact `path` values into:

- `select_selection_set`
- `activate_saved_viewpoint`

Use unique names only when the list output proves they are unique.

Saved viewpoint names and folder paths are not guaranteed to be unique in Navisworks. For Saved Viewpoints tree maintenance, prefer:

1. Call `list_saved_viewpoints` or `saved_viewpoints_export`.
2. Use returned `itemId` when renaming, moving, deleting, or sorting a specific duplicated folder/viewpoint.
3. If `itemId` is unavailable, pass an exact `pathOrName` plus a 1-based `occurrence`.
4. Call `saved_viewpoints_manage` with `apply=false` first, inspect `path`, `newPath`, `type`, and warnings.
5. Call `saved_viewpoints_manage` with `apply=true` only after the target is unambiguous.

`itemId` is generated from the current Saved Viewpoints tree position. Treat it as a read-then-write token for the current tree state, not as a permanent ID. If the user or another command changes the Saved Viewpoints tree between preview and apply, call `list_saved_viewpoints` or `saved_viewpoints_export` again before applying.

Paths use `/` as the folder separator. If a folder or viewpoint display name itself contains `/`, use `itemId` instead of path-based targeting for write operations.

`saved_viewpoints_manage` supports:

- `delete` for one viewpoint and `delete_many` for up to 5000 structured `{pathOrName|itemId, occurrence?}` targets. The complete batch resolves before any mutation.

- `create_folder`: create a Saved Viewpoints folder under `targetFolderPath`, or pass a full new folder path in `pathOrName`.
- `delete_folder`: delete an empty folder; pass `allowDeleteNonEmptyFolder=true` only after confirming children can be removed.
- `rename`: rename a folder or saved viewpoint.
- `move`: move a folder or saved viewpoint into another folder. Missing target folders are created only on `apply=true`.

Use `saved_viewpoints_reorder` to sort Saved Viewpoints in natural numeric order, so names like `1`, `2`, and `11` sort by number instead of plain text. It defaults to dry-run, recursive sorting, and folders-first ordering. Review the returned `Folders[].Before` and `Folders[].After` plans before applying.

Use `saved_viewpoints_export` when the user needs an external editable/auditable list. Supported formats are `csv`, `json`, and `md`; CSV is intended to open cleanly in Excel.

Keep the two Navisworks set concepts separate:

- `create_selection_set` stores concrete model items as a static Selection Set. With `matchHandles`, it saves search results directly without first changing the active Navisworks selection; without `matchHandles`, it saves the current selection. It can save into `folderPath` and overwrite an existing set in that folder when `overwrite=true`.
- `create_search_set` stores a reusable dynamic Search Set from persistable `find_items`-style conditions. It supports `equals`, `contains`, `wildcard`, and `defined`; every display `category` + `property` is resolved from a real model property before persistence, so Navisworks does not create a phantom duplicate category. To guarantee the fast path without display-name traversal, provide only `categoryInternal` and `propertyInternal`. If display and internal names are both supplied, display names intentionally retain priority. Clean internal names are saved with `HasPropertyByName`; names containing replacement characters (common in RVM AVEVA properties) are saved through opaque runtime IDs. `Item/Name` and `Элемент/Имя` are still stored through Navisworks internal property names so those standard targets work across English/Russian UI languages. `runtime_resolved_condition_count` counts only the opaque runtime-ID bindings. `equals` uses display-string matching unless `dataType` is explicitly numeric/bool/datetime. Persisted search sets currently support `combineOperator=all` only.

Use `list_selection_sets` before modifying sets or folders. Its `itemId` is duplicate-safe for the current tree state; refresh the list after any create, move, delete, or reorder. For large trees, page with `offset` or narrow results with `pathPrefix` / `nameContains` before asking for an `itemId`. Use `selection_sets_manage` for `create_folder`, `delete_folder`, `delete_set`, `delete`, `rename`, and `move`; prefer `itemId` when cleaning up duplicate or mojibake names. Use `selection_sets_reorder` for natural numeric sorting of folders and sets.

`select_selection_set` is intended for concrete static Selection Sets or dynamic Search Sets. When a folder matches, dry-run returns metadata without expanding all child sets by default; pass `allowFolderExpansion=true` only when the user explicitly wants the folder expanded and accepts that it may be slow on large models.

## Duplicate Geometry

`find_duplicate_geometry` finds stacked copies, such as a model appended twice or pipelines copied in place, without running a clash test. It is read-only. It groups geometry items whose bounding box, rounded to `gridSize` (default 0.01 model units), and primitive count are equal. This is a heuristic, not a mesh comparison: different items of the same size in the same place also group.

- `mode=all` reports every group; `within_root` keeps copies inside one model root; `across_roots` keeps only groups that span two or more roots, such as a file appended twice.
- `sameParentAndName=true` marks copies with the same name under the same printed parent path, for example the paired fittings E3D writes to RVM.
- The first 25 groups carry a `matchHandle`. Pass it to `select_items`, then `zoom_to_selection` or `create_selection_set`.
- On large models, narrow the scope with `matchHandles` or the current selection. `scanTruncated` means the scan stopped at 200,000 items or at the deadline.

## Isolating a Zone on Large Models

`isolate_by_box` walks every node inside the box so it can reveal hidden items there. When most of a large model is inside the zone, pass `revealHiddenInside=false`. Subtrees fully inside the box then stay visible as a whole, are not walked, and are counted in `prunedInsideSubtreeCount`, while hidden items inside them stay hidden. Compare `scannedItemCount` between the two dry-runs before applying.

## Saving an NWD with Textures or for an Older Version

`save_document_as` writes `.nwd` with two optional settings:

- `embedTextures=true` publishes the file with its textures embedded, like the Publish dialog's "Embed Textures" option. The file stays resavable. Use it for files that will be opened on another machine.
- `fileVersion`, a year from `2015` to `2027`, writes the format of that Navisworks version. For example, a `"2018"` file opens in Navisworks 2016 and later; a file saved in the 2027 format does not open in 2026.

The response reports `published`, `texturesEmbedded` and `fileVersion`. Automation scripts, for example a nightly NWF to NWD conversion, get the same through the plugin's add-in: `ExecuteAddInPlugin("PublishNwd.CBC", @"D:\out\model.nwd", "embedTextures", "version=2018")`. It returns `0` on success and `1` on error, without dialogs.

**External batch builds.** In one Navisworks 2026 installation, `FiletoolsTaskRunner.exe /lang en-US` returned exit code 0 without producing an NWD. Running without `/lang` and with a UTF-16 input list worked there. Check that each run creates a fresh, nonempty output before accepting it. This observation concerns the external runner only.

## Write Safety

Write-oriented tools default to dry-run. First call without `apply` or with `apply=false`.

Only call `apply=true` after checking:

- affected counts
- `affectedRootSummaries`: up to 20 largest affected root/source-file groups, plus `affectedRootCount` and `affectedRootSummariesTruncated`; this safety summary has its own cap and does not use `previewLimit`
- preview item names
- selected item count
- saved viewpoint override flags when view visibility matters

For existing user sessions, avoid apply-regression behavior unless the user asked to change the current Navisworks state.

For `isolate_selected`, the root summary describes the re-hide portion of the operation. Review `previouslyHiddenItemCount` as the separate show-all portion before applying.

For the common "find and save these objects" workflow, call `find_items` or `find_root_items_by_name`, then pass returned `matchHandles` into `create_selection_set` to save a static snapshot. Use `create_search_set` only when the user explicitly wants a reusable dynamic search rule. After `create_search_set(..., select_after_create=true, apply=true)`, call `markup_selection(..., mark_style="target", arrow_callout=true, target_crosshair=false, source="current_selection", apply=true)` to save a viewpoint with persistent ellipse and line-based arrow redlines: large items are marked separately and nearby small items are grouped. With `auto_top_view=false`, the current orthographic or perspective camera and enabled clipping box are preserved. `live_markers(..., apply=true)` is a runtime-only QA overlay and must not be presented as saved deliverable content; hide it with `live_markers(visible=false, apply=true)`. For "show me only what was found", use `select_items`, then `hide_unselected` or `isolate_selected`. `zoom_to_selection` is available as a separate obvious step.

## After Long Runs

After many calls, timeouts, or suspicious latency:

1. Call `mcp_health_check`.
2. Call `mcp_recent_calls` with `lineCount=100`.
3. For any timed-out or disconnected write call, call `last_operation_status` before retrying -- with its `requestId` if you have one, with no arguments otherwise.
4. If health is degraded or the host stopped responding, call `list_navisworks_hosts`.
5. If no host matches, restart Navisworks and reopen the model.

For local regression, use:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\navishelper_mcp_regression.ps1 -FilePath "<PATH_TO_TEST_MODEL.nwd>" -Version 2027 -StressCount 20 -MixedStressCount 100
```

Reports are written to `artifacts/mcp-stress` unless another `-ReportDirectory` is provided.

For long memory-oriented runs, add checkpoints and a threshold:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\navishelper_mcp_regression.ps1 -FilePath "<PATH_TO_TEST_MODEL.nwd>" -Version 2027 -StressCount 20 -MixedStressCount 300 -MemoryCheckpointInterval 25 -MaxMemoryDeltaMb 500
```

For expected failure behavior, run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\navishelper_mcp_failure_modes.ps1 -FilePath "<PATH_TO_TEST_MODEL.nwd>" -Version 2027
```

The failure-mode runner checks:

- multiple hosts require explicit `instanceId`
- empty/no-model Navisworks sessions return degraded health instead of hanging
- closed/stale hosts return a stable targeting/connectivity error
