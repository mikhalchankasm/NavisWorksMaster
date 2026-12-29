# NavisHelper MCP Tool Contracts

This document records the agent-facing input and output contract for the NavisHelper Clash Detective MCP tools.

Source of truth in code:

- MCP tool input parameters: `NavisHelper.McpServer/Tools/*.cs`
- Host request/response DTOs: `NavisHelper.Contracts/*.cs`

Field names below use the MCP/client-facing lower camel case convention. The C# DTO classes use PascalCase internally.

`mcp_diagnostics` and `mcp_health_check` expose `protocolVersion`, `mcpServerVersion`, and host `pluginVersion`. `protocolVersion` is the additive MCP-server to in-process-host wire contract version. Host status/health/discovery surfaces expose `hostLogFilePath` when the host plugin can compute the NavisHelper log path. If `mcpServerVersion` and `pluginVersion` differ, reinstall/update the NavisHelper bundle and MCP server from the same distribution package before running write tools.

## `animator_create_scene`

Document write in `viewpoints`, requiring a host, active document and current selection;
the entire tool is hidden/refused in read-only mode. Navisworks 2026/2027 only;
2024/2025 explicitly fail. Creates one native Animator scene with one selection translation track.
Inputs: unique nonblank `name`, `keyframes` (2..100 typed objects with required finite
`timeSeconds`, `xMm`, `yMm`, `zMm`), `apply=false`, `previewToken=""`,
`instanceId=""`, `navisworksVersion=""`. Times strictly increase from zero;
the first translation is zero. Supply a name of up to 128 characters without controls.
Select 1..100 non-root items. Each offset is an absolute displacement from the starting
position in millimetres (up to 1,000,000 per axis in either direction). Include at least
one nonzero translation. Duration is at most 3,600 seconds. Interpolation is linear.
Private transport uses `time_seconds`, `x_mm`, `y_mm`, `z_mm`; MCP inputs use camelCase.

Preview returns `previewToken`; explicit `apply=true` requires the matching nonblank token,
same host/document, exact selection, scene name and keys. TTL is 2 minutes, single use;
one pending preview per host, so a new preview supersedes the old one. Changed selection
requires a fresh preview and confirmation. Duplicate names and missing, expired or replayed
tokens are rejected. Errors propagate; after timeout inspect `last_operation_status` on
that host, never retry an uncertain write. No automatic saving or playback.

Response fields: `name`, `keyframeCount`, `verified`, `applied`, `sceneCount`,
`objectTrackCount`, `selectedItemCount`, `summary`, `frames`, `durationSeconds`, `previewToken`.
Inspect `applied`/`verified` and host summary; separately call `animator_list_scenes` on
the same host/document to read back the scene and object track. Metadata does not prove
motion or clearance. Runtime acceptance is deferred to an agreed L3 window on a private copy.

## `animator_list_scenes`

Read-only scene discovery in `viewpoints`, requiring a host and active document;
available in read-only mode. Inputs: `offset=0` (nonnegative), `limit=50` (1..100),
and ordinary `instanceId` / `navisworksVersion` targeting. No apply or UI arguments.

`AnimatorScenesResponse` returns `status` (`ok`, `empty`, `unavailable`), `message`,
`total`, `nextOffset` (nullable), `hasMore`, and `scenes`. Rows retain the host's
`name`, `sceneId`, `index`, `kind`, `selectionCount`, `cameraCount`, `sectionCount`,
`unknownCount` and `warning`. Scene IDs are opaque, position-dependent references for one document. Kinds are `object`,
`mixed`, `camera`, `section`, `unknown`; preserve unknown future values as data.
Camera/section/unknown rows are not object scenes; mixed scenes require
`selectionCount > 0` to confirm a selection track. Counts describe metadata, not verified movement.
Preserve duplicate names. Pair each index with the document context from
`active_model_context` on the same `instanceId` before paging. The scene
response contains no document identifier. Recheck context between pages and
restart if continuity is uncertain. Total counts all discovered scenes.

Follow `nextOffset` while `hasMore` on the same unchanged host/document; restart
after changes because indices and offset pages are not persistent identities or
a snapshot. `empty` is an available empty collection; `unavailable` requires
reporting `message`, including inability to distinguish kinds. The host rejects incomplete snapshots over 1,000 scenes or 10,000 tracks per kind. Names are bounded at 512 characters. This does not
activate Animator, change view/selection/document, play or edit scenes, or prove
motion, simulation or clearance. `viewpoint_animation` keeps its existing camera
animation contract. Native API/version support and L3 acceptance belong to #1144.

## `animator_check_path`

Transient `View` effect in `viewpoints`; hidden/refused in read-only mode. Requires
Navisworks 2026/2027 and #1165 host support. Inputs: fresh `sceneId`, required explicit
`instanceId` (no automatic selection or doc/title aliases), `stationaryPaths` (1..100
canonical non-root index paths such as `0/2/4`), `steps=24` (2..100 intervals),
`navisworksVersion=""`. Keep the document unchanged between discovery and this call.
Uses the existing playback bridge with explicit stationary scope; legacy playback is unchanged.

Returns JSON `{ok, errorCode, message, evidence}`; `evidence` is the complete
`AnimatorPlayResponse`, including measured positions/times and `pathCheck` with
`method`, `coverage`, moving/stationary leaf paths, pair/triangle counts, `skippedTriangleCount`, `samples`,
`complete` and `restored`. Path samples contain `timeSeconds`, `intersections` and
`candidates`; each pair has `movingPath`, `stationaryPath`, `initialIntersection`.
Candidates are never confirmed intersections. Both endpoints are included (steps+1 samples).
Missing/old-host, incomplete, mismatched scene/scope/timing or unverified restoration
returns MCP `isError=true`, `ok=false`, retaining available evidence, including restoration flags.
Runtime errors and cancellation propagate without retries. Inspect `last_operation_status`
after timeout/disconnect; never retry uncertain playback. Native L3 acceptance is pending.

Surface triangles only, with 1e-6 mm projection tolerance; limits are 10,000 pair-samples,
32,768 total triangles, 8,192 triangles per leaf and 2,000,000 work units. Triangles whose
area is zero in double precision are skipped and counted, unless an item has nothing else. Unsupported or
incomplete checks fail. Samples establish neither continuous clearance nor fit between
samples, solid containment, engineering approval or removal/installation feasibility.

## `animator_play_scene`

Transient `View` effect in `viewpoints`, requiring a host and active document; hidden/refused
in read-only mode and excluded profiles. Navisworks 2026/2027 only; 2024/2025 explicitly fail.
Inputs: required `sceneId` from `animator_list_scenes` on the same unchanged host/document
(`REF:` followed by exactly 64 uppercase hexadecimal digits), `steps=24` (integer, 2..100),
`instanceId=""`, `navisworksVersion=""`. Invalid IDs and step bounds fail before dispatch.
No apply or preview. Supports one explicit object translation track such as `animator_create_scene`.

`AnimatorPlayResponse` returns `sceneId`, `durationSeconds`, `steps`, `geometryCount`,
`samples` (`timeSeconds`, `xMm`, `yMm`, `zMm`), `peakMm`, `endMm`, `movementObserved`, `restored`.
Samples measure actual geometry translations, not merely keyframe metadata. `peakMm` and
`movementObserved` describe sampled motion; `endMm` is displacement at the final sampled time,
before stopping. `restored` separately reports post-stop restoration to the starting geometry state.
A scene can end at a nonzero displacement and still be restored; zero end displacement alone
does not prove post-stop restoration. This is stepped playback and measurements, not a movie,
real-time player or clearance test. No panel activation, selection change or saving.
Target, cancellation and host errors propagate. Never retry an uncertain playback; inspect
`last_operation_status` on that host after timeout/disconnect. Native acceptance remains separate at L3.

## `quantification_list_items`

Read-only Quantification Workbook item listing in `reports`, requiring a host and
active document. Accepts ordinary `instanceId` / `navisworksVersion` targeting and
remains available in read-only mode. It does not activate a window or change the workbook.

Inputs are `afterRowId=0` (nonnegative 64-bit row ID), `limit=50` (1..100),
`nameContains=""` (literal case-insensitive name substring), `wbs=""` (exact case-sensitive WBS),
`rowId=null` (optional exact 64-bit row ID), and `includeVariables=false`.
Empty string filters mean no restriction. There are no SQL, file, UI, aggregation
or write arguments. Row IDs are workbook identifiers, not model-tree paths.

The `QuantificationResponse` returns `available`, `reason`, `totalItemCount`,
`matchedItemCount`, `returnedItemCount`, `items`, `hasMore`, and `nextAfterRowId`.
Totals describe the workbook, matches describe the filters, and returned count
describes this page. Counts are independent of the starting cursor except for
`returnedItemCount`. Each item has `rowId`, nullable `parentId`, `wbs` and `name`.
With `includeVariables=true`, `variables` contains `name`, `displayName`, the SDK
display string `value` and enum label `activeUnits` for each variable. Keep values
and units together. Missing data does not imply zero or dimensionless quantities.

A single read-only scan of the item table is ordered by increasing row ID. The
reader releases its query before requesting variables for individual rows.
Limits are 100,000 items, 16,384 UTF-16 code units per string, 4 Mi code units
for scanned text and 256 variables per returned item. The conservative page
budget below 1 MiB can shorten a page. A row that cannot fit by itself fails
the request. Try a smaller scope or omit variables if a row is too large.

Start with `afterRowId=0`; while `hasMore`, pass `nextAfterRowId` as `afterRowId`
with unchanged filters and the same host/document. The cursor is a row ID, not an
offset. `available=false` requires reporting `reason`; it does not establish an
empty workbook. An available empty match is distinct from module unavailability.
Paging has no snapshot fingerprint: after workbook/document changes, discard
collected pages and restart. Compare counts and distinct row IDs on an unchanged
workbook before claiming completeness. See the client guide for safe verification.
Technical acceptance is offline; runtime availability, values and units await L3.

## `timeliner_list_tasks` / `timeliner_export_csv`

Both tools belong to `reports`, require an active document, and accept ordinary
`instanceId` / `navisworksVersion` targeting. Only listing is available in read-only
mode. Export has `Files` effects and requires host approval, including preview.
Neither tool controls windows or changes the schedule.

Listing accepts `offset=0`, `limit=100` (1..200), `nameContains` (literal, ordinal
case-insensitive), exact case-sensitive `taskType`, `status` and `indexPath`, nullable
`enabled`, and `expectedSha256`. Empty string filters mean all tasks. Index paths
are canonical zero-based slash paths, such as `0/2`. It returns `available`, `reason`,
`scheduleSha256`, `totalTaskCount`, `matchedTaskCount`, `returnedTaskCount`, `tasks`,
`offset`, `nextOffset`, and `hasMore`. Offsets count matched rows in snapshot preorder.
The fingerprint always covers the complete schedule CSV, independently of filters
or pages. Pass it as `expectedSha256` on subsequent pages; stale fingerprints fail.
Pages stop below 1 MiB using a conservative JSON bound; a single oversized row fails.

Export accepts required `outputPath` (absolute `.csv` in an existing directory),
`apply=false`, `overwrite=false`, and `expectedSha256`. Preview writes nothing.
Apply requires the exact lowercase SHA-256 from preview or listing of the unchanged
complete schedule; missing or mismatched hashes fail before publication. Export always
includes every task. Results contain `available`, `reason`, `applied`, `outputPath`,
`taskCount`, `sha256`, `fileSizeBytes`, and `verified`. Hashes cover all CSV bytes,
including UTF-8 BOM. Apply stages, reads back and checks bytes before atomic publication;
`verified=true` only on successful apply. Existing files require `overwrite=true`.

CSV uses comma separators, CRLF records including the last, and these ordered columns:
`IndexPath, ParentIndexPath, Depth, Name, DisplayId, SynchronizationId, TaskType, Status,
Enabled, PlannedStart, PlannedEnd, ActualStart, ActualEnd, ProgressPercent, TotalCost`.
Non-null fields are quoted; embedded quotes double and CR/LF remain verbatim. Null is
unquoted empty; empty text is quoted empty. Text beginning with an apostrophe, TAB/CR/LF,
or a formula marker (`= + - @`) after whitespace gains one leading apostrophe; remove
exactly that prefix when decoding quoted text beginning with an apostrophe. Scalars
use invariant formatting, enabled is lowercase boolean, dates retain reader round-trip
strings. Invalid Unicode, other controls, nonfinite numbers and incomplete trees fail.
Limits are 100,000 tasks, depth 128 (root 0), and 4 Mi text characters. Cancellation,
limit, malformed data and I/O failures never return a partial successful schedule.
Missing or unsupported Timeliner/module dependencies return `available=false` and
`reason`, with no fingerprint or file writes. Technical acceptance is offline; L3 is deferred.

## `timeliner_bind_animation` / `timeliner_simulate_animation`

Both tools belong to `reports`, require a host/document on Manage 2026/2027, and accept
`instanceId=""`, `navisworksVersion=""`. Use `reports,viewpoints` for schedule and scene
discovery together. Both are hidden/refused in read-only mode and excluded profiles.
Required inputs: exact canonical task `indexPath` from `timeliner_list_tasks` and
`sceneId` from `animator_list_scenes` (`REF:` plus exactly 64 uppercase hex digits).
IDs must belong to the same unchanged host/document; names alone are insufficient.

Binding has `Document` effects and requires host approval, including preview. Inputs:
`apply=false`, `previewToken=""`; explicit apply requires the matching token (32 lowercase
hex digits), single use within 2 minutes. Preview returns `available`, `reason`, `task`,
`scene`, `priorSceneName`, `priorBehavior`, `readbackBehavior`, `previewToken`, `applied`,
`verified`. Review the exact task/scene and existing link before confirming. Check
`applied/verified`, then re-preview the same pair to reread the link. A different existing
link cannot be replaced. This persists a native link; it is not a general schedule editor.

Simulation has transient `View` effects, no apply/token, and `steps=24` (integer 2..50).
It requires one enabled linked animation with Scale behavior, one object translation,
planned view, no active user simulation, and room for dates 1 second before and after
the task. Returns `indexPath`, `sceneId`, `status` (`success` or `unobserved_motion`),
`geometryCount`, `restored`, `samples` with `requestedDate`, `observedDate`, `taskActive`,
`displacement`, plus `clockMode`, `datesVerified`, `clockInitialized`, `clockBefore`, `clockAfter`.
`observedDate` is always the raw native UI clock; `requestedDate` is the seek supplied to
native simulation. `clockMode="exact"` and `datesVerified=true` mean every date was read
back exactly. `clockMode="stationary_range_start"` and `datesVerified=false` mean every
reading stayed at the verified simulation range start, not that per-date readback succeeded.
Mixed, drifting or other clock readings fail. In stationary mode success additionally
requires inactive pre/post samples and task end, active task start and every strict interior,
and measured interior motion relative to task start; constant offsets cannot prove motion.
These measure dated geometry motion; metadata or a verified link alone does not prove motion.
Inspect dates, activity and displacement together; unobserved motion is not success.
Restoration verifies geometry, inactive UI/Animator, stopped native state, view and clock.
A warm stopped clock must restore exactly. Only an initially inactive, stopped Unix-epoch
clock may initialize on native activation to the verified range start; `clockInitialized=true`
explicitly reports that exception, with raw `clockBefore`/`clockAfter`. Unknown ranges or
other clock changes fail restoration. Cleanup also runs on cancellation and failures.
No saving, movie or clearance test.
Malformed inputs fail before dispatch. Cancellation and host errors propagate without retry;
after timeout/disconnect inspect `last_operation_status` on that host before any new action.
Runtime acceptance of this MCP workflow remains pending an agreed curator L3 window.

## `saved_viewpoints_manage` — `rename_many`

Pass `operation="rename_many"`, `items=[{itemId, newName}, {pathOrName, newName}, ...]`
and optional `apply=true` (default false). Accepts 1–5000 existing leaf viewpoints,
including unchanged rows. Sources and names belong inside `items`; top-level source,
name and destination fields and per-row `occurrence` are rejected for this operation.
Other operations retain their existing behavior.

The host indexes the saved tree once and validates every row before opening a
transaction. `pathOrName` matches an exact printed path first, otherwise an exact
name, case-insensitively; multiple matches require a current-tree `itemId`.
Unknown IDs never fall back to a path. If both source fields are present, the path
or name must match the identified item. Duplicate sources, folders/animations,
missing or ambiguous sources, blank names, control characters, and case-insensitive
final sibling conflicts (including folders and unselected siblings) fail without writes.
Only affected parents are checked for conflicts. Parents are grouped by identity,
not their printed path. Swaps, cycles and case-only renames are supported.
Names are literal, with no trimming or slash/backslash normalization; a slash in a
leaf name remains part of that name. An ambiguous printed path needs `itemId`.

Both preview and apply return every row in input order: `itemId`, old `name`/`path`,
`newName`/`newPath`, `type`, and `renamed` (true only for a successfully changed row).
`matchedItemCount` counts all rows, `plannedRenameCount` counts changed names,
`unchangedItemCount` counts unchanged rows, and `renamedItemCount` is zero in preview
and the successful write count in apply. `changed` is null in preview and a boolean
in apply. Oversized mappings are rejected before writing when the serialized plan exceeds the host frame limit less 64 KiB for metadata. No-op batches skip the transaction.

Apply uses `DocumentSavedViewpoints.EditDisplayName` and one native transaction;
identity, parent, order and stored viewpoint content are preserved without copies,
moves or activation. Names, native identities and sibling order are verified before
commit. Cancellation/deadline checks run before and between writes and before commit.
The SDK has no abort: on write, verification, cancellation or commit failure, the host
explicitly restores all attempted names in reverse order, including a write that threw,
verifies the original snapshot, and attempts to commit the recovery even if incomplete.
The call fails and reports the original error plus recovery/commit errors. Recovery is
best effort: **there is no automatic rollback guarantee**. After any failure, inspect
the saved tree before retrying. SDK runtime behavior requires curator L3 verification.

## `list_saved_viewpoints`

`includeAudit=false` preserves the default tree listing (200 rows, maximum 1000).
Set `includeAudit=true` for at most 100 rows with per-view `audit`; folders have no audit.
`offset` defaults to 0 (negative values clamp to 0). Follow `nextOffset` until
`truncated=false`; offsets count folders and views in the existing tree order.
Audit/paged responses echo `offset`. Pages also stop at a conservative 512 KiB
serialized row budget; `nextOffset` advances only over returned rows. A single oversized
row fails explicitly. Keep the saved tree unchanged while paging.

`includeComments=true` adds `comments` to folders and views, with pages limited to
100 rows. `commentContains` is a literal, ordinal case-insensitive body substring
(1..256 characters, not blank); `commentId` is an exact SDK `Comment.Id`, supplied
as a canonical unsigned decimal **string**, without signs, spaces or leading zeros
(except `"0"`). IDs cover UInt64, preserving both the 2024–2026 Int64 and 2027 UInt64
SDK representations without JSON numeric precision loss. Both filters imply comment
inclusion even if `includeComments=false`; when combined they match the same comment.
All stored comments are searched before preview truncation, including older comments.
Internal ignore-rule payloads and `[NavisHelper Ignore] ` records are excluded from
previews, search and counts. Invalid filters fail with `SCHEMA_VIOLATION`; unreadable
comment collections or required comment fields fail the call rather than looking empty.

Each `comments` contains `totalCount` (visible comments), `matchedCount` (matching both
filters, or all visible comments), `returnedCount`, `truncated` and `items` in stored
order. At most 20 matching comments are returned: each has `id` (decimal string),
`author` (up to 256 characters), `body` (up to 1000), `status` (up to 128), and
`truncated` for shortened fields. Body previews include the matching substring,
with up to 100 preceding characters. Collection truncation also covers shortened
fields. Author strings and SDK author objects with `DisplayName` are supported.

With filters, `totalItemCount` still counts the original tree; `matchedItemCount`
counts matching folders/views. `offset`/`nextOffset` count matching rows in original
tree order. IDs, paths, indices and audit association retain original tree identity,
including duplicate names. Without filters, existing pagination is unchanged.
Comment reads never activate a viewpoint or modify the document. L3 is deferred;
offline tests provide technical acceptance, not Autodesk runtime confirmation.

The audit reads only stored camera `position`, `projection`, `heightField`
(orthographic vertical span in document units, perspective vertical angle in radians),
`clippingEnabled` and `clippingMode`. Existing override flags remain on each row.
Unreadable fields are null/omitted, never values from the current view.
`markupStatus=available` means a native redline list was readable, including an empty
collection with zero counts. `arrowCount` and `rectangleCount` include native primitives
and ordered native line sequences matching NavisHelper rectangle and arrow geometry.
`otherMarkupCount` includes unrecognized lines and unknown types. Missing, malformed or oversized native lists (over 10000 entries) gives `markupStatus=unavailable` with
unknown counts. SDKs without stored redline access also return unavailable.
No view is activated and no model geometry is scanned.

With `includeItemIds=true`, `itemId` is a positional, document-local tree address
(for example `sv:0002.0005`), not a persistent GUID. Refresh the listing after
insertion, deletion, reordering, moving or renaming saved items, and before an
explicit `markup_selection` update. A reused position with the same label and
parent path cannot be distinguished by the positional ID alone. When the SDK
supplies a nonempty saved viewpoint GUID, `stableItemId` contains `sv-guid:<guid>`.
Use it as the `itemId` input to `markup_selection` to follow a viewpoint across
reordering in this document. Never assume persistence across copies or imports.

## create_search_set

Optional `conditionGroups` contains OR groups, ANDed with each other and with `conditions`.
For example, `conditions=[D]`, `conditionGroups=[[A,B]]` persists `(A AND D) OR (B AND D)`.
Group mode accepts only blank or `and` logicalOperator values and nonempty groups with nonnull conditions; the Cartesian product is limited to `MaxBranches = 64`. The response's `branchCount` reports the number of distributed branches (1 without groups). Without groups, existing flat conditions and logical operators are preserved.

## viewpoint_animation_export

Previews exporter options or synchronously exports a saved viewpoint animation. Requires a host and active document, belongs to `sections`, and declares `Files | View` effects, so it is unavailable in read-only mode. Inputs: `animation=""` (saved animation path or unique name), `format="png"`, `outputDirectory=""`, `apply=false`, `overwrite=false`, `width=0`, `height=0`, `fps=0`, `antiAliasLevel=0`, `exporter="lcodpanim"`, `exporterOptions=null` (list of `name=value`), `listFiles=false`, plus standard `instanceId` and `navisworksVersion`.

Validation returns the first problem as `SchemaViolation`, in order: `animation is required.`, `format must be png, jpg or avi.`, `outputDirectory must be an absolute path.`, `width and height must be 0 or between 16 and 4096.`, `fps must be 0 or between 1 and 60.`, `antiAliasLevel must be 0, 1, 2, 4, 8, 16, 32 or 64.` Null or zero settings keep the exporter's values. Format is trimmed and lowercased; blank defaults to `png`. An explicit directory must be fully qualified (drive plus separator, or UNC server/share); drive-relative and root-relative paths are rejected. The animation resolves through the existing saved-viewpoint resolver, preserving its ambiguity errors; a missing animation reports `SavedViewpointNotFound` with `Saved viewpoint animation was not found.`

Then validation checks, in order: `exporter must be lcodpanim, lcodpavi, lcodpexpng or lcodpexjpg.`, `exporterOptions accepts at most 20 entries.`, `exporterOptions entries must be name=value; names use letters, digits, '.', '_' and '-'.` Exporter is trimmed and lowercased; blank defaults to `lcodpanim`. Each option splits at the first `=` and trims both sides; names must be nonempty. Values parse as invariant integers, then case-insensitive booleans, otherwise strings (including empty strings). Nonzero width/height/fps/antiAliasLevel settings become options first. For `lcodpanim` only, `export.image.format` then defaults to `image_anim_adapter_lcodpexpng` for png, `image_anim_adapter_lcodpexjpg` for jpg, or `lcodpavi` for avi, and `export.image.renderer` defaults to `lcodpopengl`. Extra options replace a matching name in place or append a new name in input order, including overrides of these defaults. Other exporters receive no format or renderer defaults. Names match case-sensitively; the last duplicate wins.

An explicit output directory is trimmed and normalized with `Path.GetFullPath`. Otherwise it defaults to `viewpoint_animations/<safe animation name>` beside the document; invalid filename characters become underscores, outer spaces/dots are removed, and an empty name becomes `animation`. A document without a file path requires an explicit directory, otherwise `SchemaViolation` reports `Specify outputDirectory when the document has no file path.` Both preview and apply refuse Windows, Program Files, Program Files (x86), `%APPDATA%\Autodesk\ApplicationPlugins`, `%LOCALAPPDATA%\NavisHelper`, and their descendants (by path; a junction or symbolic link into them is not resolved) with `SchemaViolation`: `outputDirectory is inside a protected folder (Windows, Program Files or the NavisHelper install).` Preview creates no directory.

Common output: `animation` (resolved path), `frameCount` (viewpoint frames), `cutCount`, normalized `format`, `outputDirectory`, `outputDirectoryExists`, `currentAnimation` (previous COM animation name, null when absent), `plugins`, `message`, `warnings`. Every dry-run probes `lcodpanim`, `lcodpavi`, `lcodpexpng`, `lcodpexjpg`, and `lcodpcuranim`, regardless of format. Each plugin reports `plugin`, `options`, `truncated`, and `error`; a plugin failure records its error and continues to the next plugin. Each option reports `name`, `userName`, `parent` (empty at root), `type`, and `value`. Nested vectors have type `Options` and empty value; children name their immediate parent. At most 200 options and three levels are reported per plugin; skipped options set `truncated=true`. Null values use type `null` and empty text, booleans use lowercase text, and formattable values use invariant culture and their CLR type name.

Dry-run reads COM IO options and the `lcodpanim` dialog store via `get_PluginOptions`, and releases obtained COM objects without changing options or the current animation. Both dry-run and apply report `storedOptions`: ordinally sorted `key=value` entries from the store before the call, using the value formatting above. A store snapshot failure adds a warning; apply then skips store restoration. Store keys (such as `width`, `height`, `lastdir`, `renderer`, `aa_level`, `format`, `fps`, `source`) differ from per-call IO option names. It writes no files. Its message and warning are `Reported the exporter options; nothing was exported.` and `Dry-run: nothing was exported; pass apply=true to export.` A plugin that returns no option vector reports the error `The plugin returned no options.`

With `apply=true`, an existing file whose name starts with the safe animation name and whose extension matches the requested format requires `overwrite=true`, otherwise `SchemaViolation` reports `Output files for this animation already exist in outputDirectory; pass overwrite=true to replace them.` Apply creates the directory but never deletes files. If no output was produced, only an empty directory created by this call is removed, non-recursively; existing directories and directories containing any entry are kept. It finds the COM animation by sibling position and name at every folder in its parent chain; a missing COM animation reports `CommandFailed`: `The animation was not found in the COM saved views.` It sets `CurrentAnimation` for `DriveIOPlugin(exporter, outputFile, options)` using that exporter's per-call option vector. Apply snapshots the selected exporter's dialog store before applying options. Assignments always use the merged typed options, animation-exporter defaults and explicit overrides; they set existing properties or create and add absent properties. `GetIOPluginOptions` returns a copy, but `DriveIOPlugin` writes its values back to the store used by the Export Animation dialog and persisted by Navisworks.

In `finally`, before restoring the current animation, apply compares the snapshot with the dialog store by formatted value text (missing keys count as changed). For each changed snapshot key in ordinal order, it fetches a fresh store vector, puts back that key's original value, and calls `set_PluginOptions`. Each key is attempted separately so a rejected value does not prevent later keys being restored; exceptions are logged per key. Apply then reads the store again: `optionsRestored=true` only when every snapshot key matches and the export added no key, and `restoredOptions` lists `key=value` entries actually put back and confirmed by readback. Both fields default to false/empty in dry-run or when restoration cannot be verified. Remaining differences, including keys the export added, add `The Export Animation dialog keeps this call's values: k1=v1, k2=v2.` to `warnings`, with ordinally sorted keys, formatted current values and empty text for missing keys. On Navisworks 2027 the store's `format` key cannot be written back through COM (`set_PluginOptions` and `set_PluginOption` both throw, even with the current value; #411 L3), so a call whose format differs from the dialog's leaves the dialog on this call's format and reports it in that warning with `optionsRestored=false`. Store read/verification failures add diagnostic warnings. These restoration failures do not replace the export result.

Then apply assigns the previous animation and reads back its name into `currentAnimationAfter`. If it differs from the previous name (null and empty compare equal), apply retries once with a copy of the previous animation when available and reads back again. A remaining mismatch adds `The previous current animation could not be restored; Navisworks keeps '<name>' selected.` to `warnings` only when the previous name was nonempty. A previous null or empty name never produces this warning. Restoration exceptions never replace the export result; inability to read back adds a diagnostic warning.

Apply adds `applied=true`, `exported`, `outputFile` (`<safe animation name>_.png`/`.jpg`, or `<safe animation name>.avi`), `exportStatus` (the `nwEExportStatus` name), `fileCount`, `firstFile`, `lastFile`, `filePattern`, `totalBytes`, `formatMatches`, `elapsedSeconds` (only the exporter call), `appliedOptions` (`name=value` for set, `+name=value` for added), `optionsAfter` (the post-call vector, with the same option fields and 200-option/three-level limits as preview; truncation or a read failure adds a warning), and `currentAnimationAfter`. `files` is empty by default; `listFiles=true` includes every produced file with filename-only `name`, `bytes`, `kind`, ordered by numeric frame number (AVI is a single file). `firstFile` and `lastFile` are filename-only endpoints in that order, null when no files were produced. Summary fields are null by default in dry-run. Files have the animation prefix and are new or rewritten by the export, compared with a snapshot of the folder taken before it; a file that cannot be read reports kind `unreadable`. The first 12 bytes detect `png`, `jpg`, `avi`, `bmp`, or `unknown`; `formatMatches` requires at least one file and every detected kind to match the requested format. Counts, bytes, format verification and export status use all of this call's files even when `listFiles=false`. The `lcodpanim` format/renderer defaults use the values measured on Navisworks 2027 (#404 L3 round 5); the format option is added when absent from the IO vector. `exported=true` requires `eExport_OK` and at least one file, with message `Exported the animation.` Otherwise apply returns its data with `applied=true`, `exported=false`, and message `The animation exporter returned <status>; nothing was exported.` Exporter failure statuses are not errors; validation and animation lookup errors remain exceptions. The host timeout is 600000 ms; export blocks the Navisworks UI thread. Plugin compilation and live export behavior require curator SDK/L3 verification.

Navisworks appends an unpadded frame number to the image output base, producing `<safe animation name>_1.png`, `_2.png`, etc. After the export, this call's PNG/JPG files matching `<safe animation name>_<digits>.<format>` (case-insensitive) are renamed to `<safe animation name>_0001.png`, `_0002.png`, etc. Padding uses at least four digits, or the number of digits in this call's matching frame count if larger. `filePattern` uses `#` placeholders, e.g. `Flight_####.png` or `F_#####.jpg`; AVI keeps `<safe animation name>.avi`. A missing rename target is moved into place; an existing target is replaced only with `overwrite=true`. Otherwise the source is kept and one warning says `Frame files were left unpadded because padded names already exist; pass overwrite=true to replace them.` I/O or access failures during renaming add one warning and preserve the export result. No files are deleted.

Example: `viewpoint_animation_export(animation="Animations/Flight", format="png")` validates the default output directory and reports all five plugins' options.

When a failed export still wrote files, a warning says how many and that they may be incomplete. The restore check compares animation names, so a failed restore between two animations with the same name in different folders goes unnoticed.

Apply example: `viewpoint_animation_export(animation="Animations/Flight", format="png", width=1280, height=720, fps=25, antiAliasLevel=4, apply=true)`.

Override example: `viewpoint_animation_export(animation="Animations/Flight", format="avi", exporterOptions=["export.image.renderer=lcodpopengl"], apply=true)`. `format` alone already selects the verified value (#411 L3 on Navisworks 2027); `exporterOptions` are for experiments and other exporters, and `lcodpavi`, `lcodpexpng` and `lcodpexjpg` returned `eExport_UNIMPLEMENTED` when driven directly.

## viewpoint_animation

Lists, creates or deletes saved viewpoint animations. Requires a host and active document, belongs to `sections`, and declares `View | Document` effects. Dry-run is the default. Inputs: `action="list"`, `name=""`, `folderPath=""` (root), `sourceFolder=""`, `viewpoints=null`, `holdSeconds=0`, `pauseSeconds=2`, `stepSeconds=0`, `loops=false`, `smoothing=""`, `overwrite=false`, `apply=false`, plus standard `instanceId` and `navisworksVersion`.

Actions are `list`, `create`, `delete`, case-insensitively. Create/delete require a name. Create requires exactly one source: a real folder's direct saved viewpoints in their existing order (animations and subfolders are skipped), or an ordered list of saved viewpoint paths or unique names. Blank entries and more than 1000 source viewpoints are rejected with `SchemaViolation`. Ambiguous explicit names use the existing `SavedItemAmbiguous` error. An empty source folder returns `SavedViewpointNotFound`. Each frame is a copy preserving clipping, visibility, appearance overrides and redlines. Existing same-name items in the target folder return `ViewpointNameConflict` unless `overwrite=true` and every one of them is a saved viewpoint animation; overwrite replaces only animations, never a folder or a viewpoint. Explicit `viewpoints` never resolve to frames inside an existing animation. Delete resolves the exact name in the specified folder and requires a saved viewpoint animation, otherwise `SavedViewpointNotFound`.

Timing inputs must be finite seconds from 0 to 3600. Consecutive equal cameras insert a cut of `pauseSeconds` before each repeat; non-consecutive repeats do not pause. At the end of each camera run, positive `holdSeconds` adds a cut and a second copy of that run's last frame. Camera equality rounds positions to 3 decimals and quaternion components to 4, treating opposite quaternion signs as equal. Orthographic cameras ignore position along the view direction and also compare the height field rounded to 3 decimals (#538). Positive `stepSeconds` sets the destination frame's linear/angular speeds for moves between different cameras; zero-distance or zero-angle speeds stay as saved. Read-only copied cameras keep saved speeds and add a warning. On Navisworks 2027 the exported move time does not follow `stepSeconds` (measured 7.65 s planned against 18.0 s, depending on distance and rotation; #421); cuts are exact. `pauseSeconds=0` makes an instant cut, so a repeated camera never interpolates (#422). Section planes are interpolated as normal and distance from the origin: a normal change between frames on a model far from the origin sweeps the plane through the scene, so change the normal only across a cut (#422). `cutOnClipChange=true` (default false) inserts a zero-delay cut before each clipping change between different cameras, after the previous run's hold; repeated cameras keep their existing `pauseSeconds` cut. Clipping comparison needs Navisworks 2025 or later; if the API members are unavailable, no clip cuts are planned and one warning is returned. Navisworks interpolates a move between a perspective and an orthographic frame as a zoom-out and flip, so create (dry-run and apply) returns one warning naming the frames whose projection differs from the previous frame's, at most 10 by path and then a count (#655). `cutOnClipChange=true` also inserts the same zero-delay cut before those frames, on every Navisworks version; cameras are never converted between projections.

Creating needs Navisworks 2026 or later: the 2024/2025 API has only protected constructors for `SavedViewpointAnimation` and `SavedViewpointAnimationCut`, so there a dry-run returns the plan with a warning and `apply=true` fails with `CommandFailed`; `list` and `delete` work in every version. `smoothing` accepts `none`, `sync`, `spline`, or empty to keep the created default. Cut delay, loops and smoothing are set through reflection; SDK versions without each member keep Navisworks defaults and return one warning per unsupported member. Planned delays and `totalPauseSeconds` describe the request even when the runtime cannot set delays. List returns every animation in the saved viewpoint tree, with nullable loops/smoothing when unreadable. List never writes. Dry-run create/delete changes nothing and creates no folders. Apply builds the complete unowned animation and inserts one copy; folder creation and overwrite are grouped in the same undo transaction.

Output: `action`, `apply`, `applied`, `name`, `path`, `frameCount` (viewpoint frames), `cutCount`, `totalPauseSeconds`, `frames`, `animations`, `message`, `warnings`. Frames contain `kind` (`viewpoint` or `cut`), `source` (saved viewpoint path, null for cuts), and nullable `delaySeconds` (cuts only). Animation summaries contain `name`, `path`, `frameCount`, `cutCount`, nullable `loops`, and nullable `smoothing`. Create returns the frame plan; list returns summaries; delete returns the target summary. L3 on Navisworks 2027 (2026-10-28, #403): create, list and delete as described, and each frame's section planes and redlines show during playback.

Example: `viewpoint_animation(action="create", name="Flight", sourceFolder="Route", holdSeconds=3, apply=false)` previews the route; repeat with `apply=true` to save it.

## create_viewpoints_batch

Saves 1-200 viewpoints in one call from camera points. Navisworks computes the orientation, so no quaternion is needed. Belongs to `viewpoints`, requires a host and an active document. Dry-run is the default and changes nothing.

Inputs: `views` (required), `folderPath=""` (root), `projection="perspective"`, `apply=false`, plus standard `instanceId` and `navisworksVersion`. Points are in document units. Each view holds:

| Field | Default | Meaning |
|---|---|---|
| `name` | required | Leaf name; outer whitespace is trimmed. |
| `position` | required | Camera point `{x, y, z}`. |
| `target` or `direction` | exactly one | Point to look at, or view direction. |
| `up` | `{0, 0, 1}` | Must not be parallel to the view direction: set it for a view straight up or down. |
| `folderPath`, `projection` | common value | Override the common value for this view; an explicit empty `folderPath` means root. |
| `heightField` | current view | Perspective: vertical angle in radians. Orthographic: vertical extent in document units. When the view changes the projection, the current field of view is converted at the current focal distance; if that is impossible, the value is required. |
| `isolateHandles` | none | Match handles that stay visible; every other branch is hidden in the saved view. Objects already hidden inside an isolated item stay hidden. Such a view also stores the current colors and transparency, so opening it later brings them back. Without handles the view stores neither. |

The whole batch is checked before the first save. A bad view, a name repeated in one folder, or a name that is also a folder of the batch returns `SchemaViolation` that names the views (first five, then a count). An expired handle returns `StaleMatchReference` with the reason. A name that already exists is `nameConflict` in the dry-run and `ViewpointNameConflict` with `apply=true`; nothing is saved then.

After the checks the views are saved one by one. An error in one view is recorded in its `error` and the batch goes on. The call stops at the host deadline, on cancel, or when visibility could not be put back; views not reached report `Not created: ...`. Camera, selection, redlines and visibility are restored afterwards; a failed restoration is a warning. Section planes of the current view stay as they are and are saved with each view.

Output: `apply`, `applied` (true when `createdCount > 0`), `viewCount`, `createdCount`, `conflictCount`, `partial` (true when apply saved fewer views than requested), `views` (`index`, `name`, `folderPath`, `nameConflict`, `isolatedItemCount`, `created`, `error`), `message`, `warnings`.

Example: `create_viewpoints_batch(folderPath="Review", views=[{"name":"Pump A", "position":{"x":10,"y":-20,"z":5}, "target":{"x":10,"y":0,"z":2}, "isolateHandles":["mh_000001"]}])`. `find_items(includeBoundingBox=true)` returns boxes to compute the points from.

## viewpoints_per_item

Saves one viewpoint per deduplicated item from `matchHandles`, or the current selection only when handles are omitted, null or an empty list, without expanding descendants. A null or whitespace-only entry in a nonempty `matchHandles` list returns `SchemaViolation` with `matchHandles must not contain blank handles.` before other request validation; blank entries are never filtered out. Requires a host and active document, belongs to `sections`, and declares `View | Document` effects. Dry-run is the default and changes nothing.

Inputs: `matchHandles=null`, `folderPath=""` (root), `nameTemplate="{name}"`, `section="none"`, `planeOffsetMm=100`, `boxOffsetMm=1000`, `camera="top"`, `contextMm=2000`, `markStyle="target"`, `ellipseColor=null` (red), `thickness=3`, `overwrite=false`, `maxItems=500`, `apply=false`, plus standard `instanceId` and `navisworksVersion`. `maxItems` is clamped to 1–1000. `section` accepts `none`, `plane`, `box`, case-insensitively; distances must not be negative. Camera presets are `iso`, `top`, `north`, `south`, `east`, `west`. An empty `markStyle` disables marks; otherwise the existing markup style rules apply. Thickness is 1–20 and an explicit color contains three finite RGB values from 0 to 1.

The template must contain `{name}` and may contain `{index}` (one-based). Both placeholders are expanded in one pass over the template; placeholder text inside an inserted item name stays literal. Item names are trimmed, slashes replaced by spaces, and blank names become `item`. Repeated planned names receive case-insensitive numbered suffixes. Conflicts in the target folder are reported in dry-run; apply without overwrite rejects them with `ViewpointNameConflict` before changes. Empty input returns `NoSelection`; expired match handles return `StaleMatchReference`.

Apply selects each item, places a top plane `planeOffsetMm` above its bounding-box maximum or a box padded by `boxOffsetMm` (or disables sectioning), fits the preset camera to the box padded by `contextMm`, builds the mark, and saves through the existing viewpoint creation path. Surrounding geometry is retained. Item errors are recorded and processing continues; an empty bounding box reports `no bounding box`. Selection, clipping, camera and active redlines are restored afterwards; restoration failures become warnings. The plane removes everything above it, so the item stays visible; clipping persists in the saved viewpoints and selection, clipping and camera are restored (checked in L3 on Navisworks 2027).

Output: `apply`, `applied` (true when `createdCount > 0`), `itemCount` (all distinct input items), `createdCount`, `truncated`, `folderPath`, `items`, `message`, `warnings`. Each processed/planned item reports `itemName`, source item `path`, `viewpointName`, `markCount`, and optional `error`. Truncation means only the first `maxItems` items were planned or processed, or that apply stopped at the host deadline or on cancel: items not reached report `error` starting with `Not created:` and a warning gives the created count.

Example: `viewpoints_per_item(section="plane", planeOffsetMm=100, camera="top", apply=false)` previews names for the selection; repeat with `apply=true` to save.

## section_box

Sets an explicit section box, fits a box to the current selection, or disables sectioning in the active view. Requires a host and active document, belongs to `sections`, and declares a `View` effect, so it is unavailable in read-only mode. Inputs: `operation="set"` (case-insensitive `set`, `fit_selection` or `clear`), `box=null`, `min=null`, `max=null`, `apply=false`, plus standard `instanceId` and `navisworksVersion` targeting.

`set` requires exactly one of the canonical `box` returned by `get_current_section_box` or both axis-aligned `min` and `max` vectors. All coordinates use document units; max must be strictly greater than min on every axis. Canonical geometry must pass the existing formatVersion 1, document_global, positive half-extents and right-handed orthonormal axes validation. Its `documentUnits` must match the active document exactly; otherwise `SchemaViolation` reports `box.documentUnits must match the document units.` No unit conversion is performed.

`fit_selection` accepts no `box`, `min` or `max`. It uses the current selection's axis-aligned bounding box in document units and the same strict finite bounds validation as `set`. An empty selection, empty bounds, or a zero extent on any axis returns `SchemaViolation` before writing. Explicit geometry is also refused before writing, including on dry-run. It neither saves a viewpoint nor changes the camera, selection or visibility. Preview again after changing the selection: apply fits the selection current at that call.

`clear` accepts no box, min or max. It disables clipping by changing only the clipping JSON's `Enabled` field and preserves every other key. Unreadable current clipping is refused without writing.

Output: `operation`, `apply` (requested), `applied` (write completed), `enabled` (planned for dry-run, observed after apply), `box` (planned canonical geometry, null for clear), `readback` (observed canonical geometry after applying set/fit_selection; null for dry-run/clear or unreadable geometry), nullable `readbackMatches`, `message`, `warnings`. Dry-run never writes and leaves `readbackMatches=null`. Apply writes through the active view and reads back: set and fit_selection compare center and half-extents with tolerance 1e-6 times the largest planned half-extent, and axis components within 1e-6; clear verifies sectioning is disabled. A readback mismatch or unsupported geometry reports `readbackMatches=false` with warnings; `applied` remains true because the write completed.

Example: `section_box(operation="set", min={"x":0,"y":0,"z":0}, max={"x":10,"y":20,"z":5})` previews an axis-aligned box. `section_box(operation="fit_selection")` previews a box around the current selection. Repeat with `apply=true` to write; `section_box(operation="clear", apply=true)` disables sectioning. Runtime round-trip validation, including selection-fit geometry, awaits an agreed L3 window.

## section_planes

Reads, sets or clears section planes through the active view's clipping JSON. Requires a host and an active document; belongs to the `sections` tool set and declares the `View` effect. The section-box tools remain separate.

Inputs: `operation` defaults to `get` and accepts `get`, `set`, `clear`; `planes` defaults to null; `linked` is optional; `apply` defaults to false. Standard `instanceId` and `navisworksVersion` target the host. `get` never writes, even with `apply=true`. `set` and `clear` preview the planned state unless `apply=true`.

Each plane spec has `index` (1–6), optional `enabled`, and either `direction` (`top` +Z, `bottom` −Z, `north` +Y, `south` −Y, `east` +X, `west` −X) or `normal` (`x`, `y`, `z`). The normal is normalised. Position it with exactly one `point` in document units or `fromSelection` (`max` or `min` projection over all selection-box corners). `offsetMm` adds an offset along the normal. Alternatively, `moveByMm` moves an existing plane along its normal; `enabled` alone toggles an existing plane. Duplicate indices are rejected. Invalid specs return `SchemaViolation` before any write.

The reported normal points at the side cut away, with `Distance = normal · point` (calibrated in L3 on Navisworks 2027). The clipping JSON stores the negated normal and distance because Navisworks keeps the side its JSON normal points at. Offsets and moves are in millimetres and converted using document units. `set` preserves other indexed planes, pads to six disabled defaults, removes `OrientedBox`, enables plane sectioning and preserves `linked` when omitted. `clear` only sets the clipping JSON's `Enabled` to false, preserving every other key, including `OrientedBox`, plane definitions and linked state. If the current clipping cannot be read, `set` and `clear` refuse with `CommandFailed`: "The active view's clipping could not be read; nothing was changed."

Output: `operation`, `mode` (`off`, `planes`, `box`, `unreadable`), `enabled`, `linked`, `planes` (`index`, `enabled`, `normal`, `distance`, optional axis `direction`), `applied`, nullable `readbackMatches`, `message`, and `warnings`. Empty clipping is readable and reported as `off`; clipping the reader cannot parse is reported as `unreadable`. Dry-run returns the planned state with `applied=false`; applied writes return actual readback. Requested enabled flags, normals and distances are compared within 1e-6; set also checks global enabled/linked state. Clear checks that sectioning is disabled. Unreadable readback always sets `readbackMatches=false`.

Example: `section_planes(operation="set", planes=[{"index":1,"direction":"top","fromSelection":"max","offsetMm":100}], apply=false)` previews a plane 100 mm above the selection. Repeat with `apply=true` to write, then use `operation="get"` to inspect or `operation="clear", apply=true` to disable sectioning.

## Tool capabilities

<!-- BEGIN GENERATED TOOL CAPABILITIES -->
Effects: `None` reads only; `View` changes transient view state; `Document` changes savable document content;
`Files` writes files; `Host` starts, opens in, or closes Navisworks; `LocalState` changes server-side state.
Host and document indicate required runtime context. Dry-run means a `bool apply = false` parameter is available.

| Tool | Effects | Host | Document | Dry-run |
| --- | --- | --- | --- | --- |
| `activate_saved_viewpoint` | View | Yes | Yes | Yes |
| `active_model_context` | None | Yes | Yes | No |
| `animator_check_path` | View | Yes | Yes | No |
| `animator_create_scene` | Document | Yes | Yes | Yes |
| `animator_list_scenes` | None | Yes | Yes | No |
| `animator_play_scene` | View | Yes | Yes | No |
| `appearance_profile_apply` | Document | Yes | Yes | Yes |
| `background_job_status` | None | No | No | No |
| `build_mtr_viewpoints` | View, Document | Yes | Yes | Yes |
| `cancel_clash_report` | LocalState | Yes | No | No |
| `cancel_clash_run` | Files, LocalState | Yes | No | No |
| `cancel_current_operation` | LocalState | Yes | No | No |
| `cancel_fbx_export` | LocalState | Yes | No | No |
| `cancel_find_items` | LocalState | Yes | No | No |
| `cancel_subtree_names_dump` | Files, LocalState | Yes | No | No |
| `capture_current_view` | Files | Yes | Yes | Yes |
| `clash_batchtest_import` | Document | Yes | Yes | Yes |
| `clash_bbox_pair_plan` | Files | Yes | Yes | Yes |
| `clash_create_matrix_from_selection` | Document | Yes | Yes | Yes |
| `clash_export_points` | Files | Yes | Yes | Yes |
| `clash_generate_report` | View, Document, Files, LocalState | Yes | Yes | Yes |
| `clash_group_by_proximity` | Document | Yes | Yes | Yes |
| `clash_group_by_rules` | Document | Yes | Yes | Yes |
| `clash_group_custom` | Document | Yes | Yes | Yes |
| `clash_group_rename` | Document | Yes | Yes | Yes |
| `clash_group_results` | Document | Yes | Yes | Yes |
| `clash_ignore_rules` | Document | Yes | Yes | Yes |
| `clash_isolate_result` | View, Files, LocalState | Yes | Yes | Yes |
| `clash_list_clusters` | None | Yes | Yes | No |
| `clash_list_results` | None | Yes | Yes | No |
| `clash_list_tests` | None | Yes | Yes | No |
| `clash_manage_tests` | Document | Yes | Yes | Yes |
| `clash_one_vs_rest` | Document, LocalState | Yes | Yes | Yes |
| `clash_pair_tests_create` | Document | Yes | Yes | Yes |
| `clash_renumber_results` | Document | Yes | Yes | Yes |
| `clash_report_status` | None | Yes | No | No |
| `clash_reset_isolation` | View, LocalState | Yes | Yes | Yes |
| `clash_root_matrix` | None | Yes | Yes | No |
| `clash_run_batch` | Document, Files, LocalState | Yes | Yes | Yes |
| `clash_run_resume` | Document, Files, LocalState | Yes | No | No |
| `clash_run_status` | None | Yes | No | No |
| `clash_save_viewpoints` | View, Document | Yes | Yes | Yes |
| `clash_set_status` | Document | Yes | Yes | Yes |
| `clash_tests_export` | Files | Yes | Yes | Yes |
| `clash_tests_from_sets` | Document, LocalState | Yes | Yes | Yes |
| `clash_ungroup` | Document | Yes | Yes | Yes |
| `clash_zones_export` | Files | Yes | Yes | Yes |
| `clash_zones_markers` | Document | Yes | Yes | Yes |
| `close_navisworks` | Document, Files, Host | Yes | No | Yes |
| `compare_items` | View | Yes | Yes | Yes |
| `create_search_set` | Document | Yes | Yes | Yes |
| `create_selection_set` | Document | Yes | Yes | Yes |
| `create_selection_set_from_paths` | Document | Yes | Yes | Yes |
| `create_viewpoint` | Document | Yes | Yes | Yes |
| `create_viewpoints_batch` | View, Document | Yes | Yes | Yes |
| `current_viewpoint_info` | None | Yes | Yes | No |
| `custom_properties_set` | Document | Yes | Yes | Yes |
| `datasmith_export_status` | None | No | No | No |
| `delete_scenario` | Files, LocalState | No | No | Yes |
| `document_action` | Document | Yes | Yes | Yes |
| `dump_subtree_names` | Files | Yes | Yes | No |
| `dump_subtree_names_status` | Files, LocalState | Yes | Yes | No |
| `export_subtree_bounding_boxes` | Files | Yes | Yes | Yes |
| `fbx_export_status` | None | Yes | No | No |
| `find_duplicate_geometry` | None | Yes | Yes | No |
| `find_items` | None | Yes | Yes | No |
| `find_items_by_bbox` | None | Yes | Yes | No |
| `find_items_status` | None | Yes | No | No |
| `find_navisworks_action` | None | No | No | No |
| `find_root_items_by_name` | None | Yes | Yes | No |
| `fit_all` | View | Yes | Yes | No |
| `focus_on_selection` | View | Yes | Yes | No |
| `get_current_section_box` | None | Yes | Yes | No |
| `get_item_texture_mapping` | None | Yes | Yes | No |
| `get_scenario` | None | No | No | No |
| `get_view_display_settings` | None | Yes | Yes | No |
| `hide_selected` | View | Yes | Yes | Yes |
| `hide_unselected` | View | Yes | Yes | Yes |
| `host_status` | None | Yes | No | No |
| `isolate_by_box` | View | Yes | Yes | Yes |
| `isolate_selected` | View | Yes | Yes | Yes |
| `item_appearance` | None | Yes | Yes | No |
| `item_hyperlinks` | Document | Yes | Yes | Yes |
| `item_properties_by_handle` | None | Yes | Yes | No |
| `last_operation_status` | None | Yes | No | No |
| `list_item_children` | None | Yes | Yes | No |
| `list_navisworks_hosts` | None | No | No | No |
| `list_recent_navisworks_files` | None | No | No | No |
| `list_root_items` | None | Yes | Yes | No |
| `list_saved_viewpoints` | None | Yes | Yes | No |
| `list_scenarios` | None | No | No | No |
| `list_selection_sets` | None | Yes | Yes | No |
| `live_markers` | View, LocalState | Yes | Yes | Yes |
| `markup_selection` | View, Document | Yes | Yes | Yes |
| `match_handle_items` | None | Yes | Yes | No |
| `mcp_diagnostics` | None | No | No | No |
| `mcp_error_contract` | None | No | No | No |
| `mcp_health_check` | None | No | No | No |
| `mcp_recent_calls` | None | No | No | No |
| `mcp_task_timer_finish` | LocalState | No | No | No |
| `mcp_task_timer_start` | LocalState | No | No | No |
| `measure_min_distance` | None | Yes | Yes | No |
| `measure_points` | None | No | No | No |
| `model_color_scheme` | Document, LocalState | Yes | Yes | Yes |
| `model_files` | Document | Yes | Yes | Yes |
| `open_latest_navisworks_file` | Host | No | No | No |
| `print_current_view` | Host | Yes | Yes | Yes |
| `quantification_list_items` | None | Yes | Yes | No |
| `refresh_document` | Document | Yes | Yes | No |
| `required_items` | Document | Yes | Yes | Yes |
| `reset_appearance` | Document | Yes | Yes | Yes |
| `reset_item_overrides` | Document | Yes | Yes | Yes |
| `resolve_scenario` | None | No | No | No |
| `reveal_selected` | View | Yes | Yes | Yes |
| `save_document` | Document, Files | Yes | Yes | No |
| `save_document_as` | Document, Files | Yes | Yes | No |
| `save_document_status` | None | Yes | No | No |
| `save_scenario` | Files, LocalState | No | No | Yes |
| `saved_viewpoints_export` | Files | Yes | Yes | No |
| `saved_viewpoints_import` | Document | Yes | Yes | Yes |
| `saved_viewpoints_manage` | Document | Yes | Yes | Yes |
| `saved_viewpoints_reorder` | Document | Yes | Yes | Yes |
| `scenario_capabilities` | None | No | No | No |
| `section_box` | View | Yes | Yes | Yes |
| `section_box_viewpoint` | View, Document | Yes | Yes | Yes |
| `section_planes` | View | Yes | Yes | Yes |
| `select_by_search` | View | Yes | Yes | No |
| `select_items` | View | Yes | Yes | No |
| `select_selection_set` | View | Yes | Yes | Yes |
| `selected_items_ancestry` | None | Yes | Yes | No |
| `selected_items_preview` | None | Yes | Yes | No |
| `selected_items_tree` | None | Yes | Yes | No |
| `selection_color_by_property` | Document | Yes | Yes | Yes |
| `selection_copy_names` | None | Yes | Yes | No |
| `selection_distinct_property_values` | None | Yes | Yes | No |
| `selection_export_bounding_boxes` | Files | Yes | Yes | Yes |
| `selection_export_properties` | Files | Yes | Yes | Yes |
| `selection_property_report` | None | Yes | Yes | No |
| `selection_resolution` | Host | Yes | Yes | Yes |
| `selection_sets_apply_appearance` | Document | Yes | Yes | Yes |
| `selection_sets_build_viewpoints` | View, Document | Yes | Yes | Yes |
| `selection_sets_manage` | Document | Yes | Yes | Yes |
| `selection_sets_reorder` | Document | Yes | Yes | Yes |
| `selection_status` | None | Yes | Yes | No |
| `set_view_display_settings` | View, Document | Yes | Yes | Yes |
| `show_all` | View | Yes | Yes | Yes |
| `start_datasmith_export` | Files, Host | No | No | No |
| `start_fbx_export` | Document, Files | Yes | Yes | No |
| `start_find_items` | LocalState | Yes | Yes | No |
| `start_navisworks` | Host | No | No | No |
| `start_save_document` | Document, Files | Yes | Yes | No |
| `start_subtree_names_dump` | Files, LocalState | Yes | Yes | No |
| `timeliner_bind_animation` | Document | Yes | Yes | Yes |
| `timeliner_export_csv` | Files | Yes | Yes | Yes |
| `timeliner_list_tasks` | None | Yes | Yes | No |
| `timeliner_simulate_animation` | View | Yes | Yes | No |
| `transfer_clash_tests` | Document, Files, Host | Yes | Yes | Yes |
| `transfer_project_data` | Document, Host | Yes | Yes | Yes |
| `transfer_saved_viewpoints` | Document, Files, Host | Yes | Yes | Yes |
| `transfer_selection_sets` | Document, Files, Host | Yes | Yes | Yes |
| `transform_items` | Document | Yes | Yes | Yes |
| `unhide_selected` | View | Yes | Yes | Yes |
| `viewpoint_animation` | View, Document | Yes | Yes | Yes |
| `viewpoint_animation_export` | View, Files | Yes | Yes | Yes |
| `viewpoint_set_camera` | View, Document | Yes | Yes | Yes |
| `viewpoints_per_item` | View, Document | Yes | Yes | Yes |
| `world_markers_list` | None | Yes | Yes | No |
| `world_markers_manage` | View, LocalState | Yes | Yes | Yes |
| `world_markers_set` | View, LocalState | Yes | Yes | Yes |
| `zoom_to_selection` | View | Yes | Yes | No |

<!-- END GENERATED TOOL CAPABILITIES -->

### Document selection modes

With `mode="replace"`, `"add"` or `"remove"`, `select_items` fails with `stale_match_reference` when every handle
is stale, and leaves the selection as it was. When only some handles are stale it applies the live ones and
returns `partial=true` with a status for each handle.

`select_items(mode="all")` uses native Select All. `mode="invert"` selects the native complement.
Both act immediately and reject nonempty `matchHandles` or `clear=true`. Counts in `selectedItemCount`
and `totalSelectedItemCount` describe the resulting native selection, including zero, without expanding
the hierarchy. `results` is empty and `selectedHandleCount` is zero.

`mode="instances"`, `"same_name"`, and `"same_type"` replace the selection using the current
selection as seeds. They reject empty selection (`no_selection`), any handles (including blank
entries), and `clear=true` (`schema_violation`). Instances use native `ModelItem.Instances`,
including each seed itself; same_name and same_type match exact native Item Name and Type
values with incremental native search across the document, without pruning below matches.
Missing/blank native values fail with `schema_violation`. Items are deduplicated by native identity.
Expansion is limited to 256 seeds, 50000 visited candidates (including duplicates), and 10 seconds
or the host deadline, whichever is earlier. Overflow fails with `too_heavy`; cancellation and
deadline checks run between native steps and immediately before replacement. Individual native
steps cannot be interrupted. Invalid input, overflow, and observed cancellation stop before replacement.
If native replacement or count readback fails, inspect the current selection.
Both count fields report the actual final selection; handle results are empty. Live parity awaits L3.

## Read-only mode

Start the MCP server with `--read-only`, or set `NAVISHELPER_MCP_READ_ONLY=1`. Both accept `1`, `true`, `yes`, `on` and `0`, `false`, `no`, `off` in any case (`--read-only=true`); either one turns the mode on. A blank variable counts as unset; any other value stops the server at startup. Only tools with `ToolCapabilities` effects `None` appear in `tools/list`. Calls to other tools, including remembered names and dry-runs, are refused before reaching a host with `read_only_mode`. Check `mcp_health_check.readOnlyMode` to see whether the mode is on. The mode is strict: tools that only change view state (selection, camera, visibility) carry the `View` effect and are hidden too, so a read-only session can query and report but not select or navigate.

## Common Rules

- `apply=false` means dry-run/preview for write-capable tools.
- Use `apply=true` only after reviewing the dry-run response scope.
- `instanceId` and `navisworksVersion` are optional on every Navisworks-hosted tool. Use `instanceId` when more than one Navisworks process is running.
- Host discovery/status surfaces may include `protocolVersion`; absence means an older host record or plugin build.
- Use `hostLogFilePath` from `host_status`, `mcp_health_check`, or `list_navisworks_hosts` for the in-process NavisHelper plugin log; use `logFilePath` from `mcp_diagnostics` / `mcp_recent_calls` for the external MCP server JSONL log.
- Host and MCP logs rotate at 5 MB with three suffix backups (`.1`, `.2`, `.3`). `mcp_recent_calls` reads across the current MCP JSONL log and its rotated backups.
- Every MCP tool call appends automatic `navishelper_timing` metadata to the tool result. The timing is also in the text, so agents can see it without reading logs: as the `navishelper_timing` field of a JSON object result, otherwise as a separate `NavisHelper timing: ` text block. In that text a routine call (no error, no refusal, `elapsed_ms` below the report threshold) carries only `elapsed_ms` and `response_bytes`; `_meta.navishelper_timing` always carries every field. Fields: `tool_name`, `status`, `tool_ok`, `tool_error_code`, `started_at_utc`, `completed_at_utc`, `elapsed_ms`, `elapsed_human`, `response_bytes`, `should_report_to_user`, `user_message`, `agent_instruction`, `error_type`. `response_bytes` is the UTF-8 size of the result's text before the timing block was added, the number to hold against `ResponseBudget.MaxBytes` (84 000 bytes, about 25 000 tokens; #427). The JSON text keeps non-ASCII characters as they are, not as `\uXXXX` escapes, which made every Cyrillic letter of a model name cost six bytes.
- `testHandle` values such as `clash-test:1` are traversal handles for the current document/session. Refresh them with `clash_list_tests` after deleting, moving, or sorting tests.
- `resultHandle` values such as `clash-result:1` are traversal handles for clash results in the current document/session.
- Empty `testName` plus empty `testNames` usually means all tests for read-only/report/viewpoint tools.
- Destructive operations should always be dry-run first: `delete`, `reset`, large matrix creation, large report/viewpoint batches.
- `host_busy` is retryable short-term MCP host contention. `interactive_busy` means Navisworks is busy with a manual UI operation and should not be auto-retried until the user operation finishes.
- Thrown MCP/host errors use the text convention `<error_code>: <message>` where possible. Prefer structured `errorCode` / `error_code` fields when present, and treat the prefix as a fallback for clients that only surface plain text.

### `navishelper_timing.status` is the transport's verdict, not the tool's

A schema violation or a failed host call sets `status` to `error`. A **structured refusal**
does not: it answers with `status: "ok"` while the payload carries `ok: false`, `applied:
false` and an `errorCode`. `delete_scenario` without `expectedSha256` is the measured
example — a client that read only the envelope recorded it as a successful 0 ms call.

The envelope now carries the tool's verdict itself, so the payload no longer has to be
re-parsed to see it: `tool_ok` mirrors the payload's top-level boolean `ok`, and
`tool_error_code` mirrors its string `errorCode`; both are `null` when the payload has no
such field. When `tool_ok` is false and the payload carries an `errorCode`, `user_message`
says the command was refused and names the code, instead of "completed". A bare `ok: false`
without one, such as `mcp_health_check`'s `degraded` verdict, is a diagnosis rather than a
refusal and reads "completed with ok: false". `status` keeps its meaning: it is still only the
transport's "the call arrived and came back", not "the thing you asked for happened".

### An `_export` / `_import` pair is not necessarily a round trip

The formats accepted by an import depend on the export format chosen:

| export | writes | its `_import` sibling reads |
| --- | --- | --- |
| `saved_viewpoints_export` | csv, json, md or xml | Saved Viewpoints **XML** |
| `clash_tests_export` | `navishelper_json` | `nw-exchange-12.0` XML from Clash Detective |

`saved_viewpoints_export format=xml` writes folders and cameras that `saved_viewpoints_import`
can read back. Its response includes `Warnings`: XML does not write redlines, section planes,
or hide/override states. The csv, json and md formats remain for reviewing names, paths and
indices; renaming them `.xml` does not make them importable. `clash_tests_export` still
cannot feed its import sibling, which requires XML from Clash Detective.

`saved_viewpoints_import` also reads `.bcf`/`.bcfzip`/`.zip` archives (BCF 2.0/2.1/3.0), up to
256 MiB. Each topic with a camera creates one uniquely named saved viewpoint in
`targetFolderPath`, with its section box and comments; topics without cameras are skipped.
Only six axis-aligned clipping planes become a section box; any other clipping is reported as a
per-topic warning. The user's view, clipping, selection and redlines are restored after applying
(best effort: a component that cannot be restored is reported as a warning). The opt-in
`updateClashStatus=true` matches topic GUIDs to clash result GUIDs, including grouped results,
and writes mapped statuses. Dry-run reports the changes without editing. The response
includes `Format` (`xml`/`bcf`), `BcfTopicCount`, `UpdatedClashStatusCount` (actual or planned
status changes) and `UnmatchedClashStatusCount` (topics with a mapped status but no result).
During viewpoint creation, cancellation or deadline expiry attempts to remove the imported items.
During status updates, completed edits remain and the response warns why the remaining edits stopped.

### Truncation flags: a partial answer always says so, in a boolean

A tool that cannot return everything sets a `*Truncated` boolean rather than failing. A
boolean is the right contract for a machine client -- better than a warning string it
would have to parse -- but only if the client knows the field exists, so **every one of
them is listed here**. `scripts/check_truncation_flags_documented.py` fails the build when
a new truncation flag appears on a contract without being documented.

**The answer itself is short.** Handle these or the data is wrong, not merely abridged:

| flag | on | meaning |
| --- | --- | --- |
| `truncated` | `viewpoint_animation_export` (`ExporterPluginOptions`, one per probed plugin) | that plugin reported more than 200 options or option vectors nested deeper than three levels; the listed options are the first ones read |
| `truncated` | `compare_items` | the selected side and result kind have another page. Continue with `nextOffset`, the same inputs, side and kind, and the returned `fingerprint` |
| `truncated` | `viewpoints_per_item` (`ItemViewpointsResponse`) | only the first `maxItems` distinct items are planned or processed; `itemCount` includes all distinct input items |
| `truncated` | `list_saved_viewpoints` stored `comments` and individual `comments.items[]` | more than 20 matching comments or a shortened preview field at collection level, shortened fields at item level |
| `truncated` | every paged listing -- `list_root_items`, `list_item_children`, `list_selection_sets`, `list_saved_viewpoints`, `selection_copy_names`, `selected_items_preview`/`_ancestry`/`_tree`, `item_appearance`, `get_item_texture_mapping`, the clash listings and reports, viewpoint build and import | fewer rows returned than exist. `dump_subtree_names` does **not** have this flag: its job status reports state and progress counts instead |
| `itemsTruncated`, `resultsTruncated`, `rowsTruncated` | `selection_property_report`, `selection_export_properties`, clash listings and reports | fewer rows than exist. `selection_export_properties` writes a file, so a truncated export is a report short of rows |
| `itemsTruncated` | `selection_export_bounding_boxes` | selected items remain after this file's rows (`maxItems` or the request deadline); call again with `offset=nextOffset` and another `outputPath` |
| `propertiesTruncated` | `item_properties_by_handle`, `selection_property_report`, `selection_export_properties`, `model_color_scheme` item facts | fewer properties per item than the item has |
| `Coverage.Truncated` | `clash_zones_export` (`ClashZoneCoverage` in zones.json) | the raw scan hit maxResults. Comparison with either run truncated has partial coverage |
| `commentsTruncated` | `clash_list_results` result summaries | fewer comments returned than `commentCount` (or `matchingCommentCount` during search), or a returned comment body was shortened |
| `testsTruncated` | `clash_pair_tests_create`, `clash_run_batch`, `clash_run_resume`, `clash_run_status`, `cancel_clash_run`, `clash_manage_tests` | per-test rows exceed `maxTestRows`; `totalTestRowCount` and operation counters cover all tests |
| `valuesTruncated` | `selection_distinct_property_values` | fewer distinct values than exist, so the set is not the full domain |
| `depthTruncated` | `selected_items_tree` | the tree was cut at `maxDepth`; deeper nodes exist and are absent |
| `deadlineTruncated` | `selected_items_tree`, `selection_export_bounding_boxes` | the walk over the selection stopped at the request deadline; more selected items exist and are absent, and what was built so far is returned (for the export, written to the file) |
| `budgetTruncated` | `selected_items_tree`, `selection_copy_names`, `selection_property_report` | the page stopped at about 80 KB (`ResponseBudget.PageBytes`) before its item limit, so the answer stays under the client's limit of about 25 000 tokens; `nextOffset` continues the selection (#427). One item larger than a page on its own is refused with `response_too_large`: for the tree, reduce `maxDepth` or omit bounding boxes; for names, set `includePaths=false` or `includeSourceFiles=false`; for the report, use `categoryFilters`, `propertyFilters` or a smaller `propertyLimitPerItem` |
| `scanTruncated` | `find_duplicate_geometry` | the geometry scan stopped at 200000 items or the host request deadline; counts and groups cover only scanned items |
| `groupsTruncated` | `find_duplicate_geometry` | more duplicate groups follow this page. Continue at `nextOffset`. `groupCount` and `duplicateItemCount` cover only returned groups |
| `nextOffset` | `selected_items_tree`, `selection_copy_names`, `selection_property_report` | not a flag but its remedy: the selection position where the next page starts, null on the last page. Call again with `offset=nextOffset`; offsets count selection positions, including skipped items (#359) |
| `traversalTruncated` | `find_items_by_bbox`, `isolate_by_box`, clash matrix traversal | the walk stopped at a scan or time limit, so items were never examined. See *find_items_by_bbox* for what narrowing the zone now skips |
| `responseTruncated` | `last_operation_status` | the command completed but its response had to be reduced to fit the named-pipe frame |
| `groupsTruncated`, `pairsTruncated`, `candidatePairsTruncated`, `plannedTestsTruncated`, `analysisTruncated`, `classificationTruncated`, `rootItemsTruncated` | clash planning, grouping and root listings | fewer groups, pairs, planned tests or roots than the operation found |
| `overridesTruncated` | `transfer_saved_viewpoints` (`SavedViewpointTransferNode`) | a viewpoint's visibility/appearance overrides exceeded `maxOverrideItemsPerViewpoint` and the remaining items were not exported |
| `explicitItemsTruncated` | `transfer_selection_sets` (`SelectionSetTransferNode`), `transfer_clash_tests` (`ClashTestTransferSideSnapshot`) | a static Selection Set or explicit Clash Test side exceeded `maxExplicitItemsPerSet` / `maxExplicitItemsPerSide` and remaining explicit items were not exported |
| `remappedItemsTruncated` | `transfer_selection_sets` | more ID conditions were auto-remapped or flagged with a candidate than the 200-entry `remappedItems` cap; `totalRemappedItemsCount` and `idConditionsRemappedCount` report all remaps |
| `needsRemapTruncated` | `transfer_saved_viewpoints`, `transfer_selection_sets`, `transfer_clash_tests` | more items/conditions/sets failed exact/name matching than the 200-entry `needsRemap` cap; `totalNeedsRemapCount` and match stats report all unmatched/ambiguous entries |
| `notEvaluatedCount` (match stats) | `transfer_saved_viewpoints`, `transfer_selection_sets`, `transfer_clash_tests`, `transfer_project_data` (dry-run only) | the target item index ran past its 15 s dry-run budget (`TransferItemIndexBudget`, #656), so explicit item references were not matched and appear in `needsRemap` with reason `not_evaluated`; a warning says so, and later dry-runs on the same target skip the index for 5 minutes. `apply=true` builds the full index |
| `previewTruncated` | `transfer_saved_viewpoints`, `transfer_selection_sets`, `transfer_clash_tests` | more folders/viewpoints/sets/clash tests were planned or transferred than `previewLimit`; counters still cover the entire transfer |
| `truncated` | host snapshot exports behind `transfer_saved_viewpoints`, `transfer_selection_sets`, `transfer_clash_tests` (`SavedViewpointsSnapshotExportResponse`, `SelectionSetsSnapshotExportResponse`, `ClashTestsSnapshotExportResponse`) | the host cut the snapshot to fit the named-pipe frame. The MCP server never writes or imports such a package: the tool fails and asks for a smaller scope (#825) |

`selection_copy_names` and `selection_property_report` accept `offset` (default 0; negative values are a schema violation) and return `offset`, `nextOffset` and `budgetTruncated`. An offset at or beyond the selection returns an empty page. `truncated` (names) and `itemsTruncated` (report) mean `nextOffset` is present. Report `itemIndex` is the 1-based absolute selection position. An item that `rowLimit` would cut after the first item of a page is left out of that page and starts the next one, so following `nextOffset` never returns a row twice; a page whose only item is cut by `rowLimit` keeps its rows and moves past it with `rowsTruncated=true`, so following `nextOffset` always ends (raise `rowLimit` or narrow the filters to get its other rows). `selection_export_properties` keeps its existing limits and all rows within them, without offset or byte paging.

`selection_export_properties` accepts `format=csv|xlsx|html|eml` (default `csv`); `outputPath` must have the matching extension, case-insensitively.
HTML is a standalone UTF-8 printable table with escaped fields, item paths, row/item counts, truncation flags and optional internal names (`includeInternalNames`).
Inline print CSS repeats table headers; the report uses no external resources. EML is an unsent, address-free MIME draft (`X-Unsent: 1`) containing the same HTML as UTF-8/base64 with folded lines and fixed headers.
Neither format launches an application, sends mail or accesses a printer. Rendering streams through `AtomicExport`; `overwrite=false` protects existing files and failed serialization preserves existing bytes.
Dry-run (`apply=false`) writes nothing; response counts, limits, truncation flags and `fileSizeBytes` retain their existing meaning. Technical acceptance is offline; L3 is deferred.

**Only a preview is short.** The operation's own counts are complete; what is abridged is
the human-readable sample beside them:

| flag | on |
| --- | --- |
| `rulesTruncated` | `appearance_profile_apply`: first 200 rules returned; full-profile counts and native application remain complete |
| `previewTruncated` | `find_items` and other match previews |
| `affectedRootSummariesTruncated` | the visibility tools. Only the `affectedRootSummaries` sample is short: `affectedRootCount` is taken from the full root count and stays complete |
| `affectedItemsPreviewTruncated` | `hide_selected`, `hide_unselected`, `unhide_selected`, `reveal_selected`, `isolate_selected`, `show_all`, `isolate_by_box` |
| `preservedUnclassifiedPreviewTruncated` | `isolate_by_box` |
| `previewItemNamesTruncated` | selection-viewpoint cluster info |
| `previewRowsTruncated` | clash cluster summaries |
| `previousTestsPreviewTruncated` | `clash_create_matrix_from_selection` |
| `missingPathsTruncated`, `ambiguousPathsTruncated` | `create_selection_set_from_paths` (`CreateSelectionSetFromPathsResponse`): preview lists capped at `maxIssuesPreview` while `missingPathCount` and `ambiguousPathCount` stay complete |
| `groupResultsTruncated` | `clash_group_custom` (`ClashGroupCustomResponse`): batch `groupResults` preview capped at 200 items while `plannedGroupCount`, `createdGroupCount`, `failedGroupCount`, and `groupedResultCount` stay complete |

A truncated preview is not a truncated result: trust the counts, not the sample.

`list_item_children allChildren=true` makes `childrenMatchHandle` cover every direct
child allowed by `includeHidden`, while rows remain bounded by `limit` (0 allowed).
`childrenMatchHandleItemCount` counts the handle's items; `returnedChildCount` and
`truncated` describe only the rows. With `allChildren=false` (default), the handle
covers only returned rows. Limit defaults to 200 and is capped at 2000; its minimum
is 0 with `allChildren=true`, otherwise 1.

<!-- BEGIN GENERATED TRUNCATION FLAG INVENTORY -->

Generated by `scripts/check_truncation_flags_documented.py`. Every flag below is
described in the two tables above; this block exists so that adding one to a
contract cannot skip that description.

| flag | declared on |
| --- | --- |
| `AffectedItemsPreviewTruncated` | `HideSelectedResponse`, `HideUnselectedResponse`, `IsolateByBoxResponse`, `IsolateSelectedResponse`, `RevealSelectedResponse`, `ShowAllResponse`, `UnhideSelectedResponse` |
| `AffectedRootSummariesTruncated` | `HideSelectedResponse`, `HideUnselectedResponse`, `IsolateSelectedResponse`, `RevealSelectedResponse`, `ShowAllResponse`, `UnhideSelectedResponse` |
| `AmbiguousPathsTruncated` | `CreateSelectionSetFromPathsResponse` |
| `AnalysisTruncated` | `ModelColorSchemeResponse` |
| `BudgetTruncated` | `ResponsePage`, `SelectedItemsTreeResponse`, `SelectionCopyNamesResponse`, `SelectionPropertyReportResponse` |
| `CandidatePairsTruncated` | `ClashBboxPairPlanResponse` |
| `ClassificationTruncated` | `ModelColorSchemeResponse` |
| `CommentsTruncated` | `ClashResultSummary` |
| `DeadlineTruncated` | `ExportSubtreeBoundingBoxesResponse`, `SelectedItemsTreeResponse`, `SelectionExportBoundingBoxesResponse`, `SubtreeSelectionStats` |
| `DepthTruncated` | `SelectedItemsTreeResponse` |
| `ExplicitItemsTruncated` | `ClashTestTransferSideSnapshot`, `SelectionSetTransferNode` |
| `GroupResultsTruncated` | `ClashGroupCustomResponse` |
| `GroupsTruncated` | `ClashGroupByRulesResponse`, `ClashGroupResultsResponse`, `FindDuplicateGeometryResponse`, `SelectionColorByPropertyResponse` |
| `ItemsTruncated` | `ExportSubtreeBoundingBoxesResponse`, `ItemPropertiesHandleResult`, `ModelColorSchemeResponse`, `SelectionColorByPropertyResponse`, `SelectionDistinctPropertyValuesResponse`, `SelectionExportBoundingBoxesResponse`, `SelectionExportPropertiesResponse`, `SelectionPropertyReportResponse`, `SubtreeSelectionStats` |
| `MissingPathsTruncated` | `CreateSelectionSetFromPathsResponse` |
| `NeedsRemapTruncated` | `ClashTestsSnapshotImportResponse`, `SavedViewpointsSnapshotImportResponse`, `SelectionSetsSnapshotImportResponse`, `TransferClashTestsResponse`, `TransferSavedViewpointsResponse`, `TransferSelectionSetsResponse` |
| `OverridesTruncated` | `SavedViewpointTransferNode` |
| `PairsTruncated` | `ClashRootMatrixResponse` |
| `PlannedTestsTruncated` | `ClashCreateMatrixFromSelectionResponse` |
| `PreservedEmptyPreviewTruncated` | `IsolateByBoxResponse` |
| `PreservedUnclassifiedPreviewTruncated` | `IsolateByBoxResponse` |
| `PreviewItemNamesTruncated` | `SelectionViewpointClusterInfo` |
| `PreviewRowsTruncated` | `ClashClusterSummary` |
| `PreviewTruncated` | `ClashBboxPairPlanResponse`, `ClashTestsSnapshotImportResponse`, `FindItemsMatch`, `SavedViewpointsSnapshotImportResponse`, `SelectionSetsSnapshotImportResponse`, `TransferClashTestsResponse`, `TransferSavedViewpointsResponse`, `TransferSelectionSetsResponse` |
| `PreviousTestsPreviewTruncated` | `ClashCreateMatrixFromSelectionResponse` |
| `PropertiesTruncated` | `ItemPropertiesHandleResult`, `ModelColorSchemeItemFacts`, `SelectionExportPropertiesResponse`, `SelectionPropertyReportResponse` |
| `RemappedItemsTruncated` | `SelectionSetsSnapshotImportResponse`, `TransferSelectionSetsResponse` |
| `ResponseTruncated` | `LastOperationStatusResponse` |
| `ResultsTruncated` | `ClashGroupByProximityResponse`, `ClashGroupByRulesResponse`, `ClashGroupResultsResponse`, `ClashListClustersResponse`, `ClashZoneExportResponse`, `FindItemsByBboxResponse` |
| `RootItemsTruncated` | `ClashBboxPairPlanResponse` |
| `RowsTruncated` | `SelectionExportPropertiesResponse`, `SelectionPropertyReportResponse` |
| `RulesTruncated` | `AppearanceProfileApplyResponse` |
| `ScanTruncated` | `FindDuplicateGeometryResponse` |
| `TestsTruncated` | `ClashManageTestsResponse`, `ClashPairTestsCreateResponse`, `ClashRunBatchResponse` |
| `TraversalTruncated` | `FindItemsByBboxResponse`, `IsolateByBoxResponse` |
| `Truncated` | `BuildMtrViewpointsResponse`, `ClashCommentSelectionResult`, `ClashGenerateReportResponse`, `ClashGroupResultsResponse`, `ClashListClustersResponse`, `ClashListResultsResponse`, `ClashListTestsResponse`, `ClashRenumberResultsResponse`, `ClashRootMatrixResponse`, `ClashSaveViewpointsResponse`, `ClashTestsSnapshotExportResponse`, `ClashZoneCoverage`, `CompareItemsResponse`, `ExporterPluginOptions`, `GetItemTextureMappingResponse`, `ItemAppearanceResponse`, `ItemViewpointsResponse`, `ListItemChildrenResponse`, `ListRootItemsResponse`, `ListSavedViewpointsResponse`, `ListSelectionSetsResponse`, `SavedViewpointCommentInfo`, `SavedViewpointCommentsInfo`, `SavedViewpointsImportResponse`, `SavedViewpointsSnapshotExportResponse`, `SelectedItemsAncestryResponse`, `SelectedItemsPreviewResponse`, `SelectedItemsTreeResponse`, `SelectionCopyNamesResponse`, `SelectionSetsBuildViewpointsResponse`, `SelectionSetsSnapshotExportResponse`, `VisibilityRootSummaryResult` |
| `ValuesTruncated` | `SelectionDistinctPropertyValuesResponse` |

<!-- END GENERATED TRUNCATION FLAG INVENTORY -->

Common values:

- Clash statuses: `New`, `Active`, `Reviewed`, `Approved`, `Resolved`.
- Clash test types: `hard` / `intersection`, `hard_conservative` / `conservative`, `clearance`, `duplicate`.
- Clash box modes: `point`, `items`.
- Sort directions: `asc`, `name`, `natural`, `desc`.

## `required_items`

`operation` (required string, trimmed and case-insensitive) accepts `set` or `clear` on the current selection
(all instances of the specified items), or `reset_all` on the whole document, even with an empty selection.
An empty targeted selection returns `no_selection`. Invalid operations fail before any transaction.
`apply` defaults to false. The result includes normalized `operation`, `scope` (selection or document),
`apply` and `selectedItemCount` (input selection size, never a changed-item count). No descendant walk.
The native write can only be cancelled before it starts. No visibility reset or file save.

## `find_navisworks_action`

Pass a short Russian or English action name in `query` (1–256 characters). The returned array
contains candidate actions, tool names, profile groups, availability and parameter hints.
`available` means advertised on this server. It does not guarantee host version, selection or document readiness.
`read_only` and `profile_excluded` omit hints. `not_implemented` is a known action without a binding.
Examples include Append and Merge (`model_files`), Undo and Redo (`document_action`),
Reset transforms and Reset links (`reset_item_overrides`), Select instances
(`select_items`) and Selection resolution (`selection_resolution`).
Hints are descriptive text. Check required parameters and scope in the active schema.
Section actions include `Вписать выбранное` / `Fit Selection` (`section_box`, `operation=fit_selection`, `apply=false`),
`Параллелепипед` / `Box` (explicit geometry), `Плоскость` / `Plane` (plane specs),
`Параметры плоскости` / `Plane Settings` (`section_planes`, `operation=get`), and
`Связать плоскости` / `Link Planes` (`linked=true`; unlink uses `linked=false`).
Use explicit alignment labels such as `Выровнять по верху` or `Align to top`. Directions use document axes.
Front/back map to south/north and right/left to east/west. Confirm the cut side and choose a plane index and a position
in document units or a selection projection and default to `apply=false` for writes.
All section hints are suppressed when the tool is excluded or read-only, including plane settings.
An empty array means unknown. Multiple hits require disambiguation. No tool is invoked and no hidden schema is exposed.

View/display labels keep inspection separate from previewed mutations:

| RU / EN label | Route and hint |
|---|---|
| `Текущая точка обзора` / `Current viewpoint` | `current_viewpoint_info`; unavailable camera fields remain unknown. |
| `Сохранить точку обзора` / `Save viewpoint` | `create_viewpoint`; supply `name`, choose `folderPath`, preview with `apply=false`, apply with `apply=true`, then verify through `list_saved_viewpoints`. |
| `Сохраненные точки обзора` / `Saved viewpoints` | `list_saved_viewpoints`; request current-tree IDs and follow pagination, without activation. |
| `Активировать сохраненную точку обзора` / `Activate saved viewpoint` | `activate_saved_viewpoint`; resolve an exact path or unique name from the listing, preview, apply with `apply=true`, then inspect `current_viewpoint_info`. |
| `Управление сохраненными точками обзора` / `Manage saved viewpoints` | `saved_viewpoints_manage`; choose an operation and its required fields explicitly. Rename, delete and move labels supply their respective operation, default to preview and require a fresh listing. |
| `Редактировать текущую точку обзора` / `Edit current viewpoint` | `viewpoint_set_camera`; inspect current camera first, require position, up, projection and exactly one target/direction; resolve missing inputs, preview and verify available camera fields. |
| `Поле зрения` / `Field of view` | Same camera route and required inputs, plus `heightField`: perspective vertical radians in `(0, pi)`, orthographic extent in document units. Verify this field only when available. |
| `Освещение` / `Lighting`, `Стиль визуализации` / `Render style`, `Фон` / `Background` | `get_view_display_settings`; reads lighting/style, explicitly reports background readback unavailable. |
| `Изменить фон` / `Set background` | `set_view_display_settings`; choose mode/colors and preview. `plain` takes 1 color, `graduated` 2, `horizon` 4 and requires perspective 3D; colors are `#RRGGBB`. No background readback: setter completion needs a visual check. |
| `Полное освещение` / `Full lights` | `set_view_display_settings`, `lighting=full_lights`. |
| `Освещение сцены` / `Scene lights` | Same setter, `lighting=scene_lights`. |
| `Лобовое освещение` / `Head Light` | Same setter, `lighting=headlight`. |
| `Отключить освещение` / `No lights` | Same setter, `lighting=none`. |
| `Полная визуализация` / `Full render` | Same setter, `renderStyle=full_render`. |
| `Предварительная визуализация` / `Preview` | Same setter, `renderStyle=preview`. |
| `Со скрытием линий` / `Hidden line` | Same setter, `renderStyle=hidden_line`. |
| `Тонированный` / `Shaded` | Same setter, `renderStyle=shaded`. |
| `Каркас` / `Wireframe` | Same setter, `renderStyle=wireframe`. |

Every lighting/style hint defaults to `apply=false` and names `get_view_display_settings` for post-apply verification.
`Точка обзора` / `Viewpoint` offers current-camera inspection and the saved listing as alternatives.
Only entire normalized labels match; negated, compound or parameterized requests do not select a mutation.
Read-only mode retains inspections; unavailable routes omit parameter and verification hints.

## `model_files`

Use `operation=append` or `merge` with 1–64 distinct absolute drive `paths` (no UNC). Preview by default.
Repeat with the latest single-use host `previewId` and `apply=true` within five minutes.
The document, ordered paths, lengths and last-write times must still match. Metadata
checks do not lock inputs against concurrent edits or verify contents, reader
compatibility or dependencies. File identity is checked for accessible files.
The after count is unavailable when native readback fails.
Returns operation, paths, document path, before/after model counts and status
(`preview`, `completed`, or `uncertain` with warning). One native batch, no save or
rollback. A reader may prompt or create caches. Native loading cannot be interrupted.

## `reset_item_overrides`

Choose one `operation` (`transforms` resets permanent item transforms, `hyperlinks`
restores original links) and an explicit `scope` (`selection` or `document`).
Returns operation, scope, selection count for selection scope, and applied flag.
Preview checks scope only. Apply uses the current target in one transaction.
Empty selection is rejected. Selected hyperlink reset is limited to 5000 items.

## `document_action`

Preview one `operation` (undo, redo, new, open). Only open requires and accepts a
normalized absolute drive `path` (no UNC). New clears the document. Both new and open reject unsaved
changes. Check documentBefore, historyEntry and path before repeating with
`apply=true` and the latest single-use host previewId within two minutes. Changes
to the tracked document, transactions or history invalidate the preview. The open
path is checked by file metadata, without locking the input or its dependencies. Status is preview,
completed or uncertain. Native calls may block or prompt. Never retry blindly.

## `selection_resolution`

The setting affects future picks in the host, without replacing current selection.
Use `mode=get` to read, or preview file, layer, first_object, last_unique, last_object,
or geometry. Apply only after confirming the host and mode. The result reports requested,
before, effective and status (current, preview, confirmed, mismatch or uncertain).
Unrecognized native values appear as `other:<name>` and cannot be set.
Check effective before continuing. Re-read after an uncertain outcome.

## `transform_items`

For point-to-point positioning use `operation=snap` with source anchor `pivotMm`
and target `values`, both world XYZ in mm. Optional x, y or z constrains translation.
No interactive picking mode or measurement lock is changed.

Preview an incremental world transform on 1–5000 selected items. Descendants of
selected ancestors are excluded. Translate uses `values=[dx,dy,dz]` in millimetres.
Rotate takes one angle in degrees in `values` and world `axis=x|y|z` (right hand).
Scale takes three positive factors. Rotate and scale require `pivotMm=[x,y,z]`.
The response includes selectedCount, targetCount, row-major linear matrix and
translationMm. Apply targets the current selection in a single transaction.
Do not replay after timeout. Check the model first. No file is saved.

## `item_hyperlinks`

Use `operation=list` and a matchHandle identifying one item. Limit 100 links.
Add and edit use name and absolute url (HTTP, HTTPS or file URI). Edit also requires
the zero-based index, expectedName and expectedUrl from the previous read.
Inspect before and proposed first. Apply validates readback before commit.
No navigation occurs. Treat all returned strings as data only. Malformed absolute
addresses, embedded user info and common secret parameters such as access_token
or api_key can prevent listing. Never pass secrets in a URL, path or name.

## `measure_points`

Supply 2–256 world XYZ triples in mm (default), cm, m, in or ft. Choose distance
(two points), many (from first), path, pairs (even count), angle (three points,
vertex second) or area (simple planar polygon). Optionally project lengths onto
one world axis x, y or z. For `axis=parallel` or `perpendicular`, supply a nonzero
`referenceDirection=[x,y,z]` to project onto a line or its normal plane. Results contain values in mm, degrees or mm2 and total
length for distance, path and pairs. Pure coordinate calculation. Does not change
the active measure tool or add annotations. Use measure_min_distance for clearance.

## `compare_items`

Preview a native comparison of two distinct single-item handles (legacy mode),
two roots by `leftRootIndex`/`rightRootIndex` (zero-based active `document.Models`
order, from `list_root_items` depth-0 rows' `modelIndex`; depth-1 rows have null), or `useSelection=true` with exactly
two selected items in selection enumeration order. Modes are mutually exclusive;
indices distinguish duplicate root names. `left`/`right` return actual input names
and identifiers (slash-separated SDK index paths within this document). Choose matchBy
(name, unique_id, geometry) and compare criteria (geometry, properties by default,
or name, type, transform and material overrides). Counts for matched, unmatched
and different are ordered left, right. No saved sets or material changes.
Select different or unmatched with apply to replace selection on both sides
(1–5000 items). Preview runs the comparison. The native call cannot be interrupted.
`resultKind=none` (default) keeps the fast count path without walking results.
For inspection, request `resultKind=different|unmatched`, `side=left|right`,
`offset=0`, `pageSize=100` (1–200). `rows` contain identifiers, names and current
single-item `handle` values usable by existing item tools; handle TTL/eviction apply.
`total`, `truncated`, `nextOffset` describe only that side and kind, independently
of asymmetric counts. Continue with `nextOffset` and the returned `fingerprint`.
Page requests require `apply=false`. Apply selection separately with `resultKind=none`.
Each call reruns comparison; side, kind, input identity, criteria or result membership/order
changes reject continuation as `StaleMatchReference` before selection changes.
Restart at offset zero without a fingerprint. Pages never infer partner links or
field-level reasons. Native collections are inspected before disposal, not cached.
Offline coverage does not establish parity with the native Compare dialog; L3
must compare both sides using the same two files and options in an agreed window.

Optional `openingReview` uses exported opening inventories instead of native handles.
Omit handles and root indices; leave selection mode and native paging at defaults. Keep `matchBy=name`, `compare=null`, `select=none`, `apply=false`;
conflicting inputs fail with `schema_violation`. This mode performs no native diff or writes.
`openingReview` has `left`, `right`, `alignmentId`, `units="mm"`, `toleranceMm=10`.
Each inventory has distinct nonempty `sourceId`, nonempty `filterId`, `complete=false`,
`unambiguousWalls=false`, `wallKeys=[]`, `openings=[]`. Source/filter IDs identify the
exported model revision and independently filtered selection/search scope; retain them with results.
Alignment ID attests that both inventories were transformed into the same active-document
frame, expressed in mm. Missing alignment remains unresolved; other units are rejected.
Each record has a unique stable source-local `sourceId`, cross-source correspondence `wallKey` and
`openingKey`, `evidenceKind`, and strict 3D finite `minMm`/`maxMm` arrays (absolute coordinates <=1e12).
Only `explicit_opening` (typed opening property records) or `geometry_void` (verified actual
void geometry) establish an opening. A solid or its bounding box is insufficient.
Keys are case-sensitive; `(wallKey, openingKey)` must be unique per inventory.
`complete` attests the entire filtered wall opening inventory, including walls with zero openings;
`wallKeys` enumerates that coverage. `unambiguousWalls` attests one-to-one wall correspondence;
unequal decompositions must be resolved by the exporter or remain unresolved.
At most 5000 total records; non-null inventories/records and finite nonnegative tolerance required.
`openings` response rows retain `left`/`right` evidence and contain `confirmed`, `reason`,
`viewMinMm`/`viewMaxMm`. Native counts are unset. `identical_extents` and `changed_extents`
compare explicit opening bounds within tolerance on all six coordinates, not full shape equality.
`missing_left`/`missing_right` require complete proven inventories and covered, unambiguous walls.
Unpaired keys on both sides of one wall could be renumbering and stay unresolved.
Other candidates have `confirmed=false` with an `unresolved:` reason, including empty inventories.
Aligned valid bounds produce a union review box padded by 100 mm; otherwise view bounds are null.
These are view parameters only; the caller explicitly drives existing view/section tools.

## `find_items`

`find_items` contract v2 retains legacy `whole_model + matchDepth=all` behavior
when the new fields are omitted.

`handlePerCondition=true` requires exactly one `searches` entry with `combineOperator=any`, 2–1000 manually evaluable conditions, and `countOnly=false` (works on `whole_model`, `current_selection`, `under_handle`, and `under_named_node`). Large `whole_model` OR queries with 16+ uniform `Item/Name equals` conditions route through single-pass HashSet traversal instead of sequential native scans; non-equals `whole_model` OR queries are capped at 50 conditions (with a warning at 25+). The search still returns its whole-set handle in `results[0].matches`; `results[0].conditionMatches` adds one row per condition in input order (`conditionIndex`, `value`, `itemCount`, `matchHandle`, null for zero items). Items matching multiple conditions appear in each corresponding handle. `unassignedItemCount` reports matches assigned to no condition, with a warning when positive. The session store keeps the 2000 most recently used handles holding at most 1000000 total item references; adding an entry evicts least recently used handles until both limits fit, but a single oversized entry is retained. A handlePerCondition call whose whole set and condition handles together hold more than 1000000 items is refused with `SchemaViolation` before any condition handle is stored, so no handle in one response evicts another.

Scope inputs:

| Parameter | Default | Notes |
| --- | --- | --- |
| `scope` | `whole_model` | `whole_model`, `current_selection`, `under_handle`, or `under_named_node`. |
| `scopeHandle` | empty | Runtime match handle for `under_handle`; never persist it in a scenario. |
| `scopeNodePath` | empty | Fast exact tree path for `under_named_node`. Pass the `path` a tool printed, verbatim — the segment separator is `" / "` and node names may themselves contain `/`. |
| `scopeNodeName` | empty | Exact case-insensitive display name when `scopeNodePath` is empty. For a bare filename with a known model extension, a unique depth-0 or depth-1 match takes precedence over deeper namesakes. Two distinct matches across these levels are ambiguous. Other names and shallow misses use the full tree within the same 10-second budget. |
| `matchDepth` | `all` | `first` returns the shallowest match on each branch and prunes that item's descendants; `all` preserves legacy behavior, which is pruned on `whole_model` and unpruned when scoped — see *Pruning* below. |
| `countOnly` | `false` | Returns counts, depth histogram, and sample model values without creating a handle or preview. |
| `preflight` | `false` | Returns the interpreted request and clarification questions without running a search. |
| `includeBoundingBox` | `false` | Adds `boundingBox` (`min`, `max`, `center`, `size` in document units) of everything the handle holds to each returned match and condition match. `null` means no geometry, or not computed when a warning says the time limit was reached. Refused with `countOnly=true`. |

Simple comparisons are `equals`, `not_equals`, `contains`, `starts_with`,
`ends_with`, `wildcard`, `defined`, and `not_defined`. `ignoreCase`,
`ignoreDiacritics`, and `ignoreCharWidth` apply to simple mode; advanced
conditions retain their per-condition flags. Inside a grouped `searches`
condition, `comparison` and `operator` are interchangeable names for the same
field; `operator` wins when both are set.

Scoped traversal starts from the selected/handled/named roots and does not run a
global native search first. The output adds `matchedItemCount`,
`scannedItemCount`, `depthHistogram`, `sampleValuesFromModel`, and `warnings`.
With `countOnly=true`, no match handle is registered.

### Background search (`start_find_items`, `find_items_status`, `cancel_find_items`)

For heavy whole-model or large-OR searches that risk the 55-second synchronous `find_items` timeout, `start_find_items` runs the search as an asynchronous, UI-yielding chunked job on the host and returns immediately with `operationId` and `instanceId`. Each UI timer slice scans up to `chunkMaxItems` (100–50000, default 5000) nodes or `chunkMaxMs` (20–1000 ms, default 150 ms), up to `maxScannedItems` (up to 20000000, default 5000000), supporting both single-pass uniform `Item/Name equals` HashSet matching and general condition matching (including `handlePerCondition=true`, `countOnly=true`, and `matchDepth=first|all`). Poll `find_items_status(operationId, instanceId)` (read-only, bypasses `host_busy`) for progress (`scannedItemCount`, `matchedItemCount`, `chunksProcessed`, `elapsedMs`) and the completed `result` (`FindItemsResponse` with registered `matchHandle` and `conditionMatches`). Call `cancel_find_items(operationId, instanceId)` (bypasses `host_busy`) to cancel before the next UI chunk and release intermediate wrappers cleanly. Runtime chunk timing and cancellation behavior await an agreed L3 window.

### A condition must name its property's category on the whole-model route

`SearchCondition` takes a category with every property — the surface is
`HasPropertyBy{CombinedName,DisplayName,Name}`, with no property-only factory — so a
condition that gives no category is **inexpressible** to the engine rather than
ambiguous. It used to be sent with `string.Empty`, asking for the property in the
category literally named `""`, which matches nothing and does not error. Measured
live on `6501.5.nwd`: `/DN equals "150mm"` returned **0** from the engine and **135**
from a traversal over the same nodes, while `AVEVA/DN equals "150mm"` returned 135
from both.

An empty category means "any category" to the manual matcher and "the category named
empty-string" to the engine, so the traversal can express something the engine
structurally cannot. The two routes are now split by which of them can answer:

| request | before | after |
| --- | --- | --- |
| `whole_model`, no category | `0`, `not_found`, warning claiming the count is exact | `schema_violation` naming the constraint and both ways out, 87 ms |
| `whole_model`, category given | 135 | 135, unchanged |
| scoped `matchDepth=all`/`countOnly`, no category | answered by the traversal | unchanged |
| scoped `matchDepth=first`, no category | native, so `0` | **answered by the traversal**, because a category-less condition is no longer eligible for the scoped engine path |

The rule behind that split, because it decides the next case of its kind too:
**refuse only where no route can answer, and fall back wherever one can.** The
boundary is not "native versus manual", which is an implementation fact; it is
whether anything can answer the request. The whole-model route refuses because its
traversal cannot finish on a model of any size — falling back there would swap a
confident zero for a 45-second failure whose message talks about narrowing the scope
rather than naming the category. Every scoped route falls back because its traversal
can finish.

A caller planning a client should read the asymmetry off the table above rather than
discover it from an error: **a condition needs its category on `whole_model` and does
not when scoped.** Every scoped route falls back and answers, so no caller that gets a
correct answer today loses it — the only behaviour that changes is the one that was
returning a zero it called exact.

The refusal also covers the case where the property genuinely exists in no category
and `0` was the right answer. That is accepted deliberately: a caller cannot today
distinguish "no such property" from "property in a category you did not name", and
that indistinguishability is the defect. An error stating the constraint is truthful
under both readings; a `0` is truthful under only one.

### Pruning: `whole_model + matchDepth=all` is pruned, scoped `all` is not

`scope=whole_model` with `matchDepth=all` (and no `starts_with`/`ends_with`
condition) is answered by the native Navisworks
`Search`, which runs with `PruneBelowMatch = true`: the engine **does not return
descendants of a matching item**. Scoped `matchDepth=all` requests and
`starts_with`/`ends_with` conditions use the manual traversal, which returns
nested matches for `matchDepth=all`. Eligible `matchDepth=first` requests,
including `scope=whole_model`, use the native search with pruning on because
pruning and `first` mean the same thing there; see the next section for what
makes a request eligible and what that costs in `scannedItemCount`.

This asymmetry is the long-standing whole-model contract and is kept
deliberately; `PruneBelowMatch` is now assigned explicitly rather than inherited
from the SDK default. It is not silent: when a pruned whole-model search returns
at least one match that has children, the response carries a warning naming the
pruning and pointing at the scoped alternative. When every match is childless,
pruning cannot have changed the result and no warning is emitted.

Measured on `6501.5.nwd` (~88k nodes, Navisworks 2027), `Item/Name contains
"Copy-of-"`:

| Call | Result |
| --- | --- |
| `scope=whole_model, matchDepth=all` (pruned) | 57 |
| `scope=under_handle` over `/STORE` only, `matchDepth=all` (unpruned) | 1626 |
| `scope=under_handle` over `/STORE` only, `matchDepth=first` | 11 |

For a complete subtree answer, scope the search and use `matchDepth=all`.

### The printed path is the path `scopeNodePath` accepts

Every tool that reports an item reports a `path` joined with `" / "`, and
`scopeNodePath` takes that path back. This did not hold until the split stopped
using the bare `/` character: node names in a plant model begin with `/`, so
`"6501.5.nwd / /STORE"` became `["6501.5.nwd", "STORE"]` and matched nothing.
Measured on `6501.5.nwd`:

| Call | Before | Now |
| --- | --- | --- |
| `find_items`, `under_named_node`, `scopeNodePath` from `list_root_items` | `schema_violation: resolved 0` | 11 matches in 75 ms |
| `list_item_children` with `parentPath` from its own output | `Parent item was not found by fast path` | 3 children in 71 ms |
| a six-segment path with Cyrillic and slashes | `resolved 0` | 8 matches in 26 ms |

Each result is identical to the same scope addressed by handle, so the documented
fast option no longer costs an extra round trip. A plain `a/b/c` or `a\b\c` path
still splits on the character, for callers that never had a printed path.

### `whole_model` + `countOnly=true` is answered by the engine

`countOnly` used to force the manual traversal on every scope so that
`scannedItemCount` could be reported. For `scope=whole_model` that meant walking
the entire model, which on any real model exceeds the 45 second budget and returns
`command_failed` rather than a count. Measured on `6501.5.nwd`:

| Call | Before | Now |
| --- | --- | --- |
| `Item/Name contains "of BRANCH /Copy-of-15.15-…"`, `countOnly` | `command_failed` after 45 264 ms | **115 in 404 ms** |
| `Item/Name contains "GASKET 1 of BRANCH"`, `countOnly` | `command_failed` | **3616 in 762 ms** |

`matchedItemCount`, `depthHistogram` and `sampleValuesFromModel` are exact, and the
count now agrees with the same query run without `countOnly` — previously the two
could not be compared, because one of them never answered. No match handle is
registered, as before.

`scannedItemCount` is **`0`**, because the engine reports matches rather than how
many nodes it walked, and the response carries a warning saying so, so that a zero
is not read as "nothing was scanned". Scoped `countOnly` is unchanged and still
reports a real `scannedItemCount`: `scope=under_handle` over `/STORE` with
`matchDepth=all` returns 1626 matches and 6457 scanned nodes in 119 ms.

Being a `whole_model` + `matchDepth=all` call, a `countOnly` count is pruned by the
contract above, and carries the pruning warning on the same condition as the
non-`countOnly` form.

### Scoped `matchDepth=first` is answered by the engine

An eligible search with `matchDepth=first` is handed to the native Navisworks search
rooted at its scope. This includes `scope=whole_model` alongside
`current_selection`, `under_handle`, and `under_named_node`. The search uses
`PruneBelowMatch = true`. Engine pruning *is* `matchDepth=first` — stop at
the shallowest match on each branch — so the two paths return the same set, and
the engine does the walking.

A request falls back to the manual traversal, which stays the reference
behaviour, when any of these hold:

- `matchDepth=all` — pruning is the wrong semantics;
- `countOnly=true` — a *scoped* count still traverses, because the engine reports
  matches rather than nodes walked and `scannedItemCount` is what that call is
  asking for. A scoped subtree is small enough to walk; a whole-model count is
  not, which is why `scope=whole_model` with `countOnly=true` is answered by the
  engine instead (see below);
- the search combines with `any`, or a condition carries `logicalOperator=or` —
  native conditions are ANDed;
- a comparison other than `equals`/`contains`/`wildcard`;
- `negate` or `inheritFromAncestor` on any condition.

`scannedItemCount` is `0` when the engine answered; `matchedItemCount`,
`depthHistogram` and `sampleValuesFromModel` are filled as usual. Setting
`NAVISHELPER_FIND_ITEMS_NATIVE_SCOPE=0` forces every scoped search back onto the
manual traversal.

Measured on `6501.5.nwd` (~88k nodes, Navisworks 2027), scope = the nine
discipline roots under `/6501.5`, `matchDepth=first`:

| condition | engine | manual traversal |
| --- | --- | --- |
| `Item/Name contains "6501.5."` | 9 matches, 148 ms | 9 matches, 21 ms |
| `Item/Name contains "насос"` | 1 match, 253 ms | `command_failed` after 45 018 ms |
| `Item/Name contains "zzzz-no-such-item"` | 0 matches, 257 ms | `command_failed` after 45 029 ms |

The manual traversal is competitive when matches are shallow and plentiful, and
cannot answer at all once it has to walk deep into a large scope.

### Result identity

Matches are deduplicated by model item identity, not by the displayed tree path.
A Navisworks model can contain several genuinely different siblings that share a
display name, so two rows in `preview` may look identical while referring to
different items; `itemCount` counts them separately and the match handle holds
them all. Text warnings flag mixed
Cyrillic/Latin input or Latin letters that commonly resemble Cyrillic ones.
For numeric equality, pass `dataType="double"` (or another explicit numeric
type). Decimal values accept a dot or a comma in searches and in persisted Search
Sets: `2,5` and `2.5` are the same number, also in displayed values with a unit.
Spaces may group thousands. The one ambiguous form, a single comma after one to
three digits (not `0`) and before exactly three (`1,234`), follows the regional settings of the Navisworks machine:
1234 where the decimal separator is a dot, 1.234 where it is a comma. Send `1234`
or `1.234` to avoid it. Without `dataType`, a numeric-looking
value may be interpreted as display text and fail to match the native numeric
property.

For grouped `AND` searches, the runtime planner evaluates selective exact and
inherited anchors first. When creating a persistent Search Set, keep exact
`Source File` as the first condition, followed by expensive inherited/material
properties. Navisworks preserves the saved condition order, and this can reduce
resolution time substantially.

Match handles (`mh_*`) are session traversal references, not stable model
identities. They can expire or be invalidated by intervening document/search
changes; `stale_match_reference` now states whether a handle expired after idle
time, was evicted from the 100 most recently used handles, was cleared on a
document change, or was never issued by this host. Repeat the originating search.
For durable scope, prefer `scopeNodePath` or a Selection Set `itemId` freshly obtained from
`list_selection_sets`.

## `clash_tests_from_sets`

Creates one Clash Detective test for each pair of static Selection Sets or
dynamic Search Sets. Both sides are stored as native Navisworks
`SelectionSource` references (`sideBinding="selection_source"`), not snapshots.
Dynamic Search Sets are therefore re-evaluated whenever Navisworks runs the
test.

- Dry-run is the default and returns resolved `itemId`, path, set type, current
  A/B member counts, planned test name, empty-set warnings, and name conflicts.
- An inline set reference accepts document-local `itemId`, full `path`, or
  unique `name` plus optional one-based `occurrence`. `itemId` is not portable
  between documents. In a versioned transfer plan, the exact full set-tree
  path is authoritative and `itemId` is retained only as source diagnostics.
- Input is either inline `pairs` or `planPath`; the JSON file may be a legacy
  pair array, `{ "pairs": [...] }`, or `navishelper.clash-test-transfer` v1.
  Transfer definitions preserve each test's exact name, type, explicit tolerance,
  self-intersection flags, and supported same-file ignore rule. The default
  limit is 200 and the hard maximum is 500.
- `overwriteExisting=true` replaces a same-name test. `pairNameTemplate` uses
  the same tokens/transforms as matrix creation.
- `primitiveTypesA` and `primitiveTypesB` select the primitive types checked on
  each side for every pair: `triangles`, `lines`, `points` (case-insensitive,
  combined as flags). Empty or all-blank lists keep the Navisworks default;
  unknown values fail validation before any tests are changed.
- `runAfterCreate=true` returns `runOperationId` and starts the asynchronous
  runner using `runBatchSize` and `perTestTimeoutSeconds`.
- `continueOnError=false` enables operation-level rollback of tests created or
  replaced earlier in the same call when a later resolution/conflict/mutation
  fails. Legacy callers keep `continueOnError=true` by default.

For ordinary new `set × set`, `root × set`, or `root × root` definitions, call
`clash_tests_from_sets` directly. Model roots accept exact `rootName` and/or
`sourceFile`; a direct child of a model root adds `childName`, and `clash_tests_export` writes such a side as `model_root_child`; any model-tree node at arbitrary depth (including federated `.rvm` children under an `.nwd` root) can also be referenced directly via `modelPath` using the exact printed `" / "`-delimited path (same syntax as `clash_one_vs_rest`'s `targetPath` and `list_item_children`'s `parentPath`, not combinable with other selectors on the same side); set sides remain live native Selection Sources.

## `clash_one_vs_rest`

Creates Clash Detective tests for one model tree node against its siblings, at
any tree level: marks inside one RVM as well as appended file roots. Request:
`NavisHelper.Contracts/ClashOneVsRestContracts.cs`; naming and filtering:
`ClashOneVsRestPlanner`.

- The target is `targetMatchHandle` (preferred for deep nodes) or the exact
  printed `targetPath`, resolved like `list_item_children`'s parent. Only the
  target and its parent's direct children are read; when the target is a model
  root, the rest is every other model root. No whole-tree walk.
- `mode=pairs` (default) plans one test per sibling; `mode=single` plans one
  test against a set holding every included sibling.
- The default call has no filters. `includeNameMasks` / `excludeNameMasks` are
  case-insensitive `*`/`?` masks on the raw name or its label; an exclude wins.
  `bboxPrefilter=true` skips siblings whose bounding box does not come within
  `toleranceMm` of the target's, lists them in `bboxSkippedNames`, and keeps
  nodes without a box (warning).
- Each side is an explicit Selection Set written by `create_selection_set`'s
  code into `setFolder` (default `Clash one vs rest/<target>`). Explicit, not a
  Search Set, so tests over successive NWD iterations keep testing the same
  items. Names are labels: the display name without `/`, so
  `/12470-14-1400/PI` becomes `12470-14-1400 PI`; equal labels get ` (2)`.
- Test names come from `pairNameTemplate` with `{a}`, `{b}` and `{index}`,
  default `{a} vs {b}`. `testType` defaults to `hard` and `toleranceMm` to 1.
  `pairOverrides=[{nameMask, testType, toleranceMm}]` gives a pair its own
  type and tolerance; the first mask matching side B wins.
- Dry-run is the default. Every pair has a `status`: `planned`, `created`,
  `replaced`, `conflict` or `skipped`/`failed`, with a `reason`
  (`set_exists`, `test_exists`, `set_failed`, or the creation error). Without
  `overwriteExisting=true`, an existing same-name set or test is a conflict,
  never silently reused.
- `apply=true` writes the sets, then creates the tests through
  `clash_tests_from_sets` with `continueOnError=true`. Tests are never run.
  The default `limit` is 200 planned tests, maximum 500.
- Composite-object merging is not set by this tool and stays at the Navisworks
  default for a new test; batchtest import treats `merge_composites` as
  unsupported for the same reason.

## Clash Test transfer between documents

The portable JSON schema is:

- `schema: "navishelper.clash-test-transfer"`;
- `version: 1`;
- `tests[]` with exact `name`, `testType`, `toleranceMm`, sides `a`/`b`,
  supported ignore rules, warnings, and unsupported settings;
- set sides identified primarily by exact full Selection Sets tree `path`;
- model-root sides identified by `rootName` and/or `sourceFile`.

`toleranceMm` is nullable: an explicit source tolerance is preserved in
millimeters, while an omitted XML/JSON tolerance remains unset so the target
Navisworks default is retained. XML omission is reported as a warning.

`clash_tests_export` is read-only with respect to the Navisworks document.
For a `model_root_child` side under the document root (a single-file NWD), export records only `childName` when that name is
unique among the document's direct children and model roots; otherwise it keeps `rootName`/`sourceFile`. Resolution tries the
recorded model first; when that model is absent (another revision, or an NWF where the file is a model root) or none was
recorded, it searches direct children and model roots of all models by that name and requires one match.
With `apply=false`, it builds the full preview but never creates an output
file: `outputWritten=false`, `artifactStatus="not_written_dry_run"`, and the
requested absolute path appears only as `calculatedOutputPath`. With
`apply=true`, `outputPath` is required. The tool serializes to
`outputPath + ".partial"`, flushes, atomically completes the target, verifies
existence/readability/size, and returns `outputWritten=true`, `bytesWritten`,
and SHA-256. Existing targets require `overwriteExisting=true`.

`background=false` is the default. With `background=true`, the server returns
`backgroundOperationId` immediately with `applied=false`; this is an acknowledgement,
not the export result. Poll `background_job_status` for the tool's full response.
The server owns the host call independently of the MCP request, with a 10-minute
host timeout (the synchronous path keeps its 10-minute timeout).

`clash_batchtest_import` accepts the supported subset of Autodesk
`nw-exchange-12.0` `<batchtest>` XML. The adapter accepts only exact
`lcop_selection_set_tree/<full path>` locators confirmed by the Autodesk XSD,
then routes the common transfer plan through `SelectionSetReferenceResolver`
and `clash_tests_from_sets`. It does not guess undocumented model/file locator
syntax. JSON transfer plans cover `root × set` and model-root references.

The XML reader prohibits DTDs and external entities, sets `XmlResolver=null`,
does not load XSD/schemaLocation resources, enforces a 10 MB input bound and a
bounded test count, and matches elements by local name for namespace-tolerant
parsing. Dry-run resolves both exact paths and reports current member counts,
type/tolerance, conflicts, unsupported settings, and side-specific failures.
`apply=true` never runs the created tests. Clash results, result viewpoints,
comments, calculation state, and saved historical results are never imported.
With `apply=false`, fail-fast controls never truncate preview: every test is
still resolved so the operator can review all conflicts and missing sides.

## Asynchronous clash runs

`clash_run_batch` resolves exact names, current test handles, and/or a name
prefix, then returns immediately with `operationId`. It runs one native test per
UI callback and pauses after `batchSize`. Continue with `clash_run_resume`.
With `autoContinue=false`, each pause is an in-memory checkpoint in this host.
Restarting loses the live operation. `elapsedSeconds` includes pauses.

For optional durable progress, start `clash_run_batch` with `checkpointEveryNTests` from 1 to 50000.
Zero (default) disables the file. Use a saved, unmodified document. Its file and any NWF model files must be readable for hashing at start and recovery.
Dry runs never write. With `apply=true`, initialization must succeed before any test starts.
Keep the returned `checkpointId` and `checkpointFile`. The host atomically replaces the JSON file in
`%LOCALAPPDATA%\NavisHelper\Mcp\checkpoints` at each interval, on pause and on termination.
The file (32 MiB maximum) includes source host, document, test identities and unabridged outcomes.
It stays local until removed. After an update failure the run continues with a warning.
Compare `checkpointProcessedCount` to `processedTestCount` for the last committed progress.

After a restart, call `clash_run_batch` with only `recoverCheckpointId`, `apply=false` and optional host and row limit.
The saved document path and content, model identities and digest of the complete ordered test GUID/name list must match.
Each write includes all selected rows. Choose a larger interval for large runs to reduce synchronous file I/O.
The historical response has `state="checkpoint"` and no live operation ID. Inspect `testsTruncated` before using rows.
Verify results in the model and explicitly submit the required test handles as a new batch.
No model save, replay or live resume is implicit. A completed row does not prove that its results survived.
`etaSeconds` estimates the remaining test time from completed and failed test durations
before row limiting, excluding future pauses and scheduling delays. It is zero on
completion and absent or null when no estimate is available, including while paused.
`clash_run_status` is read-only and bypasses `host_busy`;
`cancel_clash_run` is cooperative and also bypasses `host_busy`.

Read `processedTestCount` against `totalTestCount` for progress and `remainingTestCount`
for outstanding work. `elapsedMs` covers the run. Set `waitForCompletion=true` with
`waitSeconds` for a bounded wait. Without that flag the status check returns immediately.

`clash_pair_tests_create`, `clash_run_batch`, `clash_run_resume`, `clash_run_status`,
`cancel_clash_run`, and `clash_manage_tests` accept `maxTestRows` (default 25,
clamped to 0–5000; 0 returns counters only). The MCP server caps `tests` after the
host answers. Only when truncating, problem rows (errors, timebox overruns, or
failure/conflict/skip/timeout/unsupported/not-found statuses) come first; order
within each group is preserved. A fitting list keeps its original order.
`testsTruncated` reports the cut; `totalTestRowCount` counts rows before the cap.
All operation counters still cover every test, and host requests are unchanged.

Navisworks exposes a synchronous per-test calculation API. Consequently,
`perTestTimeoutSeconds` is an advisory timebox: an overrun is reported after
that test returns, and cancellation takes effect before the next test. The
current native test is never force-aborted because that is unsafe for the
document.

## `measure_min_distance`

On **Navisworks 2026 under .NET Automation only**, first run `capture_current_view` with `apply=true` and a permitted output path on the active view.
Wait six seconds after the first successful capture and at least three seconds after each native clearance call returns.
A cold, unavailable or settling view returns `command_failed`. Recapture after replacing the model or changing the active view.
Every selected item on both sides must be a geometry leaf (`schema_violation` otherwise). This applies to paths, sets and handles even with `allowHeavy=true`.
The guarded path skips the native seed pass and checks complexity after any radius filter. No automatic view edits or sleeps are performed.

On success, `measuredLeafPathA` and `measuredLeafPathB` identify sides supplied to the successful native call as exactly one geometry leaf.
`measuredLeafBoundsA` and `measuredLeafBoundsB` give the available min and max coordinates in document units.
Aggregate sides produce warnings and omit the corresponding details. This includes multi-item seed passes even if pruning later leaves a single item.
Printed paths can coincide. Use single-item handles to compare siblings and verify material independently before treating a clearance as steel-to-steel.

Optional `preferInnerCylinder=true` checks each multi-geometry side before radius filtering. It requires two sibling leaves
with nested coaxial circular walls and matching end planes. The conservative mesh check supports regular triangulated
walls with one axial band between two end rings, at least 12 sectors and up to 8192 triangles per leaf.
The inner radius must clear the outer polygon's apothem including mesh tolerances. Thin gaps may be rejected
even with aligned rings. Unsupported or ambiguous pairs require explicit single-leaf handles.
A single geometry stays unchanged. Default false preserves aggregate measurement.
`innerCylinderSelectedA` and `innerCylinderSelectedB` flag narrowing. Warnings explain the radii in document units.
Input and total geometry counts remain original. Bounding boxes and clearance use the selected geometry.
The smaller radius does not establish material or prove that the selected surface is steel.

Measures the exact minimum 3D clearance between two model item sets (side A and side B) using Navisworks's native `DocumentClash.TryCalculateMinimumClearance(ModelItemCollection, ModelItemCollection, bool, out MinimumClearanceResult)` API. Read-only (`ToolEffects.None`); never creates temporary clash tests or mutates selection.

- Each side (`A` and `B`) must specify **exactly one** selector: `matchHandleA`/`B` (runtime handle from `find_items`/`find_root_items_by_name`), `pathA`/`B` (exact printed `" / "`-delimited model-tree path), or `selectionSetA`/`B` (Selection Set or Search Set name/path). Missing or combined selectors return `SchemaViolation`.
- An ambiguous path returns `command_failed` without measuring. The error text ends with a JSON object containing `side`, `documentUnits`, `candidateCount`, `candidatesTruncated` and up to ten `candidates`. Each has a single-item `matchHandle` and optional `bounds.min` and `bounds.max` in document units. Inspect candidates with `match_handle_items` when needed. Replace the ambiguous path with the chosen side's handle, for example `matchHandleB` instead of `pathB`. Equal bounds can still refer to distinct nodes. Handles expire with the session's normal limits.
- Optional `useCenterlines=false`: when `true`, measures to/from centerlines when available.
- Output: `found`, `distanceDocUnits`, `distanceMm`, `deltaXDocUnits`/`Y`/`Z`, `deltaXMm`/`Y`/`Z`, `horizontalDistanceMm` (XY), `verticalDistanceMm` (|dZ|), `bboxMinDistanceDocUnits`, `bboxMinDistanceMm` (AABB comparison), `documentUnits`, `useCenterlines`, `pointOnA`, `pointOnB`, `pointAOnCenterline`, `pointBOnCenterline`, `sideALabel`, `sideBLabel`, `sideACount`, `sideBCount`, `message`, `warnings`. Live Navisworks runtime behavior awaits an agreed L3 window.

## `find_items_by_bbox`

Read-only spatial search over model-item axis-aligned bounding boxes. It never changes the Navisworks selection, visibility, or saved state. Coordinates are raw global coordinates in the active document's native units; this v1 contract deliberately does not apply local-origin, grid, rotation, or unit transforms.

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `min`, `max` | `{x,y,z}` | required | Opposite corners of an axis-aligned zone. All six values must be finite and each `min` component must be less than or equal to its corresponding `max` component. |
| `matchMode` | string | `intersects` | `intersects` returns overlapping item boxes, `contains` returns boxes wholly inside the zone, `center` returns boxes whose center is inside the zone. `overlaps`, `inside`, and `centre` are accepted aliases. |
| `includeHidden` | bool | `true` | Include hidden model items. Navisworks hides an item's descendants with it, so `false` skips the whole subtree of a hidden ancestor, not just the hidden item itself. |
| `includeContainers` | bool | `false` | Include non-leaf hierarchy/container items. |
| `nameContains`, `excludeNameContains` | string | empty | Literal case-insensitive substrings of the item's own display name. Surrounding whitespace is trimmed. Exclusion wins. Both combine with the source filter before counting, preview and handle creation. Children of a rejected container remain eligible. |
| `sourceFileContains` | string | `""` | Optional case-insensitive source-file filter. |
| `maxScannedItems` | int | `100000` | Traversal safety limit, clamped to `1..500000`. The host also has a ten-second runtime budget. |
| `maxResults` | int | `5000` | Returned-match safety limit, clamped to `1..10000`. |
| `previewLimit` | int | `10` | Bounded item preview length, clamped to `1..50`. |
| `instanceId`, `navisworksVersion` | string | `""` | Optional host targeting. |

Outputs:

| Field | Type | Notes |
| --- | --- | --- |
| `coordinateSpace` | string | Always `document_global` for this version. |
| `min`, `max`, `matchMode` | scalar/object | Echo normalized spatial query. |
| `scannedItemCount`, `matchedItemCount`, `returnedItemCount` | int | Scan count, unique matches observed, and bounded returned matches. |
| `traversalTruncated`, `resultsTruncated` | bool | Safety/runtime or result-limit truncation indicators. Do not treat a truncated result as exhaustive. |
| `prunedModelCount` | int | Appended models skipped whole, before any of their items was enumerated. See *Pruning whole models* below. |
| `outsideItemCount` | int | Items whose own bounding box missed the zone, leaves included (a leaf has no subtree to skip but still counts). None of their descendants were walked, and none of those descendants reach `scannedItemCount`; the outside item itself does. Same meaning as `isolate_by_box`'s `outsideItemCount`. See *Pruning whole models* below. |
| `matchHandle` | string | Present when at least one match is returned; pass to `select_items`, visibility tools, or `create_selection_set`. |
| `preview[]` | array | Bounded `displayName`, `path`, `sourceFile`, `min`, and `max` data. |
| `warnings[]` | string[] | Non-fatal unreadable-bbox or truncation warnings. |

#### Pruning whole models

**`maxScannedItems` counts items the traversal *examined*, not items in the zone**, and
every filter in the walk runs after the counter has already counted the item. That is why
`traversalTruncated` used to leave a caller with one move — raise the cap toward its
500 000 ceiling and hope to land inside the host's ten-second budget — and why the
truncation warning used to say in so many words that **narrowing the zone does not
help**.

An appended model is now skipped **whole**, before any of its items is enumerated, when it
cannot hold a match at all:

| ruled out by | test |
| --- | --- |
| its own extents | the model's bounding box does not overlap the requested zone |
| its source file | `sourceFileContains` is set and the model's file cannot contain it. A model loaded from an `.nwd`/`.nwf` file is never pruned this way: the container's own name is not the files its items came from, so only the per-item filter decides |

`prunedModelCount` reports how many were skipped. Their items never reach
`scannedItemCount`, which is the whole point — the two numbers together say how much of
the model the call actually walked.

The extents test needs no `matchMode`, and that is worth stating because it looks like it
should. If a model's extents miss the zone then no descendant box can overlap it
(`intersects`), none can lie wholly inside it (`contains`, which implies overlap), and no
box's centre can fall in it (`center`, since a centre lies within its own box). Non-overlap
rules out all three.

**What this does and does not change.** The per-item zone test is still read after the
counter, so no *counted* item got cheaper. The walk does now stop at an item whose own
box misses the zone: Autodesk defines an item's bounding box as enclosing its children,
so that subtree is provably empty in every match mode — the same argument as for a
model, read on the item's box — and `outsideItemCount` reports how many items had their
own box miss the zone, leaves included. None of their descendants were walked, and none
of those descendants reach `scannedItemCount`. Narrowing the zone therefore reduces the
scan within a model as well as between models, with two honest limits: a zone that
spans every subtree prunes nothing and still pays one box read per container
(`includeContainers=false` no longer skips that read), and a `sourceFileContains`
filter remains the lever that prunes whatever the geometry.

**Fail open, deliberately.** A model whose extents or file name cannot be read is scanned,
not skipped, and a warning says so. A prune is only worth having because it is provably
empty; "we could not tell" is not that, and recording it as such would silently drop
matches.

**One assumption, and it has been checked.** Pruning by extents assumes a model's extents
enclose its descendants' boxes, which is what extents mean but cannot be proven from
outside the Navisworks API. A wrong assumption can only *lose* matches, never invent them,
so the check is a comparison against a build with pruning removed.

Run on the rig on 2026-09-22, on `D:\Downloads\6513.nwd` — chosen because its walk
**completes**: 41 016 items scanned with `traversalTruncated: false`, where `6501.5.nwd`
runs out of the ten-second budget and a truncated zero would prove nothing. The model's own
extents were located first by bisecting on `prunedModelCount` itself, which makes the prune
its own oracle, and six slabs were placed immediately outside the six faces it reported.

| query | pruning on | pruning off | equal |
| --- | --- | --- | --- |
| just outside the x-low face | 0 matched, 0 scanned, 96 ms | 0 matched, 41 016 scanned, 927 ms | yes |
| just outside the x-high face | 0, 0, 15 ms | 0, 41 016, 830 ms | yes |
| just outside the y-low face | 0, 0, 14 ms | 0, 41 016, 634 ms | yes |
| just outside the y-high face | 0, 0, 13 ms | 0, 41 016, 682 ms | yes |
| just outside the z-low face | 0, 0, 13 ms | 0, 41 016, 614 ms | yes |
| just outside the z-high face | 0, 0, 12 ms | 0, 41 016, 627 ms | yes |
| a zone covering everything | 26 762, 41 016, 2 196 ms | 26 762, 41 016, 1 563 ms | yes |
| `sourceFileContains` matching nothing | 0, 0, 12 ms | 0, 41 016, 1 006 ms | yes |

**Every count is identical, and every run completed**, so the zeros are complete answers
rather than truncated ones — which is what makes this a comparison and not a coincidence.
With pruning off, each of the six slabs outside the reported extents walked all 41 016 items
and found nothing: no item on this model lies beyond its model's extents. The file test is
covered by the last row for the same reason.

What the comparison does **not** cover, stated so nobody reads more into it: one document,
and one with `modelCount: 1`. Partial pruning across several appended files was compared on
a 438-model NWF with `isolate_by_box`: equal counts, see *The fifth window* in
`docs/MCP_TOOL_BASELINE.md`. That confirms the multi-model decisions, not the extents
assumption, because both walks start from the same model roots. And the assumption is
checked, not proven; a
model whose items escape its extents would break it, and the same comparison is how such a
model would show up.

## Host Diagnostics Tools

### `last_operation_status`

Returns authoritative in-process Navisworks host status for a recent `requestId`. Use it after `request_timeout`, client cancellation, broken pipe, or when a command may have completed but the MCP client did not receive the response.

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `requestId` | string | `""` | Request id from `mcp_recent_calls` / MCP server logs. **Leave it empty to ask about the most recent host operation.** A client whose transport dropped the reply never received a request id, because the id arrives with the reply -- so requiring one made this tool unusable in the case it exists for. Measured live: a `find_items` call reported `request_timeout` at the client while the host log recorded that same call completing `ok` in 118 ms. |
| `instanceId` | string | `""` | Optional explicit Navisworks host. |
| `navisworksVersion` | string | `""` | Optional version filter. |

Outputs:

| Field | Type | Notes |
| --- | --- | --- |
| `found` | bool | `false` if the bounded in-memory host history no longer has the request id or Navisworks restarted. |
| `state` | string | `running`, `completed`, `failed`, or `not_found`. |
| `ok` | bool? | `true` for completed, `false` for failed, null while running/not found. |
| `errorCode`, `errorMessage` | string | Populated for failed requests. |
| `responseTruncated` | bool | `true` when the command completed but the response had to be reduced to fit the named-pipe frame limit. |
| `resolvedFromMostRecent` | bool | `true` when `requestId` was empty and the host answered about the most recent operation. **Compare the returned `command` against the call you lost before trusting the rest** -- the host answers about the newest operation it *has*, which is not necessarily yours. |

Status polls -- `last_operation_status`, `clash_report_status`, `clash_run_status` -- are never written to the operation history: all three `RecordOperation*` methods return early for them, so that a polling loop cannot evict the real operation from a bounded history. Two consequences:

- Repeated no-argument asks are idempotent. The second ask still names the lost call rather than the first ask.
- **If a status poll is itself the call whose reply was lost, a no-argument ask answers about an older, unrelated operation.** It cannot do better; the poll was never recorded. This is why `command` is in the response and why checking it is not optional.
| `responseType`, `startedAtUtc`, `completedAtUtc`, `elapsedMs`, `message` | scalar | Execution diagnostics. |

The history is process-local and bounded; it is reset when Navisworks exits. A request whose UI callback is still queued at the host timeout is not executed and stays `failed/request_timeout`, while a callback that already started may later change the entry to `completed`; a completed timeout record is not overwritten back to failed.

### `host_status` process diagnostics

`host_status` also reports seven additive process diagnostics next to `workingSetMb`:
`gcGen0Collections`, `gcGen1Collections`, `gcGen2Collections` (int, per-generation `GC.CollectionCount(n)`),
`managedHeapMb` (double, `GC.GetTotalMemory(false)` in MB -- the host never forces a collection to fill it),
`privateMemoryMb` (double, `Process.PrivateMemorySize64` in MB), `processCpuMs` (long, `Process.TotalProcessorTime`
in ms), and `handleCount` (int, `Process.HandleCount`). The three collection counts and
`processCpuMs` are cumulative since the process started; the other three are current levels.
All seven are meant to be compared between two reads, not read on their own: sample before
and after a workload and compare. The collection counts overlap: a generation-1 or
generation-2 collection also collects the generations below it, so `gcGen0Collections` counts
every collection, and `gcGen1Collections` counts those that reached generation 1 or 2. They exist to find
out whether the "Throughput falls call after call" slowdown recorded in
`docs/MCP_TOOL_BASELINE.md` tracks GC, heap or handle growth; what they showed is recorded
there.

## Startup And Timing Tools

### `list_recent_navisworks_files`

Reads the current Windows user's Navisworks Recent File List registry entries. Navisworks does not need to be running.

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `navisworksVersion` | string | `""` | Optional `2024`, `2025`, `2026`, or `2027`; empty means all supported versions. |
| `limit` | int | `10` | Maximum files returned, capped at `100`. |
| `existingOnly` | bool | `true` | Exclude recent entries whose path no longer exists. |

Outputs:

| Field | Type | Notes |
| --- | --- | --- |
| `returnedFileCount` | int | Number of returned files. |
| `files[]` | array | `navisworksVersion`, `registryVersion`, `slot`, `displayName`, `path`, `lastOpenedUtc`, `lastOpenedLocal`, `exists`. |
| `warnings[]` | string[] | Non-fatal registry/version warnings. |

### `open_latest_navisworks_file`

Convenience startup tool for "start Navisworks and open the last file".

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `navisworksVersion` | string | `""` | Optional version scope; empty opens the globally latest existing recent file. |
| `waitForHost` | bool | `true` | Wait for the NavisHelper in-process MCP host discovery record. |
| `waitTimeoutSeconds` | int | `90` | Host wait timeout, capped at `300`. |

Outputs are the same as `start_navisworks`.

### `start_navisworks`

Starts Navisworks Manage blank, with an explicit file, or with the latest recent file.

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `navisworksVersion` | string | `""` | Optional `2024`, `2025`, `2026`, or `2027`; empty means latest installed version unless opening a recent file. |
| `filePath` | string | `""` | Explicit `.nwd/.nwf/.nwc` path. |
| `openLatestRecentFile` | bool | `false` | When `filePath` is empty, open the latest existing recent file. |
| `waitForHost` | bool | `true` | Wait for MCP host discovery. |
| `waitTimeoutSeconds` | int | `90` | Host wait timeout, capped at `300`. |
| `launchMode` | string | `"direct"` | `direct` preserves process launch and handoff behavior; explicit `desktop` uses the interactive Windows shell with no fallback. |

Outputs:

| Field | Type | Notes |
| --- | --- | --- |
| `started`, `processCreated`, `processExited`, `exitCode`, `processId` | scalar | Process result. `started=false` when an early exit is confirmed; `processCreated` remains true to show that `Process.Start` succeeded. |
| `navisworksVersion`, `roamerPath`, `filePath` | scalar | Selected executable and file. |
| `openedRecentFile`, `recentFile` | scalar/object | Present when the file came from Recent File List. |
| `cloudStubDetected` | bool or null | True if the resolved local path had Windows `RecallOnDataAccess` before launch or attachment. Missing or null means unknown or no file. The probe only reads attributes. No automatic download or timeout extension is requested. |
| `waitedForHost`, `hostReady`, `host` | scalar/object | `host.instanceId` should be used for follow-up tools when multiple hosts may exist. |
| `outcome`, `failureReason` | scalar | `host_ready`, `process_exited`, `host_timeout`, `process_created`, or `attached_to_existing_host`. `process_created` is the immediate snapshot used when `waitForHost=false`; it does not claim later host readiness. `attached_to_existing_host` means no process was started -- see *Attaching* below. |
| `startupElapsedMs`, `elapsedMs`, `elapsedHuman`, `message`, `warnings[]` | scalar/array | `startupElapsedMs` covers process creation and monitoring; legacy `elapsedMs` also includes request preparation such as version/file resolution. |

#### Explicit desktop launch

`start_navisworks(launchMode="desktop")` requires an explicit, fully qualified existing
`.nwd/.nwf/.nwc` file and `waitForHost=true`. Recent-file selection alone is insufficient.
The standard proven-document attach checks run first, restricted to the current Windows
session and selected executable. Otherwise the desktop's `Shell.Application.ShellExecute`
opens the selected Roamer executable with its installation directory as working directory
and exactly one quoted file argument. Quotes and control characters in that argument are rejected.

The shell must exist in the server's session. The bounded launch wait binds only one new
matching Roamer PID, executable, session and start time. Success requires that PID to remain
alive and its `host_status` to prove the full requested document path. No cross-PID handoff
is accepted in desktop mode. Missing shell, cancellation, ambiguity or unproven identity
fails closed; there is no automatic switch to direct launch. A timeout may leave Navisworks
running; no process is closed. `processCreated` is true only after a matching PID is bound.
The shell dispatch, PID binding and document checks share `waitTimeoutSeconds` (1–300 seconds),
after the standard attach checks. Live desktop behavior requires L3 validation.

For either launch mode, an observed process exit with `exitCode=2` at 25–35 seconds
(inclusive, measured by `startupElapsedMs`) adds a warning to check Autodesk licensing
agent logs for a possible timeout. This timing and exit code do not prove a licensing failure.

#### Attaching instead of starting a second process

**A request naming a file that a ready host of the requested version is proven to have
open attaches to that host and starts nothing.** The response carries
`processCreated: false`, `outcome: attached_to_existing_host`, `processId` set to that
host's pid, and the host itself. Measured live on `6501.5.nwd`, Navisworks 2027:
**123 ms** against roughly 15 500 ms for a launch.

*Proven* is load-bearing. Discovery reports a document **title**, which is a file name,
so `C:\A\model.nwd` and `D:\B\model.nwd` are indistinguishable in the host list.
A name match is therefore only a candidate: the server confirms it with `host_status`
on that instance and compares the full `documentFileName`, and **launches instead when
the path cannot be confirmed**, saying so in a warning. Attaching on a name alone would
report success without opening the requested file, and the next write tool would act on
a different model. That one extra round trip is the difference between 42 ms and 123 ms
and it is worth paying.

**Every** name-matching host of the requested version is a candidate, not only the most
recently started one; newest first is the order they are checked in, and the first whose
path is confirmed is attached to. With `D:\A\model.nwd` open in an older host and
`D:\B\model.nwd` in a newer one, checking only the newest fails its path proof and
starts a third process while the requested file is already open. Each further candidate
costs another `host_status` round trip of the same order as the first, against the
roughly 15 500 ms of the launch it avoids.

This exists because the alternative was a broken session. Observed live on
2026-09-20: `start_navisworks` produced a ready 2027 host, `open_latest_navisworks_file`
produced a **second** process, and every following tool call failed with
`multiple_hosts_detected` until one instance was closed.

Three cases still start a process, deliberately:

- **A different version.** No host of the requested version can serve the request.
- **A host that is running but has not registered yet.** Discovery is the readiness
  record, so an unregistered instance is invisible and cannot be attached to.
- **A request naming a file no running host has open** — including
  `start_navisworks` with no file at all, because "start Navisworks" is not "give me
  whatever is running". **There is no command that opens a document in a running
  instance**, so this cannot be satisfied by attaching. Making it possible means
  adding that capability, not changing this decision.

That last case is the reported sequence, and it still ends with two hosts. What
changed is that the response now says so, in a warning naming
`multiple_hosts_detected`, `list_navisworks_hosts` and `close_navisworks` — rather than
leaving the caller to discover it on its next call as an error about a situation this
call created.

That warning is derived from the host count **after** the launch, not predicted from the
count before it. `Roamer.exe` can hand a file off into an instance that is already
running, in which case the launch adds no host, and a prediction would have told the
caller to close an instance that does not exist.

A separate warning fires when the discovered host runs in a different process than
the one that was started — `processId 42284` with `host.pid 57488` was observed. That
can be legitimate: `Roamer.exe` hands the file to an instance that is already running,
no new host registers, and the proven candidate is that pre-existing host. The mismatch
is stated instead of left to be noticed, because every later tool addresses the host.

Measured live on 2026-09-21 with `D:\nh-l3-a\6501.5.nwd`, `D:\nh-l3-b\6501.5.nwd` and
`D:\nh-l3-c\6501.5.nwd`: a request for the C path returned `outcome: host_ready` in
**140 ms** naming the host that held B, while the process it had just started was still
loading C and registered its own host seconds later. That is the defect the rule below
exists for — a document title is a file name, and three models can share one.

**Only one thing is answered without a round trip: a host registered under the pid this
launch started.** That is an identity rather than a name. Everything else — a host that
appeared since the launch, a host that was already running — is a *candidate*, and is
accepted only once `host_status` confirms its full document path against the requested
one, exactly as on the attach path before a launch.

That applies to newly appeared hosts too, and it has to. An instance somebody opens
while this launch is still loading can carry the same file name from a different
directory, and accepting it on that name is the same defect as accepting a pre-existing
one.

Nothing narrows the candidates by name beyond the title match. An earlier version
offered only hosts that had *acquired* the expected title since the launch, as a way to
spend fewer round trips, and that filter threw away the case this path exists for: when
Roamer hands `D:\C\model.nwd` to an instance already showing `D:\B\model.nwd` the
document changes and the title does not, so the one host that really took the file
looked ineligible and the launch reported `host_timeout` over a document open on screen.

The second discovery list, read immediately before the process is started, now decides
only **which candidate is asked first** — hosts that appeared since it was taken are the
likelier answer and each probe costs a round trip. Because every candidate is proven by
path anyway, a stale list, or a pid reused between the two reads, costs a round trip
spent in the wrong order and never a wrong host. That is also why the window between
that read and the launch needs no closing, which is just as well: the launch boundary is
only knowable once the process exists.

The deadline is divided among the candidates a poll will actually ask, not among all of
them: a candidate already proven or still inside its refusal interval costs nothing this
time round, and counting it would hand the one host that *is* asked a slice too short to
answer in.

Each candidate is probed at most once every two seconds, under a deadline of five
seconds or an equal share of the time left in the wait, whichever is shorter — never
raised above that share, since a floor that starves the last candidates defeats itself.
A **proof is final while a refusal is not**. Both asymmetries are deliberate:

- A host confirmed to hold the requested path will not stop holding it in a way this
  call should care about. A host that answers with a *different* path may be a stranger
  — or may be part-way through being handed the requested file, since Roamer changes an
  instance's document while its title stays put. Caching that refusal for the whole wait
  would turn the second case into a `host_timeout` over a document that finished loading
  a moment later.
- A candidate that does not answer at all is treated by *why* it failed. A transient
  error costs nothing and says nothing about the document, so nothing is recorded and the
  next poll asks again immediately. A probe that burns its entire deadline is recorded as
  refused, because otherwise the same blocked instance is re-probed every 250 ms and the
  candidates behind it never get a turn. **Any** refusal is throttled only when there
  *are* candidates behind it: with a single candidate the throttle buys nothing and would
  sit out the tail of a short wait — and a sole candidate answering with its previous
  document is exactly a hand-off in progress, whose next answer may be the one the caller
  is waiting for. A proof is always remembered. A refusal is stamped when the probe ends rather than when it began, or a
  five-second probe against a two-second interval would be recorded already expired.
- The per-candidate deadline is separate from the wait's. Sharing one deadline let the
  first candidate that blocked consume the whole startup budget, so the candidates behind
  it were never asked and discovery was never polled again — and a host that did hold the
  file, second in the list, lost to an instance that had simply stopped answering.

The lookup as a whole is additionally bounded by the time left in the wait, so
`waitTimeoutSeconds` keeps meaning what it says now that the lookup can make a round trip
into an instance somebody else is using.

With the default `waitForHost=true`, the server monitors both host discovery and
the child process. A nonzero or unavailable early process exit returns
`process_exited` without waiting for the full host timeout (`exitCode` is
included when available). `host_timeout` means no
NavisHelper host was discoverable at the timeout; the process may still be alive,
or a clean zero-exit launcher may have failed to complete its handoff. Check
`mcp_recent_calls` for safe environment-source facts; the log intentionally
records only the model file name, not its full path. If the process starts but
health reports different MCP server and plugin versions, reinstall both from
the same NavisHelper package before using write tools.

A normal zero-exit launcher handoff to a different Navisworks PID remains
`host_ready`; in that case `processExited=true` and `exitCode=0` describe the
short-lived launcher while `host` identifies the live target process. After a
clean launcher exit, host discovery continues for the remaining requested wait
timeout so delayed handoff registration is not reported as a crash. If no host
appears, the full remaining wait is consumed and the result is `host_timeout`
with `processExited=true` and `exitCode=0`.

### `close_navisworks`

Closes exactly one running Navisworks instance selected through `instanceId`, or
through `navisworksVersion` when exactly one host of that version is running.
The tool defaults to preview and never closes an ambiguous target.

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `mode` | string | `prompt` | `prompt` requests normal Navisworks exit, `save` saves first, `discard` permanently drops unsaved changes. |
| `savePath` | string | `""` | Optional absolute `.nwd`/`.nwf` path for `save`; empty uses the current document path. |
| `overwrite` | bool | `false` | Permit replacement of `savePath`. |
| `apply` | bool | `false` | Preview unless `true`. |
| `confirmClose` | bool | `false` | Required with `apply=true` for every mode. |
| `instanceId` | string | `""` | Recommended exact target from `list_navisworks_hosts`. |
| `navisworksVersion` | string | `""` | Version target allowed only for one matching host. |

The host writes the MCP response before scheduling application exit. In
`prompt` mode a native save dialog can keep Navisworks open. In `save` mode the
host verifies that the document is no longer modified before scheduling exit.
In `discard` mode the document is cleared before exit, so unsaved changes cannot
trigger a save prompt. Application exit is requested through the main-window
`WM_CLOSE` message on every supported Navisworks version; no private Autodesk
exit command is required.

Outputs include `mode`, `apply`, `exitScheduled`, `documentWasModified`,
`documentPath`, `savedPath`, `discardedUnsavedChanges`,
`nativePromptExpected`, and `message`.

### `mcp_task_timer_start` / `mcp_task_timer_finish`

Required cross-tool timer for larger user-visible workflows that span multiple MCP calls. Individual MCP tool calls return automatic `navishelper_timing` in their primary JSON result; use this timer when the agent needs one elapsed time for the whole multi-step workflow.

`mcp_task_timer_start` inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `taskName` | string | `""` | Optional short workflow name, for example `clash report` or `open latest Navisworks file`. |

`mcp_task_timer_start` outputs:

| Field | Type | Notes |
| --- | --- | --- |
| `timerId`, `taskName`, `startedAtUtc`, `message` | scalar | Pass `timerId` to `mcp_task_timer_finish`. |

`mcp_task_timer_finish` inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `timerId` | string | required | ID returned by `mcp_task_timer_start`. |
| `taskName` | string | `""` | Optional final workflow name override. |

`mcp_task_timer_finish` outputs:

| Field | Type | Notes |
| --- | --- | --- |
| `timerId`, `taskName`, `startedAtUtc`, `completedAtUtc` | scalar | Timer identity and timestamps. |
| `elapsedMs`, `elapsedHuman`, `shouldReportToUser`, `userMessage` | scalar | Human/reporting timing fields for the whole multi-tool workflow. If `shouldReportToUser=true`, include `userMessage` in the user-facing answer. |

## `clash_list_tests`

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `limit` | int | `200` | Maximum returned tests. |
| `includeStatusCounts` | bool | `true` | Include per-status result counts. |
| `instanceId` | string | `""` | Optional explicit Navisworks host. |
| `navisworksVersion` | string | `""` | Optional version filter, for example `2027`. |

Outputs:

| Field | Type | Notes |
| --- | --- | --- |
| `totalTestCount` | int | Tests in the Clash Detective tree. |
| `returnedTestCount` | int | Tests returned after `limit`. |
| `truncated` | bool | `true` when not all tests were returned. |
| `tests[]` | array | `testIndex`, `handle`, `testHandle`, `name`, `total`, `new`, `active`, `statusCounts`. |
| `tests[].total` | int | Result count for that test, including when `includeStatusCounts=false`. A missing field is a decoding error. |

## `clash_list_results`

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `testName` | string | `""` | Empty means all tests; exact match is preferred, then contains-match. |
| `limit` | int | `500` | Maximum returned result rows. |
| `statusFilters` | string[] | `[]` | Optional statuses such as `New`, `Active`. Empty means no status filter. |
| `includeAllStatuses` | bool | `false` | Explicitly include all statuses and ignore `statusFilters`; empty `statusFilters` also returns all statuses for backward compatibility. |
| `resultOffset` | int | `0` | Zero-based offset for paging through sorted filtered results. |
| `includeItemNames` | bool | `true` | Include side A/B display names (and paged `item1Root`/`item2Root`, `item1SourceFile`/`item2SourceFile`). |
| `includeItemPaths` | bool | `false` | Include full `item1Path`/`item2Path` (plus root/sourceFile) for returned page rows. |
| `includeAssignedTo` | bool | `true` | Include assignee. |
| `includeComments` | bool | `false` | Include up to 20 newest comments per result, excluding NavisHelper ignore markers. |
| `commentContains` | string | `""` | Optional ordinal case-insensitive literal body search across all nonblank, non-marker result comments before any preview limits. Omit or use the empty string to disable it. Whitespace-only or more than 256 UTF-16 code units is `schema_violation`. Spaces are literal, without trimming. Implies matching previews even with `includeComments=false`. |
| `dedupe` | bool | `false` | Fold repeated rows before sorting and paging; requires `includeItemNames=true`, otherwise `SchemaViolation`. Keeps the first row per test name, ordered side A/B name lists, clash point rounded to 6 decimals, and distance rounded to 3 decimals. |
| `deduplicateByElementPair` | bool | `false` | Keep the first filtered result in traversal order per test and unordered pair of native Item1/Item2 nodes across all points. Missing endpoints stay separate. Mutually exclusive with `dedupe`. |
| `excludePathSubstrings` | string[] | empty | Exclude a row when either primary item path contains any trimmed, case-insensitive literal. Up to 32 non-blank strings of up to 128 characters. Works with paths and names omitted. |
| `instanceId` | string | `""` | Optional explicit Navisworks host. |
| `navisworksVersion` | string | `""` | Optional version filter. |

Outputs:

| Field | Type | Notes |
| --- | --- | --- |
| `requestedTestName` | string | The requested `testName`. |
| `commentContains` | string, optional | Exact applied nonempty filter. MCP rejects missing/different confirmation as `schema_violation`; update the host rather than accepting unfiltered results from an older plugin. |
| `matchedTestCount` | int | Tests matched by the request. |
| `totalResultCount` | int | Results before status filtering. |
| `matchedResultCount` | int | Results after status, ignored and optional comment filtering, before path exclusion and deduplication. |
| `excludedPathCount`, `rawCount` | int | Rows removed by path and rows remaining after path filters, respectively. Their sum equals `matchedResultCount`. |
| `dedupedResultCount` | int | Rows folded by either method. Subtract from `rawCount` for the total available to page. |
| `uniquePairCount`, `unresolvedPairCount` | int | In pair mode, distinct identified pairs and individual rows with missing endpoints. Their sum is the number available to page. |
| `pairRepresentativeRule` | string | `first_in_test_traversal` in pair mode. Sorting and paging occur after filtering and folding. |
| `returnedResultCount` | int | Result rows returned after `limit`. |
| `resultOffset`, `nextResultOffset`, `hasMoreResults` | scalar | Paging state. |
| `truncated` | bool | `true` when more result rows remain after this page. |
| `warnings[]` | string[] | Non-fatal contract/offset warnings. |
| `results[]` | array | Includes `resultHandle`, `groupHandle`, `clashPoint`, `distanceMm`, `groupPath`, `status`, `assignedTo`, short item names, `item1Root`/`item2Root`, `item1SourceFile`/`item2SourceFile`, optional `item1Path`/`item2Path` (when `includeItemPaths=true`), and `ignored`. |
| `results[].resultGuid` | string, optional | Non-empty native `ClashResult.Guid` in hyphenated `D` format, including results inside groups. Omitted when unavailable or `Guid.Empty`; absence means unknown identity. No synthetic identity is supplied. |
| `results[].comments[]` | array | `body`, `author`, `status`, `createdUtc` (ISO 8601 UTC); last 20 visible comments in stored order, restricted to matches during search. Each body is at most 1000 UTF-16 code units. Unfiltered long bodies use up to 999 code units plus `…`; search excerpts retain the full first match, including beyond character 1000. Empty when neither comments nor search are requested. |
| `results[].commentCount` | int | Total nonblank, non-marker comments before matching or preview limits; zero when neither comments nor search are requested. |
| `results[].matchingCommentCount` | int | Total matching visible comments before preview limits; zero without search. |
| `results[].commentsTruncated` | bool | A count or body limit cut the eligible previews; filtering out nonmatches does not itself set this flag. False when neither comments nor search are requested. |

Ignored results are excluded by default. Pass `includeIgnored=true` to include results tagged by `clash_ignore_rules`.

Comment search runs after status/ignored filtering and before path exclusion, deduplication, sorting and paging. It preserves original traversal handles, native identity, paths and `totalResultCount`. Failure to read comments during search returns `command_failed`, never a partial match set. No comments or clash data are modified. Offline tests cover the old Cyrillic match and preview bounds; Autodesk runtime verification (L3) is deferred.

After moving or sorting tests, or grouping/ungrouping results, refresh `clash_list_tests` and re-list `clash_list_results` from `resultOffset=0`, following `nextResultOffset` until `hasMoreResults=false`. Within the same document, match a previously recorded non-empty `resultGuid` to a unique row in the refreshed listing and use that row's current `testHandle` and `resultHandle`. Include all relevant statuses and ignored rows and disable both dedupe options when a complete mapping is needed; filters and dedupe can hide rows. Missing or ambiguous matches remain unresolved. Handles retain their positional meaning; GUIDs are output metadata and are not accepted as command selectors. Identity continuity is not promised across reruns, duplicated results, imports, or documents.

## `clash_list_clusters`

Groups existing Clash Detective results into read-only problem clusters. It does not create viewpoints, screenshots, reports, tests, or Clash Detective groups.

The default `groupMode=hybrid` is association-first: it groups by related object pair and then splits each pair by clash-point distance. This is intended for real project models where clean discipline metadata is missing and the useful statement is "this object is related to these objects".

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `testName` | string | `""` | Empty means all tests; exact match is preferred, then contains-match. |
| `testNames` | string[] | `[]` | Multiple tests; empty with `testName` empty means all tests. |
| `statusFilters` | string[] | `[]` | Empty means default `New,Active` unless `includeAllStatuses=true`. |
| `includeAllStatuses` | bool | `false` | Include all clash statuses. |
| `groupMode` | string | `hybrid` | `hybrid`, `object_pair`, or `spatial`. |
| `clusterDistanceMm` | double | `300` | Maximum point distance for spatial grouping/splitting. |
| `limit` | int | `100` | Maximum clusters returned, capped at 5000. |
| `resultOffset` | int | `0` | Zero-based cluster offset for paging. |
| `previewRowsPerCluster` | int | `5` | Raw clash preview rows per cluster, capped at 50. |
| `maxResults` | int | `500` | Maximum filtered raw results to analyze, capped at 50000. |
| `excludeItemNameContains` | string[] | `[]` | Exclude raw clashes before clustering when either side name/path contains a filter. |
| `instanceId` | string | `""` | Optional explicit Navisworks host. |
| `navisworksVersion` | string | `""` | Optional version filter. |

Outputs:

| Field | Type | Notes |
| --- | --- | --- |
| `matchedTestCount`, `totalResultCount`, `matchedResultCount`, `rawResultCount` | int | Scope and raw row counts after status/exclude/max-result filtering. |
| `clusterCount`, `returnedClusterCount`, `resultOffset`, `nextResultOffset`, `hasMoreClusters` | scalar | Cluster paging. |
| `groupMode`, `clusterDistanceMm`, `previewRowsPerCluster`, `maxResults` | scalar | Effective settings. |
| `weakAssociationCount` | int | Raw rows where one side fell back to coarse source/root or leaf-path resolution. |
| `totalStatusCounts`, `matchedStatusCounts`, `returnedStatusCounts` | object | Status rollups. |
| `clusters[]` | array | `clusterId`, `clashCount`, `weakAssociation`, association keys/display names/levels for sides A/B, source files, centroid, bounding box, status counts, tags, and bounded `previewRows[]`. |
| `warnings[]` | string[] | Non-fatal warnings, including weak association and max-result truncation. |

Association fields are explanatory, not authoritative BIM classification. Treat `associationLevelA/B=source_root`, `leaf_path`, `unknown`, or `mixed` as low-confidence grouping.

`verbosity=compact` is the default and clears long `item1Path`/`item2Path` values from preview rows. Use `verbosity=full` only when full model paths are needed.

## `appearance_profile_apply`

Reads a saved Appearance Profiler profile (.xml/.dat) on the Navisworks host. With
`apply=false` (default), lists its rules without invoking the loader. With `apply=true`,
calls Navisworks' own `AutoAppearanceLoader.Navisworks` add-in. Requires an open document.
The tool never saves the document.

Inputs: required `profilePath` (rooted path, existing file, at most 10 MB), optional
`apply=false`, `instanceId=""`, and `navisworksVersion=""`.

Returns `profilePath`, `apply`, `applied`, `profile`, `rulesTruncated`, `pluginResult`,
`elapsedMs`, `message`, and `warnings`. `profile` contains `name`, `version`, ordered
`rules`, full-profile `setRuleCount` and `hiddenRuleCount`, and parser `warnings`.
Each rule reports `kind` (`property`, `set`, or `unknown`), `category`, `property`,
`condition`, `value`, `setName`, `setPath`, uppercase `colorHex`, numeric `transparency`,
and `forceVisibility`. Fields that do not apply are null. Unknown rule types are
retained and named in warnings. `rulesTruncated=true` means only the first 200 rules
are returned; the native loader still receives the complete file.

`pluginResult` is null for dry-run and the native integer result after invocation.
`applied=true` reports a non-zero loader result, not visual verification; the loader
returns 0 when it did nothing, which leaves `applied=false` and adds a warning. Invalid
paths, oversized files, and invalid profiles produce `SchemaViolation`; loader
exceptions produce `CommandFailed`.

Overrides are permanent. `model_color_scheme reset` does not undo them. Use Navisworks
Reset Appearance, or reopen without saving. Native runtime behavior awaits an agreed L3 window.

## `find_duplicate_geometry`

Read-only geometry duplicate report in the `reports` tool set; requires an open
document. Pass non-blank `matchHandles` or `useSelection=true`, exactly one target
mode. Geometry items contribute themselves; structural items contribute their
geometry-bearing descendants, deduplicated by native item identity. Empty selections
return zero counts. Invalid targets or `mode` return `SchemaViolation`; stale handles
return `StaleMatchReference`. Optional `instanceId` and `navisworksVersion` target the host.

`gridSize=0.01` is clamped to 0.0001–1 in model units (1 cm in a metre model).
The six bounding-box coordinates, rounded to the grid away from zero at midpoints,
and primitive count form the grouping key. This is a geometry heuristic, not a mesh
comparison. `mode=all` keeps groups of at least two items; `within_root` splits by
model root; `across_roots` keeps groups spanning at least two roots. Roots are compared
by node identity, so two roots appended from the same file count as two;
`sameParentAndName` uses ordinal parent path equality on printed parent paths within the same root.
A target nested under another target is not walked twice.

Optional positive `toleranceMm` overrides grid rounding and is echoed in the response.
The plugin converts millimetres to document units and probes neighbouring cells.
Each box joins the first scanned representative with equal primitive count and
all six coordinate differences within tolerance, or starts a new group. Representatives
stay fixed. Two members can differ by up to twice the tolerance. Groups do not chain.
`within_root` maintains separate representatives per root. A dense search exceeding
8 million comparisons fails with a request to narrow the scope. The inclusive test
allows one binary64 relative rounding step at the coordinate scale. The index rejects
nonfinite or out-of-range cell coordinates (`abs(floor(min / tolerance / 2)) >= 10^15`
in document units). Increase the tolerance for an out-of-range index.

`excludeNamePatterns` skips items before grouping if the geometry item's display name
contains any listed literal substring (trimmed, case insensitive, at most 32 non-blank
strings of up to 128 characters each). `scannedItemCount` includes these items and
`excludedItemCount` counts them separately. Names alone cannot identify unnamed insulation.

`excludeSameParentAndName` defaults to false; when true, it leaves out groups with
`sameParentAndName=true` before ordering and the `maxGroups` limit. `excludedGroupCount` counts all such omitted
groups in the scanned scope; it is zero when the option is false.

`maxGroups=50` is clamped to 1–1000 with a page budget of 2000 preview paths.
Use `previewPerGroup=1` or `2` for 1000 groups. Largest groups come first, then
key in ordinal order and first scan index. `offset=0` is a zero-based group offset
(negative values become zero). Follow `nextOffset` while `groupsTruncated` is true.
Each page rescans the same targets. Keep their order, selection, model and options stable.
`previewPerGroup=5` is clamped to 1–20. Returns effective `gridSize`, `mode`,
`scannedItemCount`, `scanTruncated`, `groupCount`, `groupsTruncated`,
`duplicateItemCount`, `groups`, and `warnings`. On `FindDuplicateGeometryResponse`,
`scanTruncated` means the scan stopped at 200000 geometry items or the host deadline (cancel returns `OperationCancelled`);
`totalGroupCount` counts all qualifying groups in the scanned scope after exclusions.
`groupCount` counts returned groups. If `scanTruncated` is true, narrow the scope
before paging because a deadline can change the scanned subset between requests.

Each group has `itemCount`, distinct `rootCount`, `sameParentAndName` (one root, ordinal parent
path equality and case-insensitive name equality), `matchHandle`, and `previewPaths`.
Only the first 25 returned groups receive handles for `select_items`; later handles
are null. Request `maxGroups=25` to receive handles for each group. `duplicateItemCount`
is the sum of returned groups' item counts. Stacked copies are found, `across_roots`
needs two roots, and a group handle selects its copies (checked in L3 on Navisworks
2027 for 2.18).

## `get_item_texture_mapping`

Reads texture mapping through the texture-space internals, one matched item at a
time through the current selection, and restores the saved selection in `finally`.
Read-only; no document transaction or texture/material changes. Requires an open
document; belongs to the `reports` tool set.

Required `matchHandles` contains non-blank handles from `find_items` or other
queries. Missing/empty targets return `SchemaViolation`; stale handles return
`StaleMatchReference` before selection changes. Matched items are deduplicated by
native item identity and are read as-is, without expanding geometry descendants.
Optional `maxItems=20` is clamped to 1–100; `instanceId=""` and
`navisworksVersion=""` target the host.

Returns `itemCount` (all distinct matched items), `readCount` (successful reads),
`truncated`, `selectionRestored`, `items`, and `warnings`. On
`GetItemTextureMappingResponse`, `truncated=true` means only the first `maxItems`
items were attempted. Each item carries `displayName`, `path`, `mapping` (`box`,
`plane`, `cylinder`, `sphere`, `explicit`, or null for an unknown native value),
nullable `hasTextureCoordinates`, `translation`, `scale`, quaternion `rotation`
(`a`, `b`, `c`, `d`), `domainMin`, `domainMax`, `faceDirections`, nullable
`capEnabled` and `capThreshold`, and `error`. Vectors have `x`, `y`, `z`; domains
are read for plane, box and cylinder mappings. Each box face direction contains
`face`, `u`, `v` as signed axes (`+x`, `-x`, `+y`, `-y`, `+z`, `-z`). Cap fields
are read for cylinders. `hasTextureCoordinates` reports availability, not UV
samples. Unavailable fields remain null (or an empty face list); a per-item
exception records `error`, preserves any fields already read and continues.
Selection restoration failure leaves `selectionRestored=false` and adds a warning.
Live behaviour, including the native domain output parameters and selection
restoration, awaits an agreed L3 window.

## `item_appearance`

Reads original and current permanent colour/transparency without changing the document.
Pass non-blank `matchHandles` or `useSelection=true`, exactly one target mode. Empty
selections return zero counts. Invalid target modes return `SchemaViolation`; stale
handles return `StaleMatchReference` before any work is applied.
An item with geometry contributes itself; an item without geometry contributes its
geometry-bearing descendants. Items are deduplicated by native item identity.
Optional `maxItems=50` is clamped to 1–500; `instanceId=""` and `navisworksVersion=""`
target the host. Requires an open document; belongs to the `reports` tool set.

Returns `itemCount`, `overriddenItemCount`, `truncated`, `items`, and `warnings`.
Counts cover every geometry item, including those beyond the returned sample.
`truncated=true` on `ItemAppearanceResponse` means `items` contains only the first
`maxItems` entries. Each entry has `displayName`, `path`, `originalColorHex`,
`originalTransparency`, `currentColorHex`, `currentTransparency`, `colorOverridden`,
and `transparencyOverridden`. Colours are uppercase `#RRGGBB` (null if unavailable);
transparency is a whole percentage, 0–100. Override flags compare colour bytes
case-insensitively and rounded transparency percentages, rather than recording provenance.

## `show_all`

`currentlyHiddenItemCount` and `wouldRevealItemCount` describe the initial search.
Scope summaries and previews also describe that initial search. With `apply=true`, rechecks
newly exposed hidden descendants in at most 8 passes and a cooperative 10-second budget,
also bounded by the host deadline. Stops on cancellation or no revealed identities; an equal
count with different items can still progress. Selection is restored even on failure.
`revealedItemCount` counts distinct items confirmed revealed across all passes, or is null
when verification stops after a mutation. `remainingHiddenCount=0` means verified clear;
positive or unknown (null) remaining counts produce warnings. Dry-run counts remain null.
Native `Search.FindAll` and `SetHidden` cannot be interrupted; cancellation/deadline checks
run between calls. The initial search is also native. Nested behavior awaits curator L3.

## `selection_export_bounding_boxes`

Writes the bounding box of every selected item to a CSV file and answers with a summary of
fixed size (#427): `selected_items_tree` with boxes pages at about 80 KB, so 10 000 boxes
took a dozen pages of context. Belongs to the `reports` tool set; effect `Files`.

Inputs: `outputPath` (required, absolute, `.csv`), `apply=false`, `overwrite=false`,
`maxItems=10000` (clamped to 1–100000), `offset=0`, `instanceId`, `navisworksVersion`.
A blank, relative or non-`.csv` path or a negative offset is refused with `schema_violation`.
The dry-run reads no boxes and writes nothing; it reports the counts and says when the file
already exists. With `apply=true` the file is written through the verified artifact writer
(a temporary file, then a replace), and an existing file without `overwrite=true` is refused.

The file is UTF-8 with a byte order mark (so Excel reads Cyrillic names), CRLF line endings, with the header
`selection_index,name,path,source_file,min_x,min_y,min_z,max_x,max_y,max_z`. `path` is the
printed path `list_item_children` and `find_items` report; coordinates are in document
units (`units` in the answer), invariant culture, round-trip precision. An item without a
box keeps its row with six empty coordinate cells, so the row count equals
`exportedItemCount`; `itemsWithoutBoxCount` counts them.

The answer has `applied`, `outputPath`, `selectedItemCount`, `offset`, `nextOffset`,
`exportedItemCount`, `itemsWithoutBoxCount`, `itemsTruncated`, `deadlineTruncated`,
`fileSizeBytes`, `sha256`, `units` and `message`, and no list, so it stays under 2 KB
whatever the selection size.

## `selection_sets_apply_appearance`

Applies ordered steps to saved selection or search sets as whole sets, including
containers, without expanding to geometry leaves. Required `steps` contains 1–200
objects: `setPath` (path or unique name), optional `colorHex` (exact `#RRGGBB`,
either case), `transparency` (integer 0–100), and `hide` (only true hides; false
does not unhide). Each step needs a colour, transparency, or `hide=true`.
Later steps win on overlapping items for the properties they supply.

Optional `apply=false` previews each set's item count. With `apply=true`, valid,
resolved, non-empty steps run in order in one committed transaction and request a
redraw; permanent overrides can be undone with Ctrl+Z. `reset_appearance` resets
colour/transparency; it does not unhide items. The tool never saves the document.
Invalid steps, missing or ambiguous sets, and folders produce per-step `error`
values and are skipped while other steps continue. A missing/empty or over-limit
step list returns `SchemaViolation` before any change. Apply-time API failures
abort the transaction instead of committing partial changes.

Returns `apply`, `applied`, `appliedStepCount`, `steps`, `message`, and `warnings`.
Each step reports `setPath`, `resolved`, `itemCount`, `colorHex`, `transparency`,
`hide`, and `error`. `appliedStepCount` counts non-empty steps actually applied;
`applied` means that count is positive. Optional `instanceId=""` and
`navisworksVersion=""` target the host. Requires an open document; belongs to
`reports`. Checked in L3 on Navisworks 2027 for 2.18: a later step wins, transparency
is kept and a hide step hides its set. Native undo has not been checked live.

## `custom_properties_set`

Sets custom text properties using the host command from #974. Requires a host and
open document; belongs to `reports`. Declares `Document` effects and is hidden and
refused in read-only mode, including preview calls. Standard `instanceId=""` and
`navisworksVersion=""` route explicitly to an instance or the sole host of a version.

Required `rows` is a list of 1..10000 objects, each with required text `key`, `tab`,
`property`, `value`. Missing fields, null rows/values, non-text fields, unknown row
fields, and blank key/tab/property names are refused before host discovery. Empty
or whitespace-only `value` is valid. No trimming or numeric conversion is performed:
`"001"`, `"1"`, and `" 001 "` remain distinct text. Tabs and properties use exact
display names; one call may address multiple tabs.

Optional `keyCategory=""` and `keyProperty=""` must both be omitted/empty or both
be nonblank exact display names. When supplied, `key` matches the selected property's
text value exactly; otherwise it matches `item.DisplayName` exactly.

`apply=false` previews the proposed changes without writing the document. Review
the host's conflicts and unresolved keys before repeating with `apply=true`. Apply
can fail after a partial write. Check `canApply`, `applied`, `uniqueTargets`,
`createdTabs`, `updatedTabs`, `unchangedTabs`, `attemptedTabs`, `writtenTabs`
and `verifiedTabs`. Inspect `diagnosticCount` and up to 100 `diagnostics` with
`code`, `recordCount` and the first 20 one-based `recordNumbers` each. Resolve
missing or ambiguous keys and conflicting values before applying. After a
partial failure, run preview again to check the current state.

Example: `custom_properties_set(rows=[{"key":"001","tab":"QA","property":"Code","value":"0007"},
{"key":"001","tab":"Review","property":"Comment","value":""}])` previews two tabs.

## `reset_appearance`

**Permanent overrides across the document.** Use `resetAllPermanent=true` only on
an explicit whole-document request. Omit handles, selection and temporary reset.
Preview reports scope without counting geometry. Applying resets permanent colour
and transparency in one transaction. Check `permanentResetApplied` for success.
MCP clash isolation blocks apply. Temporary overrides may still mask original colours.

**Temporary materials across the document.** With `resetAllTemporary=true`, omit
`matchHandles` and leave `useSelection=false`. A nonempty handle list or an active
selection target is rejected. Default `apply=false` previews the scope and warns
about temporary colours and transparency from all sources, including saved viewpoints
and other previews. Active MCP clash isolation adds a warning and blocks apply.
With `apply=true`, the host checks cancellation and the deadline, calls
`Models.ResetAllTemporaryMaterials()` once and requests redraw. The native call
cannot be interrupted. No permanent reset, selection change, viewpoint edit or file save
is requested. Do not assume that undo will restore temporary materials.

`resetAllTemporary` echoes the mode. `temporaryResetApplied` reports completion of
the native call, without verifying visible colours. In this mode `targetItemCount`
and `resetItemCount` are zero because no explicit items are processed.
`itemCount` and `overriddenItemCount` are unknown. No tree scan is performed.
Saved viewpoint behaviour awaits live verification.

**Permanent materials on explicit targets (default).** With `resetAllTemporary=false`,
use the same explicit target modes as `item_appearance` (handles or selection, never both).
Default `apply=false` resolves and deduplicates only those targets: `targetItemCount` is exact,
`itemCount` and `overriddenItemCount` are unknown (null), and `resetItemCount=0`.
It reads no descendants, geometry or materials. Apply retains the existing geometry expansion
and rounded override comparisons, limited to those targets. Cancellation and the host deadline
are checked during resolution, expansion, material reads and immediately before mutation;
stopping preparation changes nothing. Native traversal/property access, `ResetPermanentMaterials`
and transaction calls cannot be interrupted. This bounded preview awaits curator L3.
With `apply=true`, resets permanent materials on every target geometry item, in one
committed transaction (one Navisworks undo step), then requests a redraw. Every item
is reset because `overriddenItemCount` compares values rounded for display and can
miss a sub-percent override; an item without overrides is left as it was. Unlike `model_color_scheme` reset, it does not need a
scheme captured by the current host session. It never saves the document.

Returns `apply`, `targetItemCount`, `itemCount`, `overriddenItemCount`, `resetItemCount`, `message`,
and `warnings`. `resetItemCount` is zero for dry-run and otherwise counts the items
reset (all target geometry items). Optional `instanceId=""` and `navisworksVersion=""` target the
host. Requires an open document; belongs to `reports`. Reset of overridden items was
checked in L3 on Navisworks 2027 for 2.18; native undo has not been checked live.

## `model_color_scheme`

Analyzes naming/property patterns across the full loaded model or the current selection, then applies an explicit ordered classification scheme. The LLM proposes rules; the host executes them deterministically.

Operations:

- `analyze`: read-only inventory of repeated `source_file`, `display_name`, and `property_value` candidates.
- `apply` with `apply=false`: dry-run classification plan.
- `apply` with `apply=true`: applies permanent color/transparency overrides.
- `reset` with `apply=false`: reports whether the current host session can restore the scheme.
- `reset` with `apply=true`: resets touched materials, then restores their captured effective permanent color/transparency in batches.

The apply override loop and each material restore use one committed Navisworks
transaction apiece. The existing automatic restore after an apply failure remains
available; no document save is performed.

**`reset` restores only what `model_color_scheme` itself applied.** It works from a captured
scheme, so `hadActiveScheme: false` means there is nothing for it to undo — and colour
overrides written by **`selection_color_by_property` are not covered by it**. Measured on
2026-09-22: after `selection_color_by_property apply=true` coloured 44 items,
`model_color_scheme operation=reset apply=true` answered `reset: false`,
`hadActiveScheme: false`, and those 44 stayed coloured.

**`clearSelectionAfterApply` defaults to `true`**, so a successful `apply` leaves the
selection empty. That is deliberate — Navisworks selection highlighting would otherwise mask
the colours it just wrote — but it means **any selection-scoped tool called next operates on
nothing**. The measurement window walked into this: `selection_color_by_property` timed at
11–25 ms immediately after, which was the cost of an empty selection rather than of the
tool.

Rule semantics:

- Rules are ordered and use first-match-wins priority.
- `matchAll=true` creates an unconditional rule. Use it as the final catch-all or as the only rule to color the whole current selection one fixed color.
- Values inside one matcher list are OR.
- Populated matcher dimensions are AND.
- `categoryContains`, `propertyContains`, and `propertyValueContains` must match the same property.
- Every rule requires `colorHex` and either `matchAll=true` or at least one matcher.

Safety:

- `apply=true` is rejected when traversal is truncated; increase `maxItems` first.
- `maxItems` defaults to 100000 and is capped at 2000000; prefer `scope=selection` for very large federated models.
- `workBudgetSeconds` defaults to 40 and is capped at 45. Large analysis/classification stops inside the host before the 60-second MCP timeout and reports `analysisTruncated` or `classificationTruncated` plus `unprocessedItemCount`.
- `verbosity=compact` is the default: candidate sample paths are omitted and long candidate text is bounded. Use `full` only for diagnostics.
- More than 25000 matched items requires `confirmLargeApply=true`.
- Property facts are read from each geometry leaf and its ancestors. A property-truncated dry-run cannot be applied.
- `includeContainers=true` is analysis-only because container material overrides propagate to descendants.
- Reset state is runtime-only and document-bound. It is discarded when the document changes.
- Applying a replacement scheme first restores the previous active scheme.
- A stale session is cleared without touching a newly opened document.
- `clearSelectionAfterApply=true` is the default because Navisworks selection highlighting can mask permanent material colors. The cleared selection is captured and restored by reset when the user has not selected something else.
- Apply verifies up to 100 affected items through both `PermanentColor` and `ActiveColor`, returning `colorVerificationSampleCount`, `permanentColorMatchCount`, and `activeColorMatchCount`. Colors are compared at the 8-bit precision of `colorHex`. A mismatch warning names how many samples differ and the first requested and read color. Read-error details identify the failing stage and exception type; these details are a single line capped at 200 characters. If none of the collected samples can be read, a warning makes the missing verification explicit.
- `sourceFileContains` prefers the inherited Navisworks `Source File` / `Файл источника` property and falls back to the model API path.
- Analysis reserves preview space for every available candidate kind so frequent property values do not hide `source_file` and `display_name`.

Example plan:

```json
{
  "operation": "apply",
  "scope": "model",
  "apply": false,
  "maxItems": 100000,
  "rules": [
    {
      "name": "Electrical",
      "colorHex": "#FFD84D",
      "sourceFileContains": ["ЭОМ", "electrical"],
      "propertyValueContains": ["электрика", "power"]
    },
    {
      "name": "HVAC",
      "colorHex": "#55BDEB",
      "propertyContains": ["Система", "System"],
      "propertyValueContains": ["ОВ", "HVAC"]
    }
  ]
}
```

Review `ruleResults`, `matchedItemCount`, `unclassifiedItemCount`, and `itemsTruncated` before repeating the same request with `apply=true`.

## `selection_color_by_property`

Colors the **current selection** by property value. Each scanned item is grouped by its
first matching property value, and each group gets a fixed color from a 24-entry palette
assigned in case-insensitive value order, then a color hashed from the value itself
(`NavisHelper/Agent/Services/DocumentCommandService.Color.cs:14-40`, `:99-115`, `:223-243`).
It does not accept explicit colors. For exact color mappings, source-file/name fragments, a
one-color selection, and runtime reset, use `model_color_scheme` instead — that is this
tool's own MCP description (`NavisHelper.McpServer/Tools/NavisworksSelectionReportTools.cs:97`).

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `apply` | bool | `false` | Dry-run unless `true`; `true` writes permanent color (and optional transparency) overrides. |
| `itemLimit` | int | `100` | Maximum selected items to inspect; same clamp range as the selection report tools (maximum 10000). |
| `groupLimit` | int | `1000` | Maximum unique property-value groups allowed/returned; clamped to 1–50000. `apply=true` fails when distinct groups exceed it. |
| `transparency` | float | none | Optional permanent transparency override, clamped to 0.0–1.0; omit to keep transparency unchanged. |
| `includeEmptyValues` | bool | `false` | Count empty property values as their own group instead of skipping them. |
| `categoryFilters` | string[] | `[]` | Category display/internal name filters; contains-match, case-insensitive. At least one of `categoryFilters` or `propertyFilters` is required. |
| `propertyFilters` | string[] | `[]` | Property display/internal name filters; contains-match, case-insensitive. |
| `instanceId` | string | `""` | Optional explicit Navisworks host instance_id from list_navisworks_hosts. |
| `navisworksVersion` | string | `""` | Optional Navisworks version, for example 2027. Use only when exactly one host of that version is running. |

Outputs (`NavisHelper.Contracts/SelectionReportContracts.cs:113-140`):

| Field | Type | Notes |
| --- | --- | --- |
| `applied` | bool | Mirrors `apply`; `false` means dry-run. |
| `selectedItemCount` | int | Items in the current selection. |
| `scannedItemCount` | int | Items actually inspected: the selection capped by `itemLimit`. |
| `matchedItemCount` | int | Scanned items whose first matching category/property produced a value. |
| `coloredItemCount` | int | Items recolored; `0` unless `apply=true`. |
| `distinctValueCount` | int | Distinct matched values across the scanned items. |
| `returnedGroupCount` | int | Groups returned in `groups`, capped by `groupLimit`. |
| `itemsTruncated` | bool | The selection exceeded `itemLimit`: counts and colors cover a sample, not the selection. |
| `groupsTruncated` | bool | Distinct groups exceeded `groupLimit`; with `apply=true` the call fails instead of truncating. |
| `message` | string | Dry-run reminder or applied confirmation. |
| `groups` | array | One row per returned group. |

Each `groups` row carries `value`, `count`, `colorHex`, `r`, `g`, `b`, `category`,
`property`, `sampleItemPath`, `sampleItemName`. `colorHex` is `#RRGGBB` built from
`r`/`g`/`b`; `category` and `property` are the display names of the first match that
created the group; the sample fields point at one item of that group.

Refusals:

- Called with neither `categoryFilters` nor `propertyFilters`: fails with
  `command_failed: At least one category or property filter is required.` followed by a newline
  and `Parameter name: request` — that full text is what the client receives, because the throw
  is `ArgumentException(message, nameof(request))` (`DocumentCommandService.Color.cs:55`); the
  plugin targets .NET Framework 4.8.1 in every configuration (`NavisHelper/NavisHelper.csproj:11`),
  where `ArgumentException.Message` is the sentence, a newline, then the parameter-name suffix,
  and the transport forwards `ex.Message` unchanged. Callers should rely on the `command_failed`
  code and the message's first line, not on the full text. The `command_failed` code is read from
  the agent host's fallback handler for non-`AgentCommandException` failures
  (`NavisHelper/Agent/Host/AgentHostService.Transport.cs:196-200`) and is not verified
  against a running host.
- `apply=true` with distinct groups over `groupLimit`: fails with
  `command_failed: Distinct group count exceeds group_limit. Increase group_limit to apply
  all groups.` (`DocumentCommandService.Color.cs:104-105`); same code mapping, likewise
  not verified at runtime.
- No active document: `no_active_document` — the command is registered with a document
  requirement (`NavisHelper/Agent/Host/AgentHostService.CommandRouter.cs:97-101`) enforced
  by `EnsureDocument` (`NavisHelper/Agent/Host/AgentHostService.Dispatch.cs:410-414`).
- An empty selection is not a refusal: counts return as zero with the normal `message`
  (`DocumentCommandService.Color.cs:58-68`, `:146`); there is no `no_selection` guard on
  this path.

**No undo of its own — by design.** The overrides are permanent, and `model_color_scheme`
`reset` does not cover them: reset restores only what `model_color_scheme` itself applied,
so after this tool's `apply=true` there is nothing for it to undo (the measurement showing
that is in the `model_color_scheme` section above). This tool therefore has **no undo
through the MCP surface**. The only way back after `apply=true` is to close the document without saving —
`close_navisworks` with `mode=discard` — which is what the measurement window used as its
stated restore. Anyone applying it to a document they intend to keep should know that
before the call, not after.

Measured behaviours:

- **`itemLimit` defaults to 100, and it is a sample rather than the selection.** Measured
  against the same 5376-item selection: 151 ms and 44 groups at the default, 648 ms and 654
  groups at `itemLimit=5000`. The response says so in `itemsTruncated: true`, but a caller
  reading `selectedItemCount: 5376` beside `coloredItemCount: 44` without raising the limit
  is reading a partial answer that looks complete.
- **A category or property filter matching nothing returns quickly and honestly.**
  `categoryFilters: ["Item"]` on this model answered `matchedItemCount: 0` with
  `status: "ok"` in 455 ms, because its RVM branch keeps properties under Cyrillic category
  names and an `AVEVA` category. That is the correct answer and a useless timing; check
  `matchedItemCount` before believing a number.

This tool reads the selection at call time; `model_color_scheme` clears that selection by
default after its own `apply=true` — see that section before timing or chaining
selection-scoped calls after one.

## Clash workflow mutations

- **Result and group handles are positions.** `clash-result:T:N` is the result's position in test T's flattened tree and `clash-group:T:N` the group's position among the test's groups. Any grouping change renumbers them: an applied `clash_group_custom` inserts its group at the top and moves its results to positions 1..k; `clash_ungroup` leaves results where the group was. Handles from one `clash_list_results` listing are therefore valid only until the next grouping change in that test. To run several groupings from one listing, select results by name (`resultNames`, the `name` field of `clash_list_results`), or list again after each call. Names are matched exactly, ignoring case and surrounding spaces; a name held by more than one result in the test is rejected, never resolved to the first.
- In `clash_group_custom` batches, `testName` is an exact test name or a part of only one test name; several matches fail that group and list the candidates, and tests with the same name need `testHandle`.
- `clash_group_custom` takes `resultHandles`, `resultNames`, or both, and validates all of them against one `testHandle` before creating/rebuilding a group. Unresolved selectors are returned in `missingResultHandles`, `missingResultNames` and `ambiguousResultNames` and nothing is changed. An applied call adds a warning that the test's handles have changed.
- Alternatively, `propertyPair={categoryA,propertyA,categoryB,propertyB}` selects exact display names independently on the actual result Item1 (A) and Item2 (B), without ancestor fallback or side swapping. All four fields and one `testHandle` are required; `groups`, `groupName`, `resultHandles`, and `resultNames` are mutually exclusive with this mode.
- Property-pair preview is read-only and returns `planSha256`, complete `propertyValueCounts` (`source`, `excludedAmbiguous`, and `A:`/`B:` state counts), and at most 200 `propertyPairSamples` with persistent `resultGuid`, current positional `resultHandle`, and tagged `a`/`b` values: `missing`, `empty`, `ambiguous`, or `value:<literal>`. Duplicate category/property display fields are ambiguous even if their values agree. Ambiguous rows are explicitly excluded; every other result is grouped once, retaining the known side when its partner is missing/empty. Samples are bounded; counts cover the entire test.
- Pair labels have deterministic unique ordinals and bounded value text, keeping ordinal-distinct pairs separate under case/space-normalized name matching. Existing batch limits, overwrite behavior, and bounded `groupResults` still apply. Apply requires the explicitly user-approved preview's `expectedPlanSha256`; the host regenerates the hash from test/result GUIDs, current handles, side values, selectors, overwrite choice, existing group identities/names/membership, and generated labels. Missing identities or a stale/missing hash fail before writes. Any destination conflict blocks the entire property-pair apply; membership and source inventory are read back before transaction commit. No result status/metadata edits or test runs are performed. SDK behavior still requires agreed L3 verification.
- `clash_ungroup` accepts explicit `groupHandles` or `groupNamePrefix`; both tools are dry-run by default.
- `clash_group_rename` renames groups without moving anything; see [its section](#clash_group_rename).
- `clash_set_status` supports `results`, `group`, and `test` scopes. `scope=results` takes `resultHandles`, `resultNames`, or both; an unresolved name fails the call. Group/test scopes always update individual child results. `excludeResultNames` (any scope) leaves results with those names unchanged; an excluded name that matches nothing in scope fails the call, and `excludedResultCount` reports how many were left out before the large-change count. More than 500 results requires `confirmLargeStatusChange=true` for apply.
- Optional `bep` reviews complete, non-overlapping `groupHandles` in one explicit `testHandle`, with `scope=group`, no `testHandles` or exclusions. Existing behavior is unchanged when omitted. `bep.toleranceMm` is required and must match the actual SDK test tolerance converted from document units (absolute comparison tolerance 1e-7 mm); there is no universal BEP tolerance.
- `bep.rules` entries require unique case-sensitive `id`, nonblank traceable `reason`, exact case-sensitive `item1Name` and `item2Name`, and canonical `status`. Side order matters. Only single-item sides with direct names are supported; no ancestor, substring, translated-label or inferred approvals. Rules describe supplied criteria, not independently verified BEP compliance.
- `bepEvidence` returns stable result-handle order, group handle, exact names, pre-change status, snapshot fingerprint, matched `ruleIds`, reason and `resolution`. `bepCounts` counts results by resolution: `matched`, `unmatched`, `conflict`, `status_conflict`, `mixed`. A group is eligible only when every member matches exactly one identical rule whose status equals the requested status. Missing rules, overlaps, unmatched members and mixed rules remain unresolved; empty groups change nothing.
- `bep.authorizedRuleIds` explicitly selects eligible rules; an empty set authorizes nothing. `affectedResultCount` and status transitions count only authorized eligible results. Preview first with that exact authorization set, then apply with `bep.previewToken` equal to `bepPreviewToken`. The token binds the document/test snapshot, tolerance, group selection, result identities/membership/names/status/metadata, rule IDs/criteria/status/reasons, assignee, comment and authorization set. Any change requires another preview; it is a freshness check, not an approval credential.
- Apply retains status validation, dry-run defaults and the >500 confirmation guard. Each changed result gets `[BEP <rule ID>] <reason>` plus any supplied comment. BEP apply checks actual result statuses before committing the existing transaction; mismatch aborts it. Runtime behavior, comments and restoration require curator L3 verification.
- `clash_group_by_proximity` writes the same spatial/hybrid/object-pair clusters that `clash_list_clusters` previews. More than 1000 analyzed results requires `confirmLargeGrouping=true`. All tests are written in one transaction: a failed group rolls the call back.
- Both `clash_group_by_proximity` and `clash_group_by_rules` never reuse the name of an existing group when any of its results is not placed by the plan. That group keeps its name and those results; only its planned results move: `{index}` moves on to the next free number, and a template without `{index}` gets ` (2)`, ` (3)`. A group whose results are all in the plan gives its name up: a planned group that gets the same name rebuilds it. `ungroupExistingFirst=true` (proximity only) is the explicit exception: it first dissolves every group whose name starts with `groupNamePrefix`, planned or not, or without a prefix every group that has a planned name.
- `clash_group_by_rules` groups clashes in a single Navisworks transaction using tiered distance (`alwaysMergeDistanceMm`, default `300`, and `sharedElementMergeDistanceMm`, default `400`), same-pair / compact-element rules (with `stripElementNameSuffixes` defaulting to `[" ИЗОЛ"]`), template naming (`{index:0000}_{testName}`), configurable sorting (`depth_desc` default), and ordered name-mask `statusRules` (`Approved` + comment/assignee). Defaults to dry-run.
- A test rerun keeps the status Navisworks assigns. Only `Reviewed` and `Approved` return over a native `New` or `Active`, and `Active` over `New`; a native `Resolved` always stays, also under an ignore rule. An ignored clash that comes back as `New` is approved by its rule again, without a second comment. Assignee, comments and the top-level group of matched results are kept, and a comment Navisworks adds during the run follows the kept ones; a result that had no group stays where Navisworks puts it; a result already in its group is not moved, and a lost subgroup or unnamed group is not rebuilt.
- `clash_ignore_rules` supports `action=list|add|remove|reset`, persists its JSON payload inside the Navisworks document under `__NavisHelper_Data/Clash Ignore Rules`, approves matches with a reason comment, and re-applies after test runs. Use `action=reset` (`apply=true`, dry-run by default) to clear or recover a corrupt ignore-rule store without reverting previously Approved results.
- `clash_export_points` writes `.csv` or `.xlsx`; XLSX includes collision rows, a level summary, and a grid-by-level matrix.
  Both formats stage in the destination directory and replace an existing file only after serialization and flush succeed.
  Serialization failures preserve the previous file and clean up the staged file; XLSX rejects invalid XML characters before replacement.
  CSV remains streamed UTF-8 with BOM; columns, escaping, source item paths, and live result-handle semantics are unchanged.

## `clash_zones_export`

Builds clash zones from the open document's Clash Detective results. Reads results only;
never changes or saves the document. Host command: `clash_zones_export`; effect: `Files`.

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `testNames`, `testHandles` | string arrays | empty | Same test resolution as clash reporting; no scope selects all tests. Handles come from `clash_list_tests`. |
| `statuses` | string array | New, Active, Reviewed | Case-insensitive status filter applied by the run planner. |
| `mode` | string | `zones` | `zones` clusters by association pair and proximity; `points` draws one sphere per clash. |
| `epsMm` | number | 300 | Clustering distance in millimetres. |
| `maxZoneRadiusMm` | number | 3000 | Maximum enclosing zone radius before padding. |
| `minRadiusMm` | number | 150 | Minimum displayed zone radius. |
| `padMm` | number | 100 | Display padding; finite and non-negative. Other distances must be finite and positive. |
| `pointRadiusMm` | number | 50 | Sphere radius in points mode. |
| `includeIgnored` | bool | false | Include results marked by ignore rules. |
| `maxResults` | int | 50000 | Raw results cap; non-positive uses the default, larger values clamp to 50000. |
| `outputDirectory` | string | beside document | Parent of the run folder; default `<document directory>/clash_zones`. Required without a document path. |
| `runId` | string | local `yyyyMMdd-HHmmss` | Trimmed, 1-64 ASCII letters, digits, underscores or hyphens. |
| `previousRunPath` | string | empty | Previous run folder or JSON record path. Missing or invalid records fail with `schema_violation`. |
| `allowParameterMismatch` | bool | false | Permit differing run parameters with a warning. |
| `apply` | bool | false | Preview only by default. True writes the run folder; an existing `zones.json` is refused. |
| `instanceId`, `navisworksVersion` | string | empty | Optional host targeting. |

The run folder contains UTF-8 `zones.json`, `zones.xlsx`, and ASCII `zones.ifc`
with semi-transparent spheres in millimetres. A previous run adds
`clash_zones_compare_<previousRunId>_<runId>.xlsx` and tracks new, persisting,
moved and disappeared zones. No markers are appended to the document.

In `zones.xlsx`, join `WorkPlan.rank` to `Clashes.workRank` within a run. Each work
item covers one zone and one recorded assignee. Only New, Active and Reviewed
results enter the plan. `Patterns` suggests checks for a shared item observed
with at least three different peers across at least three zones. Verify the
geometry before acting. IDs may be local to the source file.

The comparison workbook adds `Coverage`. Check for changed test GUIDs, selection,
filters, missing points and truncation before interpreting changes. Older
`zones.json` files without `Coverage` provide names only. A missing name can be
a rename. A disappeared zone never establishes resolution.

`ClashZoneExportResponse` includes `runId`, `previousRunId`, `runDirectory`, `mode`,
`applied`, `matchedTestCount`, `rawClashCount`, `drawnClashCount`, `excludedByStatusCount`,
`zoneCount`, `disappearedCount`, `weakAssociationCount`, `stateCounts`, `largestZones`
(ten largest by radius, then ordinal zone ID), full written or would-be `files`,
`warnings` and `message`. `resultsTruncated=true` means the input exceeded `maxResults`;
the exported record and all summaries describe only the collected prefix. Results
without a clash point are skipped with one count warning.

## `clash_zones_markers`

Changes only the loaded `zones.ifc` marker models in the open document. Host command:
`clash_zones_markers`; effect: `Document`. Never saves the document.

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `operation` | string | required | Trimmed, case-insensitive `append`, `replace`, `remove` or `style`. |
| `markerPath` | string | empty | Full or relative `zones.ifc` path, or a run folder resolved to `zones.ifc`. Required for append/replace; omitted for remove/style targets every marker model. |
| `transparency` | number | null | Required for style; finite, from 0 (opaque) to 1 (transparent). |
| `apply` | bool | false | Preview by default. True changes the marker models. |
| `instanceId`, `navisworksVersion` | string | empty | Optional host targeting. |

Marker identity uses either `FileName` or `SourceFileName`, case-insensitively.
Append refuses an already loaded path and directs the caller to replace. Replace
removes every marker model before appending the new file. Remove/style select the
given run, or all markers without a path. Removal runs in descending model-index
order and always preserves index 0 with a warning. Append/replace require an
existing file named `zones.ifc`, including in dry-run. Invalid inputs return
`schema_violation`; runtime failures return `command_failed` and can leave partial
unsaved changes.

`ClashZoneMarkersResponse` includes `operation`, `markerFilePath`, `applied`, the
pre-operation `loadedMarkerModels`, `removedFiles`, `appended`, `appendedModelIndex`
(-1 when no model was appended), `styledModelCount`, `warnings` and `message`.
In dry-run, `removedFiles` and `styledModelCount` describe planned changes;
`applied` and `appended` remain false. With apply, they describe completed changes.

## `clash_group_rename`

Renames ClashResultGroup folders of one test. Only the display name changes: no result is moved and no status is touched. Dry-run is the default.

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `testHandle` | string | required | Test handle from `clash_list_tests`. |
| `groupHandle` | string | `""` | Single mode: `clash-group:T:N` from `clash_list_results` or a grouping tool. |
| `groupName` | string | `""` | Single mode: the group's exact current name in the test, used when `groupHandle` is empty. With `groupHandle` it is a check: a handle that now points at a differently named group is rejected. |
| `newName` | string | `""` | Single mode: the new name. |
| `renames` | array | `[]` | Batch mode instead of the three fields above: `{groupHandle or groupName, newName}` items. |
| `apply` | bool | `false` | `true` renames. |

Validation is all-or-nothing; apply renames only when every item is `planned` or `unchanged`. Item statuses:

| Status | Meaning |
| --- | --- |
| `planned` / `renamed` | Will be / was renamed. |
| `unchanged` | `newName` equals the current name; skipped, does not block the batch. |
| `not_found` | No group with that handle or name. |
| `ambiguous` | Several groups (in any folder) carry that name; use `groupHandle`. |
| `invalid` | Missing selector or `newName`, or `groupHandle` and `groupName` disagree. |
| `duplicate_target` | The batch renames the same group twice. |
| `name_conflict` | After the batch, two groups in the same folder would share a name (case ignored). Swapping two names inside one batch is allowed. |

Renaming moves nothing, so the group handles of one listing stay valid for the whole batch and after it. The response carries `requestedRenameCount`, `plannedRenameCount`, `unchangedCount`, `renamedCount` and per-item `groupHandle`, `groupPath`, `oldName`, `newName`, `resultCount`, `status`, `errorMessage`.

## `clash_group_results`

Creates real Clash Detective `ClashResultGroup` folders from existing clash results by formula. This mutates the Navisworks document only when `apply=true`; the default is a dry-run plan.

Typical request for the current workflow: group a specific test by the owner/parent of clashing side B with `groupBySide=B` and `ancestorLevelsUp=1`.

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `apply` | bool | `false` | Dry-run unless `true`. |
| `testName` | string | `""` | Required unless `testNames` or `testHandles` is provided; exact match is preferred, then contains-match. |
| `testNames` | string[] | `[]` | Explicit tests to group. |
| `testHandles` | string[] | `[]` | Handles from `clash_list_tests`, for example `clash-test:3`. |
| `statusFilters` | string[] | `[]` | Empty means default `New,Active` unless `includeAllStatuses=true`. |
| `includeAllStatuses` | bool | `false` | Include all clash statuses. |
| `groupBySide` | string | `B` | `A` or `B`; chooses which clash side drives the grouping formula. |
| `groupBy` | string | `ancestor` | `ancestor`, `root`, or `source_file`. `root` resolves the appended model directly and does not depend on tree depth. |
| `ancestorLevelsUp` | int | `1` | Number of model-tree parent levels to climb from the clashing side item. `0` groups by the exact clashing item, often an unnamed geometry node such as a facet group. |
| `groupNameMode` | string | `owner_name` | `owner_name` or `owner_path` (the full owner path as the name). With `groupBy=ancestor` each owner item gets its own group in both modes. In `owner_name` mode, distinct owners that share a name are told apart by the shortest tail of their parent path, for example `Facet Group (STWALL 1)`; names still equal in either mode get an ordinal ` (2)`. A warning counts the renamed groups. |
| `groupNamePrefix` | string | `""` | Optional prefix for generated group names. |
| `includeNavisHelperSideTag` | bool | `true` | Appends ` [NH:A]` or ` [NH:B]` so the NavisHelper UI can detect the grouping side. |
| `overwriteExisting` | bool | `false` | Existing group-name conflicts are skipped unless this is `true`; with `true`, matching groups are rebuilt to the new target result set. |
| `ungroupExistingFirst` | bool | `false` | Before applying, removes existing NavisHelper groups for the selected side and optional prefix, moving their children back to the test. Use carefully. |
| `minGroupSize` | int | `2` | Groups with fewer matching raw results are skipped. |
| `maxResults` | int | `500` | Maximum filtered raw results to analyze, capped at 50000. |
| `previewRowsPerGroup` | int | `5` | Bounded raw clash preview rows per planned group, capped at 50. |
| `groupOffset`, `groupLimit` | int | `0`, `500` | Stable pagination over planned groups; limit is capped at 5000. |
| `aggregateOnly` | bool | `false` | Clears preview rows and returns compact group aggregates. |
| `confirmLargeGrouping` | bool | `false` | Required for `apply=true` when the analyzed scope exceeds 1000 results. |
| `excludeItemNameContains` | string[] | `[]` | Exclude clashes before grouping when either side name/path contains a filter. |
| `instanceId` | string | `""` | Optional explicit Navisworks host. |
| `navisworksVersion` | string | `""` | Optional version filter. |

Outputs:

| Field | Type | Notes |
| --- | --- | --- |
| `applied`, `message` | scalar | Whether the document was mutated and summary text. |
| `matchedTestCount`, `totalResultCount`, `matchedResultCount`, `analyzedResultCount`, `resultsTruncated`, `maxResults` | scalar | Scope and truncation counts. |
| `groupBySide`, `ancestorLevelsUp`, `groupNameMode`, `groupNamePrefix`, `includeNavisHelperSideTag`, `overwriteExisting`, `ungroupExistingFirst`, `minGroupSize` | scalar | Effective formula/settings. |
| `plannedGroupCount`, `returnedGroupCount`, `groupsTruncated`, `nextGroupOffset` | scalar | Honest group-array pagination. Never infer completeness from `resultsTruncated`. |
| `appliedGroupCount`, `movedResultCount`, `skippedResultCount`, `conflictGroupCount` | int | Grouping result counts. |
| `largeGroupingThreshold`, `largeGroupingConfirmationRequired` | scalar | Safety gate for large mutations. |
| `totalStatusCounts`, `matchedStatusCounts`, `returnedStatusCounts` | object | Status rollups. |
| `excludedByItemNameCount`, `excludedByItemNameCounts` | scalar/object | Exclusion counts by text filter. |
| `groups[]` | array | Planned/applied groups with `testIndex`, `testHandle`, `testName`, `groupName`, clean owner fields, result count, conflict/apply status, moved count, error message, and bounded `previewRows[]`. |
| `warnings[]` | string[] | Existing group conflicts, truncation warnings, and non-fatal apply errors. |

Safe workflow:

1. Call `clash_list_tests`.
2. Call `clash_group_results` with `apply=false` and explicit `testName` or `testHandles`.
3. Review `groups[]`, `plannedGroupCount`, duplicate-looking names, and `conflictGroupCount`.
4. If the plan is correct, call the same request with `apply=true`.
5. Use `overwriteExisting=true` only when rebuilding matching groups is intended. Use `ungroupExistingFirst=true` only when replacing old NavisHelper side groups for that side/prefix.

## `clash_root_matrix`

Builds the coordination artifact `{(rootA, rootB): clashCount}` from existing results. Root IDs, names, and source files come from `ModelItem.Model`; no `.rvm` parsing or fixed `ancestorLevelsUp` value is used. Same-source-model clashes are excluded by default. The response is paged with `plannedPairCount`, `returnedPairCount`, `pairsTruncated`, and `nextOffset`.

`clash_tests_from_sets` also accepts `rootName`/`sourceFile` in either pair reference. Pass `ignoreRules: { "sameFile": true }` to enable the native Clash Detective same-file ignore rule before calculation.

## `clash_renumber_results`

Renumbers real Clash Detective groups/results inside selected tests. This is intended as the final cleanup after tests were run and grouping was created manually or through `clash_group_results`.

Default scope is `top_level`: direct test children only. That means real `ClashResultGroup` folders and ungrouped `ClashResult` rows are numbered exactly as the user sees them in the standard Clash Detective form. Use `recursive` only when nested group contents must also be renamed.

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `apply` | bool | `false` | Dry-run unless `true`. |
| `testName` | string | `""` | Required unless `testNames` or `testHandles` is provided; exact match is preferred, then contains-match. |
| `testNames` | string[] | `[]` | Explicit tests to renumber. |
| `testHandles` | string[] | `[]` | Handles from `clash_list_tests`, for example `clash-test:3`. |
| `scope` | string | `top_level` | `top_level` or `recursive`. |
| `orderBy` | string | `current` | `current` uses Clash Detective tree order; `name` uses natural display-name order. |
| `startNumber` | int | `1` | First assigned number. |
| `numberWidth` | int | `4` | Minimum zero-padded width. `1` with width `4` becomes `0001`; larger numbers expand naturally. |
| `separator` | string | ` - ` | Text between number and old clean name when `preserveExistingName=true`. |
| `prefix` | string | `""` | Text before the number, for example `C-`. |
| `suffix` | string | `""` | Text after the number, before the preserved old name. |
| `preserveExistingName` | bool | `true` | Keep the old clean name after the generated number. |
| `stripExistingNumber` | bool | `true` | Remove an existing leading number before adding the new one. |
| `includeGroups` | bool | `true` | Include `ClashResultGroup` folders. |
| `includeResults` | bool | `true` | Include individual `ClashResult` rows. |
| `includeEmptyGroups` | bool | `false` | Include empty groups. |
| `confirmRename` | bool | `false` | Required with `apply=true`; renaming is a document mutation. |
| `limit` | int | `5000` | Maximum items to plan/rename, capped at 50000. |
| `instanceId` | string | `""` | Optional explicit Navisworks host. |
| `navisworksVersion` | string | `""` | Optional version filter. |

Outputs:

| Field | Type | Notes |
| --- | --- | --- |
| `applied`, `message`, `confirmationRequired` | scalar | Apply state and safety gate. |
| `matchedTestCount`, `plannedRenameCount`, `renamedCount`, `skippedCount`, `limit`, `truncated` | scalar | Scope and rename counts. |
| `scope`, `orderBy`, `startNumber`, `numberWidth`, `separator`, `prefix`, `suffix`, `preserveExistingName`, `stripExistingNumber`, `includeGroups`, `includeResults` | scalar | Effective settings. |
| `items[]` | array | Per-item plan: `index`, `number`, `numberText`, `testHandle`, `testName`, `itemType`, `groupPath`, `oldName`, `newName`, `status`, `errorMessage`. |
| `warnings[]` | string[] | Non-fatal warnings and per-item rename errors. |

Safe workflow:

1. Call `clash_renumber_results` with `apply=false`, explicit test scope, and the desired number format.
2. Review `items[].oldName` and `items[].newName`.
3. Call the same request with `apply=true` and `confirmRename=true` only after the dry-run plan is acceptable.

## `clash_bbox_pair_plan`

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `rootMode` | string | `top_level_files` | Uses model roots and direct children, matching `list_root_items`. |
| `rootNames` | string[] | `[]` | Exact root names/paths/source files to include. |
| `nameContains` | string | `""` | Contains filter for root name/path/source file. |
| `excludeNameContains` | string[] | `[]` | Contains filters to exclude roots. |
| `refineDepth` | int | `1` | `0` root bbox only; `1` children; `2` grandchildren; `3..12` uses single-pass extraction + BVH spatial index. |
| `levelMode` | string | `fixed_depth` | `fixed_depth` (depth `refineDepth`) or `penultimate` (leaf parents / geometry parents via BVH spatial index). |
| `countAllOverlaps` | bool | `false` | Forces BVH spatial index to count all element pairs within `bboxToleranceMm` (always active when `refineDepth > 2` or `levelMode=penultimate`). |
| `bboxToleranceMm` | double | `0` | Bbox expansion in millimeters. |
| `maxRootItems` | int | `500` | Maximum roots evaluated. |
| `maxCandidatePairs` | int | `50000` | Stop after this many candidate pairs. |
| `previewLimit` | int | `200` | Inline roots/candidates/rejected preview limit. |
| `includeRejected` | bool | `false` | Include skipped/rejected pair preview. |
| `outputPath` | string | `""` | Exact absolute JSON/CSV plan path. Dry-run does not write it and returns it as `calculatedOutputPath`; `apply=true` requires it. JSON can feed `clash_pair_tests_create.planOutputPath`. |
| `instanceId` | string | `""` | Optional explicit Navisworks host. |
| `navisworksVersion` | string | `""` | Optional version filter. |

Outputs:

| Field | Type | Notes |
| --- | --- | --- |
| `rootMode`, `refineDepth`, `levelMode`, `indexedElementCount`, `bboxToleranceMm` | scalar | Effective planner settings and indexed box count when BVH mode runs. |
| `totalRootItems`, `returnedRootItems`, `rootPairCount`, `candidatePairCount`, `skippedPairCount` | int | Planner counts. |
| `rootItemsTruncated`, `candidatePairsTruncated`, `previewTruncated` | bool | Scope/preview truncation flags. |
| `elapsedMs`, `outputPath`, `calculatedOutputPath` | scalar | Runtime, verified written path, and dry-run-only calculated path. |
| `outputWritten`, `artifactStatus`, `bytesWritten`, `sha256` | scalar | Verified artifact outcome. Dry-run always reports `outputWritten=false`. |
| `requestedRootNames`, `matchedRootNames`, `unmatchedRootNames`, `notEvaluatedRootNames` | string[] | Explicit outcome for every exact `rootNames` input. |
| `skippedReasonCounts` | object | Counts by rejection reason. |
| `rootItems[]` | array | `index`, `name`, `path`, `sourceFile`, `childCount`, `boundingBox`. |
| `candidatePairs[]` | array | `index`, `a`, `b`, `checkedChildPairCount`, `childIntersectingPairCount`, `proximityPairCount`, `distinctElementsACount`, `distinctElementsBCount`, `reason`. |
| `rejectedPairs[]` | array | `index`, `a`, `b`, `reason`, `warning`. |
| `warnings[]` | string[] | Non-fatal warnings. |

## `clash_pair_tests_create`

This remains a BBox/model-root-oriented tool. Each side resolves in strict
order: exact full path, unique exact root display name, then unique exact
source-file identity. It never uses contains/fuzzy matching and never chooses
the first ambiguous candidate. `tests[].aResolution` and `bResolution` report
the side, supplied fields, strategy/status, match count, and compact candidates.
If a side matches a Selection Set/Search Set, the diagnostic directs the caller
to `clash_tests_from_sets` or `clash_batchtest_import`.

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `apply` | bool | `false` | Dry-run unless `true`. |
| `pairs` | object[] | `[]` | Candidate pairs returned by `clash_bbox_pair_plan`; prefer `planOutputPath` for large plans. |
| `planOutputPath` | string | `""` | JSON artifact from `clash_bbox_pair_plan`. |
| `testNamePrefix` | string | `NH-BBOX` | Generated test name prefix. |
| `limit` | int | `200` | Create/preview only first N pairs. |
| `toleranceMm` | double | `-1` | `-1` leaves Navisworks default; non-negative sets tolerance. |
| `testType` | string | `hard` | See common test type values. |
| `overwriteExisting` | bool | `false` | Replace tests with same generated names. |
| `instanceId` | string | `""` | Optional explicit Navisworks host. |
| `navisworksVersion` | string | `""` | Optional version filter. |

Outputs:

| Field | Type | Notes |
| --- | --- | --- |
| `applied`, `testNamePrefix`, `message` | scalar | Apply state and summary. |
| `inputPairCount`, `plannedTestCount`, `createdTestCount`, `skippedTestCount`, `conflictTestCount` | int | Test creation counts. |
| `tests[]` | array | `pairIndex`, `testName`, `aName`, `aPath`, `bName`, `bPath`, `selectionAItemCount`, `selectionBItemCount`, `applied`, `status`, `errorMessage`. |
| `warnings[]` | string[] | Non-fatal warnings. |

## `clash_create_matrix_from_selection`

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `apply` | bool | `false` | Dry-run unless `true`. |
| `namePrefix` | string | `""` | Empty means no prefix unless `useGeneratedPrefix=true`; supports `yyyyMMdd_HHmmss` token. |
| `useGeneratedPrefix` | bool | `false` | If true with empty `namePrefix`, uses `[NH-MATRIX] yyyyMMdd_HHmmss `. |
| `toleranceMm` | double | `-1` | `-1` leaves Navisworks default; non-negative sets tolerance. |
| `testType` | string | `hard` | See common test type values. |
| `runAfterCreate` | bool | `false` | Run only newly created tests after creation. |
| `removePreviousGenerated` | bool | `false` | Deletes previous generated tests only when `apply=true` and effective prefix is non-empty. |
| `matrixItemNames` | string[] | `[]` | Exact item names, paths, or source files; empty uses current selection unless filters are set. |
| `matrixNameContains` | string | `""` | Contains filter over model-tree name/path/source file. |
| `matrixExcludeNameContains` | string[] | `[]` | Contains filters to exclude matrix items. |
| `maxSelectedItems` | int | `100` | Maximum matrix input items. |
| `confirmLargeMatrix` | bool | `false` | Required above the large matrix threshold. |
| `includePairNames` | bool | `true` | Include selected item names and planned/created pair rows. |
| `instanceId` | string | `""` | Optional explicit Navisworks host. |
| `navisworksVersion` | string | `""` | Optional version filter. |

Outputs:

| Field | Type | Notes |
| --- | --- | --- |
| `applied`, `namePrefix`, `useGeneratedPrefix`, `message` | scalar | Apply state and naming summary. |
| `selectedItemCount`, `plannedPairCount`, `plannedTestCount`, `createdTestCount`, `ranTestCount`, `removedPreviousTestCount`, `skippedTestCount` | int | Matrix/test counts. |
| `largeMatrixConfirmationRequired`, `largeMatrixThreshold` | bool/int | Large matrix guard. |
| `toleranceMm`, `testType`, `runAfterCreate`, `removePreviousGenerated`, `matrixInputSource`, `elapsedMs`, `plannedTestsTruncated` | scalar | Effective settings/runtime. |
| `selectedItems[]` | array | `selectionIndex`, `name`, `path`, `sourceFile`. |
| `tests[]` | array | `pairIndex`, `aSelectionIndex`, `bSelectionIndex`, `handle`, `testHandle`, `testName`, `aName`, `aPath`, `bName`, `bPath`, `applied`, `ran`, `status`, `errorMessage`. |
| `warnings[]` | string[] | Non-fatal warnings. |

## `clash_manage_tests`

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `apply` | bool | `false` | Dry-run unless `true`. |
| `operation` | string | `run` | `run`, `reset`, `compact`, `rename`, `delete`, `move`, `sort`, `set_settings`; aliases include `execute`, `clear`, `remove`, `reorder`, `sort_by_name`, `settings`. |
| `testName` | string | `""` | Single test name; exact match preferred, then contains-match. |
| `testNames` | string[] | `[]` | Multiple test names. |
| `testHandles` | string[] | `[]` | Handles from `clash_list_tests`, for example `clash-test:1`. |
| `namePrefix` | string | `""` | Prefix scope, useful for generated tests such as `NH-BBOX`. |
| `firstN` | int | `0` | Optional first N tests from matched scope; bare `firstN` cannot delete/reset with `apply=true`. |
| `deleteAll` | bool | `false` | Explicit confirmation to delete ALL Clash Detective tests when `operation="delete"`. Cannot be combined with scope filters (`testName`, `testNames`, `testHandles`, `namePrefix`, `firstN`, `onlyWithTotal`); dry-run previews all tests unless `apply=true`. |
| `newName` | string | `""` | Required for `rename`; exactly one matched test. |
| `targetIndex` | int | `0` | Required for `move`; 1-based index inside current folder/root. |
| `sortDirection` | string | `asc` | `asc`, `name`, `natural`, or `desc`. |
| `toleranceMm` | double | `-1` | For `set_settings`; `-1` leaves unchanged. |
| `testType` | string | `""` | For `set_settings`; empty leaves unchanged. |
| `instanceId` | string | `""` | Optional explicit Navisworks host. |
| `navisworksVersion` | string | `""` | Optional version filter. |

Outputs:

| Field | Type | Notes |
| --- | --- | --- |
| `applied`, `operation`, `requestedTestName`, `message` | scalar | Operation summary. |
| `matchedTestCount`, `affectedTestCount` | int | Scope and affected counts. |
| `tests[]` | array | `testIndex`, `handle`, `testHandle`, `name`, `operation`, `applied`, `status`, `errorMessage`, `oldIndex`, `newIndex`, `oldToleranceMm`, `newToleranceMm`, `oldTestType`, `newTestType`. |
| `warnings[]` | string[] | Non-fatal warnings. |

## `clash_save_viewpoints`

Creates Saved Viewpoints from existing Clash Detective results. It does not run tests, generate reports, write external report files, or capture screenshots.

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `apply` | bool | `false` | Dry-run unless `true`. |
| `testName` | string | `""` | Empty means all tests; exact match preferred, then contains-match. |
| `testNames` | string[] | `[]` | Multiple tests; empty with `testName` empty means all tests. |
| `statusFilters` | string[] | `[]` | Empty means default New/Active unless `includeAllStatuses=true`. |
| `includeAllStatuses` | bool | `false` | Include all clash statuses. |
| `limit` | int | `100` | Batch size. |
| `resultOffset` | int | `0` | Zero-based offset for batching. |
| `confirmLargeViewpoints` | bool | `false` | Required for very large scopes. |
| `folderPath` | string | `""` | Saved Viewpoints folder path; empty creates timestamped folder. |
| `createResetViewpoint` | bool | `true` | Legacy input; the host always creates `0000 Базовый вид` at the start of the folder. |
| `boxOffsetMm` | double | `1500` | Section box distance in millimeters. |
| `boxMode` | string | `point` | `point` or `items`. |
| `contextTransparency` | double | `0.5` | 0..1 transparency for context items. |
| `useFullBoxTransparency` | bool | `false` | Deprecated for saved viewpoints; ignored because Saved Viewpoints are saved without transparency. |
| `useRootContextTransparency` | bool | `false` | Deprecated for saved viewpoints; ignored because Saved Viewpoints are saved without transparency. |
| `createOppositeViewpoints` | bool | `false` | Save two viewpoints per clash: standard and opposite diagonal ISO. |
| `colorAHex`, `colorBHex` | string | `""` | Optional side colors as `#RRGGBB`; empty uses defaults. |
| `includeClashPointMarker` | bool | `false` | Draw redline target marker at clash point. |
| `excludeItemNameContains` | string[] | `[]` | Exclude result if either side name/path contains any filter. |
| `instanceId` | string | `""` | Optional explicit Navisworks host. |
| `navisworksVersion` | string | `""` | Optional version filter. |

Outputs:

| Field | Type | Notes |
| --- | --- | --- |
| `applied`, `requestedTestName`, `folderPath`, `message` | scalar | Apply state and destination. |
| `matchedTestCount`, `totalResultCount`, `matchedResultCount`, `returnedResultCount`, `createdViewpointCount` | int | Scope/result/viewpoint counts. |
| `resultOffset`, `nextResultOffset`, `hasMoreResults`, `truncated` | scalar | Batching state. |
| `largeViewpointsThreshold`, `largeViewpointsConfirmationRequired` | scalar | Large scope guard. |
| `totalStatusCounts`, `matchedStatusCounts`, `returnedStatusCounts` | object | Status count summaries. |
| `excludeItemNameContains`, `excludedByItemNameCount`, `excludedByItemNameCounts` | scalar/object | Exclusion filter summary. |
| `boxOffsetMm`, `boxMode`, `resetViewpointCreated`, `resetViewpointName`, `fullBoxTransparencyItemCount` | scalar | Effective viewpoint settings/counts. |
| `items[]` | array | `index`, `testIndex`, `resultIndex`, `testName`, `groupPath`, `resultName`, `status`, `assignedTo`, `distance`, `boxOffsetMm`, `boxMode`, `clashPoint`, `clashBox`, `item1Name`, `item2Name`, `item1ItemCount`, `item2ItemCount`, `viewpointName`, `viewpointPath`, `viewpointCreated`, `fullBoxTransparencyItemCount`, `errorMessage`. |
| `warnings[]` | string[] | Non-fatal warnings. |

## `clash_generate_report`

Creates report artifacts from existing Clash Detective results; can optionally run tests first.

`apply=true` also writes `report.bcf` (BCF 2.1) beside `report.html`, with one topic per clash, a viewpoint containing the camera and section box, and a PNG snapshot when captured. BCF export problems are returned as warnings.

`dedupe=true` (default `false`) folds repeated rows using the same key as `clash_list_results` before large-report confirmation and paging; `dedupedResultCount` counts folded rows across the filtered scope (zero when disabled), while `matchedResultCount` remains the count before folding.

Inputs share the same test/status/batch, box, color, marker, and exclusion fields as `clash_save_viewpoints`. `clash_generate_report` does not accept `folderPath`, `createResetViewpoint`, `useRootContextTransparency`, or `createOppositeViewpoints`; those are Saved Viewpoints-only controls. Report-specific inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `outputDirectory` | string | `""` | Empty creates timestamped output folder near the active model or under Documents. |
| `overwrite` | bool | `false` | Allow writing into a non-empty output folder. |
| `append` | bool | `false` | Append batch to existing report artifacts. |
| `confirmLargeReport` | bool | `false` | Required for very large report scopes. |
| `runTests` | bool | `false` | Requires `apply=true`; runs matched tests before reading results. |
| `createViewpoints` | bool | `true` | Create report-managed Saved Viewpoints. |
| `captureScreenshots` | bool | `true` | Capture screenshots when Navisworks export is available. |
| `captureTopViewScreenshots` | bool | `false` | Capture additional orthographic top view images. |
| `screenshotProfile` | string | `compact` | Render at `compact` (1280x720), `fullhd` / `standard` (1920x1080), `large` / `high` / `max` (2560x1440), `extra_high` / `ultra` / `4k` (3840x2160), or `source` (active view size). `extra_high` defaults to JPEG quality 90; existing profile qualities are unchanged. `source` defaults to BMP; others to JPEG. |
| `screenshotFormat` | string | `""` | `jpg`/`jpeg`, `png`, or `bmp`; empty uses profile default. |
| `screenshotMaxWidth`, `screenshotMaxHeight` | int | `0` | 0 uses profile default. Two positive resolved bounds set the exact render size; otherwise render at active view size. Post-processing only shrinks. |
| `screenshotJpegQuality` | int | `0` | 1..100; 0 uses profile default. |
| `groupMode` | string | `none` | Optional cluster mode: `none`, `hybrid`, `object_pair`, or `spatial`. |
| `artifactGranularity` | string | `result` | `result` creates one visual artifact per raw clash. `cluster` creates one shared viewpoint/screenshot set per cluster and requires a non-`none` `groupMode`, `resultOffset=0`, `append=false`, and the complete filtered scope in one call. |
| `verbosity` | string | `full` | `compact` omits duplicated long paths, descriptions, association keys, and cluster preview rows from the MCP response only. Generated report files always retain full data. |
| `clusterDistanceMm` | double | `300` | Maximum point distance for spatial cluster grouping/splitting. |
| `includeClusterMembers` | bool | `true` | Include bounded raw member previews inside cluster summaries. |
| `maxMembersPerClusterInHtml` | int | `25` | Member preview rows per cluster in manifest/HTML, capped at 200. |

Continue a paged report with `append=true` in the same loaded Navisworks document session and report scope. The ordered eligible results and their statuses must also match the manifest. If the document was reopened, eligible results or their statuses changed, or the manifest lacks a verifiable result fingerprint, restart at `resultOffset=0` in an empty directory, or replace the report with `append=false, overwrite=true`. A refusal leaves the existing report files intact.

Additional outputs beyond `clash_save_viewpoints`:

| Field | Type | Notes |
| --- | --- | --- |
| `operationId`, `cancelled`, `runTestsRequested`, `testsRun` | scalar | Operation/run status. |
| `accumulatedResultCount` | int | Accumulated count across appended batches. |
| `largeReportThreshold`, `largeReportConfirmationRequired` | scalar | Large scope guard. |
| `outputDirectory`, `reportPath`, `manifestPath`, `clashBoxesPath` | string | Written artifact paths. |
| `bcfPath` | string | `report.bcf` (BCF 2.1, one topic per clash, PNG snapshots re-encoded from the report screenshots within a 200 MiB budget); empty when the BCF could not be written (see `warnings`). |
| `screenshotCount`, `screenshotProfile`, `screenshotFormat`, `screenshotMaxWidth`, `screenshotMaxHeight`, `screenshotJpegQuality` | scalar | Screenshot output summary. |
| `groupMode`, `artifactGranularity`, `clusterDistanceMm`, `clusterCount`, `returnedClusterCount` | scalar | Effective cluster/artifact settings and counts when report clustering is enabled. |
| `verbosity`, `responseCompacted`, `compactOmittedFields[]` | scalar/array | Declares whether transport compaction was applied and lists fields omitted only from the MCP response. |
| `clusters[]` | array | Same `ClashClusterSummary` shape as `clash_list_clusters`; included in `manifest.json` and rendered in `report.html` when `groupMode != none`. |
| `items[]` | array | Same clash fields as viewpoint items plus `description`, `item1Path`, `item2Path`, `screenshotPath`, `screenshotCaptured`, `topViewScreenshotPath`, `topViewScreenshotCaptured`, `clusterIndex`, `clusterId`, and `clusterName`. |

Each row in `manifest.json` and `clash_boxes.json` includes `itemBoundsOverlapMm` {x, y, z, min}: signed per-axis bounding-box overlap in millimeters, not mesh penetration. `min` is the smallest width of the two boxes' intersection: `min <= 0` means the boxes share no volume, so the items at most touch. A positive `min` is not a penetration depth: it does not prove the items intersect (for example, diagonal items), and a box inside the other needs more than `min` to separate. If either box is unavailable, the overlap is null and `itemBoundsOverlapReason` identifies the unavailable side(s); otherwise the reason is empty.

Report clustering is metadata-only in this phase. Use it to inspect cluster counts and raw-to-cluster assignment while keeping the existing one screenshot/viewpoint per raw clash behavior.

## `clash_isolate_result`

Creates a transient interactive preview for one existing Clash Detective result addressed by `resultHandle`, or by `testHandle` with `resultName`. It does not create a Saved Viewpoint or change clash test data. Dry-run is the default.

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `resultHandle` | string | `""` | Handle from `clash_list_results`, for example `clash-result:1:1`. Positional; see [Clash workflow mutations](#clash-workflow-mutations). With `resultName` the handle's result must carry that name. |
| `testHandle`, `resultName` | string | `""` | Name-based address used when `resultHandle` is empty: the result's exact name within the test. Missing or shared names are rejected. The response reports the result's current `resultHandle`. |
| `boxMode` | string | `point` | `point` clips around the clash point; `items` clips around combined A/B bounds. |
| `boxOffsetMm` | double | `1000` | Positive point-box half-size or non-negative item-box padding. `0` with `boxMode=items` uses the combined A/B bounds; only zero-thickness axes receive the minimum Navisworks-safe extent. |
| `useSectionBox` | bool | `true` | Enables temporary clipping. |
| `isolatePair` | bool | `false` | Temporarily hides branches outside sides A/B while preserving enough hierarchy to reveal both sides. |
| `useContextTransparency`, `contextTransparency` | scalar | `false`, `0.7` | Optional nearby-context transparency. |
| `transparencyA`, `transparencyB` | double? | `null` | Independent temporary side transparency, finite `[0,1]` (`0` opaque, `1` invisible). Works with `useSectionBox=false` and context transparency disabled. Omitted sides retain existing behavior, including opaque A/B when context transparency is enabled. |
| `colorAHex`, `colorBHex` | string | red, blue | Accept `#RRGGBB`, RAL, or `R,G,B`. |
| `cameraMode` | string | `current` | `current`, `iso`, `iso_opposite`, `top`, `front`, `back`, `left`, `right`, or `custom`. |
| `cameraPosition` | point | `null` | Required for `custom`; exact document-coordinate camera position. |
| `cameraTarget`, `cameraUp` | point/vector | clash point, global +Z | Optional custom target and up vector. |
| `projection` | string | `current` | `current`, `orthographic`, or `perspective`. `current` preserves the active projection for ISO/custom cameras; orthogonal side/top presets default to orthographic. |
| `screenshotPath` | string | `""` | Optional absolute image path captured after isolation and camera setup. |
| screenshot controls | scalar | report defaults | Same profile, format, size, and JPEG quality controls as `clash_generate_report`. |
| `overwriteScreenshot` | bool | `false` | Allows replacing an existing image. |
| `apply` | bool | `false` | Apply changes to the transient active view. |

The response includes resolved test/result metadata, clash point and planned box in both dry-run and apply responses, effective settings, isolation counts/timing, screenshot outcome, and `canReset`. `imageWidth` and `imageHeight` report the written screenshot dimensions (0 when no screenshot was captured). Screenshot rendering uses the shared profile sizes, including `extra_high` at 3840x2160; the Image Export dialog's stored options are restored after capture.

Both dry-run and apply responses include optional `resultGuid` with the same native-identity and omission rules as [`clash_list_results`](#clash_list_results). It identifies the resolved result, including a grouped result; it does not change how the input selectors resolve.

Successful apply also returns distinct session `matchHandleA` and `matchHandleB` for the resolved live preview geometry on each side (including the preview's existing geometry expansion limit). An unavailable side has an empty match set. Dry-run creates no handles. Standard match-handle expiry and document-change rules apply. If sides share geometry, explicit B transparency takes precedence. Invalid transparencies are rejected before mutation. Per-side transparency uses temporary material overrides; the next apply and `clash_reset_isolation` restore the prior temporary materials on affected items. Autodesk runtime behavior awaits curator L3 with a test pair.

## `clash_reset_isolation`

Restores the original viewpoint, section box, A/B appearance overrides, and temporary pair visibility recorded by the most recent `clash_isolate_result` sequence in the active document. It defaults to dry-run and never resets unrelated isolation from another document/session.

## `print_current_view`

Requires exact installed `printerName` and explicit `instanceId`; no default printer,
partial names, document aliases or host fallback. Rejects missing document/view,
blank/control-character names, case mismatches and ambiguous installed names.
Belongs to `view`, is protected, and is excluded from read-only mode.
`apply=false` previews; submission requires `apply=true` and `confirmedPrinterName`
equal to the exact printer name. Cancellation/deadline is checked before dispatch.
`printerName`, `apply` and `submissionState` report `preview`, `submitted` (API returned),
or `unknown` (API threw or apply transport/cancellation was uncertain).
No result proves printed pages. There is no automatic retry; never retry an unknown
outcome. No processes, paths, email or settings are exposed. Technical acceptance
uses a fake printer offline; Autodesk runtime behavior requires deferred curator L3.

## `capture_current_view`

Captures the current Navisworks view exactly as displayed, including a manually adjusted camera after `clash_isolate_result`.

`outputPath` is a required absolute `.png`, `.jpg`, `.jpeg`, or `.bmp` path. Screenshot profile/format/size/quality parameters match `clash_generate_report`; `overwrite=false` and `apply=false` are the defaults.

Publication captures once into a sibling temporary file, then moves it into place or atomically replaces an existing target only with explicit overwrite permission. Only final replacement sharing/lock errors (Windows 32/33) and unable-to-remove-replaced errors (1175) receive short retries (20/40/80/120 ms; 260 ms scheduled backoff, with retries stopped at a 300 ms elapsed budget); destination appearance/disappearance races use the same budget. Backoff checks the request cancellation/deadline at intervals of at most 10 ms; synchronous filesystem calls cannot be interrupted. There is no delete-first or copy fallback. Publication failure cleans up the temporary file and reports the OS code/HRESULT and corrective action; persistent locks and denied writes preserve the existing image. This publishing path is shared with `clash_isolate_result` screenshots (`overwriteScreenshot`).

Rendering uses the profile's exact size, including `extra_high` / `ultra` / `4k` at 3840x2160, or the active view size for `source`. Two positive resolved size bounds override the render dimensions; if either dimension is unavailable, the exporter's stored size is left unchanged. Post-processing only shrinks. The Image Export dialog's stored options are restored in a `finally` after each capture, including failed exports. `imageWidth` and `imageHeight` report dimensions read from the written file, or 0 in dry-run responses.

`hideSelectionHighlight=true` clears the selection for the capture, so its highlight does not cover model colours, and restores it afterwards (`selectionHighlightHidden` in the response). A dry run does not touch the selection (#357).

`hideOverlays=true` renders via `View.GenerateImage(ImageGenerationStyle.Scene, ...)` instead of `lcodpimage`, excluding 2D view overlays (active user measurements, redlines, and plugin world markers) non-destructively while keeping sectioning active (`overlaysHidden` in the response). Live confirmation of user measurement exclusion awaits an agreed L3 window (#575).

## `clash_report_status`

Inputs:

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `operationId` | string | `""` | Empty means active report, or last report if none active. |
| `instanceId` | string | `""` | Optional explicit Navisworks host. |
| `navisworksVersion` | string | `""` | Optional version filter. |

Key outputs:

`operationId`, `state`, `isRunning`, `cancelRequested`, `cancelAccepted`, `outputDirectory`, `reportPath`, `manifestPath`, `currentTestName`, `currentResultName`, `resultOffset`, `totalBatchCount`, `processedResultCount`, `createdViewpointCount`, `screenshotCount`, `startedAtUtc`, `updatedAtUtc`, `completedAtUtc`, `elapsedMs`, `message`.

## `cancel_clash_report`

Inputs are the same as `clash_report_status`.

Output is a `clash_report_status` response. Cancellation is cooperative: the current screenshot/viewpoint step may finish before the operation stops and writes partial artifacts.

## Persistent scenario library

Scenario files accept schema versions 1 and 2 and live under `%APPDATA%\NavisHelper\Scenarios`. The library is implemented only in the .NET 10 MCP server; it does not add or change a Navisworks host command.

### `list_scenarios`

Optional inputs are `query`, `navisworksVersion`, `rootFileNames`, `projectLabel`, and `limit` (default 3, maximum 20). The response contains bounded metadata, `scenarioId`, `executionMode`, SHA-256, and advisory `strong|partial|weak|mismatch` context grades. It never returns a resolved call plan.

### `get_scenario`

Input: `scenarioId`. Returns the validated persisted schema, SHA-256 concurrency token, and file path. It is read-only.

### `save_scenario`

Inputs: a schema-version-1 or schema-version-2 `scenario` draft, optional `scenarioId` plus `expectedSha256` for updates, `apply`, `confirmSave`, and `confirmExactReplay`. It defaults to preview. Apply writes one UTF-8 JSON file atomically and never stores `apply/confirm` fields, host/document/item identities, credentials, or transcripts.

`executionMode=template` declares runtime parameters. `executionMode=exactReplay` additionally requires unique name, fixed values, strict context, `repeatReviewedWrites`, a reviewed safety envelope, and the dedicated confirmation. The server replaces `safetyEnvelope.previewFingerprint` with the SHA-256 of the canonical resolved exact plan before writing; a later mismatch makes the file invalid.

Fixed exact-replay paths must be absolute. Device prefixes and empty or credential-bearing UNC authorities are rejected before persistence, including forward-slash and mixed-separator spellings. Environment-variable markers and parent-directory traversal are also rejected. Separator normalization is used only for policy comparison; accepted path strings remain unchanged in the stored scenario and its fingerprint. Stored scenarios are revalidated on read and resolution, so older files containing these unsafe paths are also rejected.

### `delete_scenario`

Inputs: `scenarioId`, `expectedSha256`, `apply`, and `confirmDelete`. It previews by default and deletes exactly one matching scenario file after optimistic-concurrency validation.

### `resolve_scenario`

Inputs: `scenarioId`, optional template `parameterValues`, `executionIntent=preview|exact_replay`, and optional context hints. It returns ordered existing-tool preview arguments, apply overrides, per-step plan hashes, planned write categories, and an `agentInstruction`; it never calls Navisworks itself.

`exact_replay` is valid only after a direct current user request. It rejects parameter overrides and requires a strong strict-context match. A normal preview of an exact scenario returns no apply override and explicitly forbids execution. The initial operation allowlist is `selection_export_properties`, `selection_sets_build_viewpoints`, `clash_generate_report`, and `clash_save_viewpoints`.

## `get_view_display_settings` / `set_view_display_settings`

Read `primitives` for the current ribbon flags. Missing or null means unavailable.
Preview `set_view_display_settings(primitives={ "lines": false, "points": true })`
separately from background, render style and lighting. Other optional flags are
triangles, snapPoints and text. Only differing flags are toggled on explicit apply.
Readback reflects the native controls, not a rendered frame. Updates are sequential.
Re-read after cancellation, errors or mismatch. Never blindly repeat a toggle.

`grids` in the getter reports `available`, `systems[]` with IDs, display names and
`levels[]` (IDs, display names, SDK elevations in `elevationUnits`), `activeSystemId`,
`mode`, and `lockedLevelId`. Each system also reports its own `lockedLevelId`.
IDs such as `system/0` and `system/0/level/1` are positional within the current
document listing, not persistent identifiers. Read again after model/grid changes;
duplicate names are safe because selection uses exact IDs, never names.
Preview `set_view_display_settings(grids={"systemId":"system/0","mode":"Locked",
"lockedLevelId":"system/0/level/1"}, apply=false)` separately from other settings.
Modes are `AboveAndBelow`, `Above`, `Below`, `All`, `Locked` (case-insensitive).
Omitted fields preserve the active system, current mode and chosen system's lock.
Missing grids, unknown IDs, a level outside the chosen system, and Locked without
a level fail before any write, also in preview. Apply reads back all three fields.
Native failures can leave partial grid changes; re-read before retrying. Global
application grid options are unchanged, including whether grids are enabled.
L3 runtime/visual verification is deferred; readback is not rendered verification.

Both tools belong to `view` (also `core`). The getter reads actual `lighting`,
`renderStyle`, `supportsHorizon` and `documentModified` without mutation.
`backgroundReadbackAvailable=false` is explicit: the public SDK has setters but
does not expose the full background mode/colors. No previous values are inferred
from the plain-color COM property or a last-request cache.

The setter accepts independent optional fields:

| Input | Values |
|---|---|
| `background` | Object with `mode` and `colors`: `plain` needs one color; `graduated` needs `[top,bottom]`; `horizon` needs `[skyTop,skyBottom,groundTop,groundBottom]`. Colors are exact `#RRGGBB`; no alpha. Horizon requires a perspective 3D view. |
| `lighting` | `none`, `scene_lights`, `headlight`, `full_lights` |
| `renderStyle` | `full_render`, `preview`, `shaded`, `wireframe`, `hidden_line` |
| `navigation` | Standalone request: `pan`, `zoom`, `zoom_window`, `orbit`, `free_orbit`, `constrained_orbit`, `look_around`, `look_at`, `walk`, `fly`. Selects a native tool; does not move the camera. |
| `markupTool` | Standalone request: `text`, `cloud`, `ellipse`, `freehand`, `line`, `polyline`, `arrow`, `erase`, `tag`. Selects a native review tool only. |
| `apply` | Defaults to `false`. Validate/preview first; `true` applies supplied fields. |
| `instanceId`, `navisworksVersion` | Standard host targeting. |

At least one setting is required; omitted settings are preserved. The host validates
all fields before mutation. Responses contain normalized `requested`, `before`,
`apply` and `applied`; `after` exists only after successful post-apply readback. Lighting/render style are
read back; `backgroundSetterCompleted` means the SDK setter returned, not that the
background was read back or visually verified. A screenshot/UI check is needed.
If mutation completes but redraw/readback fails, `applied=true` and a warning
report that outcome without undoing only part of the completed settings.

The command does not move the camera, change selection/geometry, create a saved
viewpoint or save a file. Changes may mark the document modified. On native failure
the original viewpoint is restored if possible; if a background setter was attempted,
background state is unknown and cannot be rolled back through this public API. The
`command_failed` message states recovery status. Inspect the view before retrying;
this combined operation does not promise atomic rollback. Read-only mode exposes
the getter and rejects the setter, including its dry-run form.

Example: `set_view_display_settings` with
`{"background":{"mode":"plain","colors":["#FFFFFF"]},"lighting":"headlight","renderStyle":"shaded","apply":false}`.

Navigation is independent of display settings: supply `navigation` separately from
markupTool, grids, primitives, background, lighting and render style. Unknown modes and mixed requests
fail validation before any writes. Preview example:
`{"navigation":"walk","apply":false}`. Explicit apply sets `Document.Tool.Value`,
then compares the observed native tool with the requested tool. No mouse/key
injection, camera movement, panel automation or global options are involved.

The getter and `before`/`after` states include `navigationTool`, the actual SDK enum
name, and `navigation`, its allowlisted mode or null for an unrecognized tool
(including selection and custom plugins). There is no last-request cache.
The modes map to `CommonPan`, `CommonZoom`, `CommonZoomWindow`, `CommonOrbit`,
`CommonFreeOrbit`, `CommonConstrainedOrbit`, `CommonLookAround`, `CommonLookAt`,
`CommonWalk` and `NavigateFly`, respectively. Other native tools retain their raw
name and are not inferred to be equivalent. `navigationVerified=true` and
`applied=true` require matching tool readback after apply. Preview never verifies
a mode. A mismatch raises `command_failed`; re-read before retrying because the
selected tool may have changed. Cancellation can also leave a changed tool.

`markupTool` uses the same `Document.Tool.Value` readback and cancellation path,
separately from every other setting, including navigation. Modes are trimmed and
case-insensitive; native enum names, numeric values and other aliases are rejected.
The nine modes map exactly to `RedlineText`, `RedlineCloud`, `RedlineEllipse`,
`RedlineFreehand`, `RedlineLine`, `RedlineLineString`, `RedlineArrow`, `RedlineErase`
and `RedlineTag`, respectively. Preview example: `{"markupTool":"tag","apply":false}`.
Preview is the default and never selects or verifies a tool. Apply skips a setter
when the native tool already matches, but still verifies fresh readback.
The getter and `before`/`after` include `markupTool`, the observed allowlisted mode
or null for navigation, selection, custom plugins and other unrecognized tools.
`navigationTool` continues to report the raw SDK enum name for every active tool;
`navigation` is null when a markup tool is active. There is no last-request cache.
Only successful markup readback sets `markupToolVerified=true` and `applied=true`;
`navigationVerified` remains false for markup requests. Mismatch or interrupted
verification raises `command_failed`. Cancellation before a write prevents it;
cancellation or failure after a write may leave the tool changed, so re-read before
retrying. Tool selection performs no mark/tag creation or deletion, ID renumbering,
document actions or save. L3 runtime/interactive verification is deferred.

`find_navisworks_action` maps RU/EN navigation labels to profile-aware previews:
`Обход` / `Walk` selects `navigation=walk`; `Полёт` / `Fly` selects `navigation=fly`.
Unavailable profiles and read-only mode suppress parameters. Camera actions keep
their direct routes: zoom to selection → `zoom_to_selection`, focus on selection
→ `focus_on_selection`, fit all → `fit_all`. Selecting `zoom`, `look_at` or another
navigation tool does not execute those camera actions. Runtime verification is
deferred to L3; tool readback does not verify a later interactive camera gesture.

## `create_viewpoint`

Saves the current camera and section into Saved Viewpoints. `name` is required;
`folderPath` defaults to the root. `apply=false` is the default and changes nothing.
Creation can create missing folders on apply; an existing name remains a conflict.

`saveAppearanceOverrides=true` captures current runtime visibility and materials.
`highlightSelection=true` also captures overrides, including the selected items in
`highlightColor` (RGB 0..1, default red), then clears the temporary highlight as before.
Override capture retains the active camera, including projection, orthographic
height, aspect ratio, orientation, offsets, and section planes.

`updateExisting=true` explicitly replaces an existing viewpoint from current.
Every folder segment and the final `name` must match exactly, case-insensitively,
and uniquely among siblings. There is no global name fallback. Missing targets
return `saved_viewpoint_not_found`; duplicate folders or names return
`saved_item_ambiguous`; a wrong item type returns `schema_violation`.
These checks also run in dry-run. Updates never create folders or append a view.
Apply replaces the existing slot, preserving its GUID, display name, and comments.
It uses the same override/highlight flags as creation and needs no redlines.
Stored appearance and redlines are not merged into the replacement.
The response distinguishes `created` from `updated`; both are null in dry-run.

Example preview: `{"name":"Plan","folderPath":"Zone A","updateExisting":true,
"saveAppearanceOverrides":true,"apply":false}`. Repeat with `apply=true` to update.

## `viewpoint_set_camera`

Sets the active Navisworks camera from exact coordinates or explicit presets, or
checkpoints camera and clipping, without searching model items. It defaults to
dry-run and preserves selection and visibility. Only `restore_view` changes clipping.

| Input | Type | Default | Meaning |
|---|---|---:|---|
| `operation` | string | `exact` | `exact`, `projection`, `top`, `align_x`, `align_y`, `align_z`, `straighten`, `capture_view`, or `restore_view`. |
| `checkpointId` | string? | `null` | Opaque host token, required only for `restore_view`. |
| `position` | `Point3Info` | required for exact | Exact camera position in document units. |
| `target` / `direction` | `Point3Info` | exactly one for exact | Look-at point or direction vector. A target must differ from position; a direction must be non-zero. |
| `up` | `Point3Info` | required for exact | Finite non-zero vector that is not parallel to the view direction. |
| `projection` | string | required for exact/projection | `perspective`, `orthographic`, or alias `ortho`; omit for other operations. |
| `heightField` | double? | `null` | Positive value. Perspective uses a vertical angle in radians below pi; orthographic uses document units. |
| `zoomTo` | object? | `null` | Orthographic only. Exactly one of `point` plus positive `pointHalfSize`, or a strict `boundingBox.min/max`, all in document units. The point or box center must equal `target`, preventing exact orientation from undoing Navisworks framing. It uses `Viewpoint.ZoomBox` without model traversal. |
| `saveName` | string | `""` | Optional Saved Viewpoint name. Existing-name conflict follows `create_viewpoint` semantics and blocks apply before camera mutation. |
| `saveFolderPath` | string | `""` | Optional Saved Viewpoints folder; requires `saveName`. Missing folders are created only on apply. |
| `saveAppearanceOverrides` | bool | `false` | Capture runtime visibility/materials when saving, retaining the resulting active camera and section. |
| `highlightSelection` / `highlightColor` | bool / RGB array | `false` / red | Save a temporary selection highlight through the shared `create_viewpoint` capture path. |
| `apply` | bool | `false` | Apply the validated camera and optional save. |

`capture_view` creates no snapshot/token in preview. On apply it replaces one
host-instance slot and returns `checkpointId`, without creating a Saved Viewpoint.
`restore_view` requires that token even in preview, bound to the same document,
model fingerprint (`ClashIsolationDocumentIdentity`) and active View. Missing,
foreign, replaced, consumed or stale tokens fail with `schema_violation`.
Checkpoint operations reject camera, zoom, save and highlight inputs; clipping
JSON is never accepted as input. State is memory-only, bounded to one viewpoint
and 64K clipping characters, and is unavailable after a host restart.
Restore preview reports captured camera fields without mutation or consumption.
Apply consumes the token once rollback capture succeeds, including on failure;
it restores camera and disabled clipping, section planes or an oriented box,
then checks projection, position, orientation, height, focal distance and clipping.
`cameraMatches` and `clippingMatches` must both be true for success. Equivalent
quaternion signs compare equally. Checkpoint position, height, focal distance
and clipping values use an absolute tolerance of 1e-7. Failure attempts and verifies rollback to the
pre-restore state; rollback failure returns `camera_state_restore_failed`.
No document save or visibility/selection edits occur. `find_navisworks_action`
resolves RU/EN capture/restore names including "верни прежний вид"; the existing
camera tool's view/core profiles and read-only exclusions apply to both operations.
L3 remains deferred: capture, fit selection, look down, restore, compare camera
and clipping in Navisworks. Unit coverage does not establish native round-trip fidelity.

Preset operations reject `position`, `target`, `direction`, `up`, and `heightField`.
Only `projection` accepts a projection name; only `top` accepts `zoomTo`, restricted
to the existing `zoomTo.boundingBox.min/max`. The host computes its center from the bounds.
For `section_box(operation="fit_selection")`, compute min and max componentwise as
`box.center - box.halfExtents` and `box.center + box.halfExtents` in document units.
This conversion applies only to the axis-aligned result. Camera framing is independent of selection. Saving with highlighting can still use selection.
Axis alignment, a change between projection types and top without a box require a positive current focal distance.
Without a box, `top` uses the current focus (position + forward * focal distance).
It looks along -Z, with +Y up, using orthographic projection. Axis alignments look
along -X, -Y, or -Z; up is +Z for X/Y and +Y for Z. They retain the current projection.
`straighten` retains forward and focus, removing roll by projecting world +Z into
the view plane; near vertical (abs(forward.Z) > 1 - 1e-6), it uses world +Y instead.
`projection` preserves position, orientation, focal distance, and camera offsets
on the viewpoint copy. It converts heightField using h = 2*d*tan(angle/2) or its
inverse to retain the vertical framing at the focal plane. Other presets retain
that framing unless a top bounding box requests ZoomBox framing.
Example preview: `{"operation":"top","apply":false}`. The RU/EN action search
resolves "Посмотри сверху" / "Top view" to this preview route.

The host builds and validates the full plan before mutation. For apply it works
on a copy of the current viewpoint, then copies the finished camera into the
document. If camera application or saving fails, it restores the original
active viewpoint. The response reports the canonical target/direction,
projection, effective zoom box, save conflict preview, and apply/save outcome.
An explicit `heightField` is applied last and therefore overrides zoom framing.
Perspective `zoomTo` is rejected because Navisworks frames a perspective box by
moving the camera, which conflicts with the exact-position contract; use
`heightField` for perspective framing.
If both camera application and rollback fail, the host returns
`camera_state_restore_failed` with both error messages.

After apply the response also reports `effectivePosition` and `warnings`.
`effectivePosition` is a `Point3Info` read back from the document's current
viewpoint after the new camera is copied in; it is where Navisworks actually
holds the camera, not a restatement of the request. `warnings` is a string
list that is never null. In orthographic projection Navisworks chooses the
camera's place on its line of sight itself, so `effectivePosition` may differ
from the requested `position`; when it differs, a warning requests inspection
of readback. `observedProjection`, `observedDirection`, and
`observedUp` come from the applied viewpoint; `projectionMatches` and
`orientationMatches` compare them with the plan (unit direction and orthogonalized
up, tolerance 1e-6). Mismatches add a warning. These observed fields and nullable
match flags remain null in previews. `operation` echoes the canonical operation.
L3 runtime verification of the preset behavior is deferred.

## `refresh_document`

Refreshes the active Navisworks document from disk (equivalent to Home → Project → Refresh / `F5`) by calling `Document.UpdateFiles()` on the Navisworks UI thread. Reloads linked source files (such as `.nwc`/`.rvm`/`.dwg`/`.rvt` inside an `.nwf` or appended source models) that have changed on disk since they were loaded.

| Input | Type | Default | Meaning |
|---|---|---:|---|
| `instanceId` | string | `""` | Optional explicit Navisworks host `instance_id` |
| `navisworksVersion` | string | `""` | Optional Navisworks version (`2024`..`2027`) |

Output fields: `updated` (`true` if any loaded source file was reloaded), `documentPath`, `format`, `modelCountBefore`, `modelCountAfter`, `elapsedMs`, `message`, `warnings` (includes a warning if the active file is a self-contained `.nwd` snapshot or if background jobs are running).

## `save_document_as`

Saves the active document to an absolute `.nwd` or `.nwf` `path`.
`overwrite` defaults to `false`; an existing target requires `overwrite=true`.
Optional `instanceId` and `navisworksVersion` select the host.

| Input | Type | Default | Meaning |
|---|---|---:|---|
| `embedTextures` | bool | `false` | Embed textures using Publish; requires `.nwd`. The published file remains resavable (`AllowResave=true`). |
| `fileVersion` | string | `""` | Optional format year, exactly four digits from `2015` to `2027`; requires `.nwd` and support in the running Navisworks version. Empty or whitespace keeps the current format. |
| `exportDwf` | bool | `false` | Explicit DWF export; requires a fully qualified `.dwf` path and the public `Document.ExportAsDwf(string)` SDK method. |

With `exportDwf=true`, this is an export separate from saving or publishing NWD.
The extension never enables export implicitly. `.dwfx`, relative or malformed
paths, the original source path, `embedTextures=true`, and nonempty `fileVersion`
are rejected with `schema_violation`. The target directory must already exist.
The SDK writes a staged `.dwf`; only a package with a DWF signature, readable ZIP directory and nonempty manifest.xml is
atomically published, respecting `overwrite`. Cancellation/deadline is checked
before and after the synchronous SDK call and before publication; it cannot
interrupt the SDK call. Staging files are cleaned up. Missing SDK support or
output failing these structural checks returns `command_failed`, preserving an existing
target. Success returns `format=dwf`, size and overwrite metadata, with
`published=false`, `texturesEmbedded=false`, and `fileVersion=null`.
Technical acceptance uses a fake SDK offline; L3 Navisworks validation is deferred.

Without export or publish options, the existing save behavior applies. A format year alone
uses versioned Save; texture embedding uses Publish, optionally with that year.
The response includes `path`, `format`, `fileSizeBytes`, `overwritten`, plus
`published` and `texturesEmbedded` (both true when textures were embedded), and
`fileVersion` (the requested year, or null when using the current format).
Invalid options return `schema_violation`; unavailable texture embedding or
a failed save/publish returns `command_failed`.

Automation scripts can call
`ExecuteAddInPlugin("PublishNwd.CBC", @"D:\out\model.nwd", "embedTextures", "version=2018")`.
The first argument after the plugin ID is the absolute `.nwd` target; the
optional `embedTextures` and `version=<year>` arguments may appear in either order.
This entry overwrites existing targets and returns `0` on success or `1` on
error, logging errors without displaying dialogs.

## `start_save_document`

Starts the same save as `save_document` — the active document to its current
path, `.nwd`/`.nwf` validation and all — but returns at once with an
`operationId` instead of waiting for the write. Built for documents whose save
outlasts the client's call timeout: the save itself keeps running on the
Navisworks UI thread, and `save_document_status` stays answerable while it runs.
`save_document` is unchanged.

| Input | Type | Default | Meaning |
|---|---|---:|---|
| `instanceId` | string | `""` | Optional explicit Navisworks host. |
| `navisworksVersion` | string | `""` | Optional version filter. |

Key outputs: `operationId`, `instanceId` (the host that owns the job; poll with
it), `state` (`running`), `isRunning`, `path` (the resolved current path),
`elapsedMs`, `message`. If the save cannot be scheduled on the UI thread, start
fails with that error and the job is recorded as `failed`.

One job at a time. A second `start_save_document` while the job is `running` is
a `schema_violation`; poll `save_document_status` until it reports `completed`
or `failed`. A job whose document has no current path fails the same way
`save_document` does — start resolves and validates the path before returning.
If the active document changes between start and the posted save, the job fails
without touching the new document. While the save writes, other calls that need
the UI thread wait behind it; poll only `save_document_status` until it is done.

## `save_document_status`

Inputs are `operationId` (required), optional `instanceId`, and optional
`navisworksVersion`.

Key outputs: `operationId`, `instanceId`, `state` (`running|completed|failed`), `isRunning`,
`path`, `format`, `fileSizeBytes`, `elapsedMs`, `errorMessage`,
`startedAtUtc`, `completedAtUtc`, `message`. `elapsedMs` tracks the current time
while running and freezes at completion.

The poll is read-only, bypasses `host_busy`, and is answered without the
Navisworks UI thread, so it replies while the save is still writing. An unknown
or superseded `operationId` returns `command_failed`. Like the other status
polls it is never recorded in the operation history, so it cannot evict the
call you actually care about from `last_operation_status`.

## `start_fbx_export`

Starts a host-owned job exporting listed items or the current selection at a
requested depth to separate FBX files. Returns immediately with `operationId` and
`instanceId`; pass both to status and cancellation calls to target the owning host.

| Input | Type | Default | Meaning |
|---|---|---:|---|
| `folder` | string | required | Fully qualified output folder, created if missing. |
| `matchHandles` | string[] | `null` | Match handles from `find_items` or other queries; pass these or `useSelection=true`, not both. |
| `useSelection` | bool | `false` | Export the current selection instead of `matchHandles`. |
| `depth` | int | `0` | 0 exports each item itself, 1 its children, and so on, up to 20. |
| `overwrite` | bool | `false` | Allow replacing existing target FBX files. |
| `instanceId` | string | `""` | Explicit host instance from `list_navisworks_hosts`. |
| `navisworksVersion` | string | `""` | Host version; use only when exactly one host of that version is running. |

For each item the job hides everything else, exports, then restores visibility.
With Datasmith, at most two NWD copies wait for the runner, including the copy being converted; publishing pauses until one is converted.
Items hidden by the user are skipped. Files are named `NNN_<name>.fbx` in tree
order. An empty selection is refused. Stale handles return `stale_match_reference`;
re-run `find_items` and retry. Existing targets are refused unless `overwrite=true`;
more than 5000 export items are refused. FBX settings come from
Options Editor > File Exporters > FBX. A single item can keep Navisworks busy for
minutes; poll `fbx_export_status` while it runs and stop with `cancel_fbx_export`,
passing the returned `instanceId` to both.

All three tools return `FbxLevelExportStatusResponse`: `operationId`, `instanceId`,
`state` (`running|completed|failed|canceled`), `isRunning`, `depth`, `folder`,
`totalItems`, `exportedItems`, `skippedItems`, `currentItem`, `files`,
`errorMessage`, `elapsedMs`, `startedAtUtc`, `completedAtUtc`, `message`.
`files` contains the last 20 exported files, each with `index`, `name`, `path`,
`bytes` and `elapsedMs`; the counts describe the whole job.

The exporter probe used `DriveIOPlugin` / `LcFbxExporterPlugin` without a dialog
and observed about 11 MB/s on a 908 MB model. These are exporter probe facts,
not MCP round-trip measurements; L3 validation of these tools is pending.

## `fbx_export_status`

Inputs: required `operationId`, optional `instanceId` and `navisworksVersion`
(both default to `""`). Returns the shared status response above, including state,
counts, current item and the last 20 files. Read-only; requires the owning host
but no active document. Bypasses `host_busy` and answers without the Navisworks
UI thread while an item is being exported.

## `cancel_fbx_export`

Inputs: required `operationId`, optional `instanceId` and `navisworksVersion`
(both default to `""`). Requires the owning host but no active document. Requests
cancellation before the next item and returns the shared status response.
The running export cannot be interrupted; visibility is restored after every
item. Poll `fbx_export_status` until the job reaches a terminal state;
the cancellation response can still be `running`.

## `start_datasmith_export`

Exports a saved `.nwd`, `.nwf` or `.nwc` to Datasmith (`.udatasmith`), the format
Twinmotion and Unreal open. Epic's exporter takes a target path only under the
Navisworks Automation API, so the MCP server runs `NavisHelper.AutomationRunner.exe`
(#440), which opens the file in a separate hidden Navisworks and runs the
exporter. The live session is never touched: what is hidden and the section box
are taken as saved in the file, not as they are on screen.

| Input | Type | Default | Meaning |
|---|---|---:|---|
| `sourcePath` | string | required | Absolute path to an existing saved model. |
| `outputPath` | string | required | Absolute path to the `.udatasmith` to write. |
| `navisworksVersion` | string | `""` | `2024`, `2025` or `2026`; empty means `2026`. Navisworks 2027 has no Epic exporter. |
| `mergeLevel` | int | `-1` | The exporter's merge level; `-1` leaves it to the exporter. |
| `origin` | string | `""` | `x,y,z` with a decimal point; empty leaves the exporter's origin. |
| `includeMetadata` | bool | `false` | Export item properties as Datasmith metadata. |
| `overwrite` | bool | `false` | Replace an existing `outputPath`. |
| `timeoutSeconds` | int | `0` | 60 to 14400; `0` means 3600. |

Key outputs: `operationId`, `state` (`running`), `isRunning`, `sourcePath`,
`outputPath`, `elapsedMs`, `message`. Start refuses an unsupported version, a
missing Navisworks folder or Automation assembly, a missing runner, or a missing
source file before anything runs. The runner looks for
`<server folder>\AutomationRunner\NavisHelper.AutomationRunner.exe`; the
environment variable `NAVISHELPER_AUTOMATION_RUNNER` names another path.

One job at a time per server: a second start while one is `running` fails with
the running `operationId`. At the deadline the server ends the runner's process
tree and the job fails with `timed out after <n> s`.

## `datasmith_export_status`

Input: `operationId` (required).

Key outputs: `operationId`, `state` (`running|completed|failed`), `isRunning`,
`sourcePath`, `outputPath`, `fileSizeBytes`, `runnerExitCode`,
`exporterReturnCode`, `elapsedMs`, `errorMessage`, `startedAtUtc`,
`completedAtUtc`, `message`. Runner exit codes: 0 exported, 2 bad arguments or
an existing output without `overwrite`, 3 Navisworks not found, 4 the exporter
failed or wrote nothing new, 5 the runner crashed. A job counts as `completed`
only when the runner's one-line JSON result says so and its process exited 0.

Read-only and needs no Navisworks host: the server answers from its own job
record without waiting for the process. It keeps the last 16 jobs; ids from an
earlier server process are unknown.

## `background_job_status`

Input: `operationId` from a `background=true` call; optional `waitSeconds`
(default 0, clamped to 0..55). Zero returns immediately; a positive value waits
until completion or the timeout and returns the current status.

Outputs: `operationId`, `found`, `command`, `state` (`running|succeeded|failed`),
`startedAtUtc`, `completedAtUtc`, `elapsedMs`, `result`, `errorCode`,
`errorMessage`, `message`. On success, `result` is the originating tool's full
response. Failure preserves a host error code or uses `command_failed` for
other exceptions. Unknown or evicted ids return `found=false` with a message.

Server-side, read-only, and requires no host or document. Up to 32 jobs are
retained; a new start evicts the oldest finished job, never a running one, and is
refused with `host_busy` while all 32 are running. Ids do not survive a server
restart. Server disposal cancels running calls. `background=true` is supported by
`clash_tests_export`, `clash_generate_report`, `clash_bbox_pair_plan`,
`clash_export_points`, and `export_subtree_bounding_boxes`: each
returns `backgroundOperationId` with `applied=false` at once and runs the host call
with a 10-minute timeout. While a job runs, the host answers other calls with
`host_busy`; `background_job_status` itself needs no host. The start reply says so in
`warnings` (and `message` where the type has one): its counts stay at their defaults
until the job ends. Verified in L3 on 2026-11-17 (#508).

## Overlay world markers

`world_markers_set`, `world_markers_manage`, and `world_markers_list` drive the
plugin-drawn overlay marker store bound to the active document. Markers are a
view overlay, never model geometry: they are not saved with the document, are
cleared when the document changes, are always drawn on top of the model, are not
clipped by section boxes, and appear in `capture_current_view` output. The in-memory
store holds at most 500 markers, never survives a restart, and is not shared
between documents. Set and manage are dry-run by default.

### `world_markers_set`

| Input | Type | Default | Meaning |
|---|---|---:|---|
| `markers` | `WorldMarkerOverlaySpec[]` | required | Typed marker list. `name`, `x`, `y`, and `z` are required; coordinates are in document units. Optional: `style` (`target`, `cross`, `circle`, `pin`, `pole`, `box`; default `target`), `size` figure in document units, `sizePx` head in pixels (5-200, default 12), `color` `{r,g,b}`, `alpha` 0-255, `label`, `pole` `{enabled, baseZ, topZ}`, and `group`. |
| `mode` | string | `upsert` | `upsert` replaces same-name markers and keeps the rest; `replace_all` swaps the whole store. |
| `apply` | bool | `false` | Dry-run returns the plan; only `true` installs the new snapshot. |

The response reports `apply`, `applied`, and the plan result: `accepted`,
`capExceeded` with `refusalReason` when the 500-marker cap would be exceeded
(the snapshot is then unchanged), `created`, `replaced`, and the resulting
`markerCount`. Duplicate marker names after normalization reject the request.

### `world_markers_manage`

| Input | Type | Default | Meaning |
|---|---|---:|---|
| `operation` | string | required | `hide`, `show`, `delete`, or `clear`. With no selector at all, `hide` and `show` act on every stored marker and `clear` removes everything; `delete` with no selector is refused (use `clear`). |
| `names` | string[] | `[]` | Marker-name selectors; a blank entry refuses the request. |
| `ids` | string[] | `[]` | Marker ids from `world_markers_list`; a blank entry refuses the request. |
| `group` | string | `null` | Group selector; blank refuses. With no selector at all the operation acts on every stored marker, except `delete`, which needs a selector. |
| `apply` | bool | `false` | Dry-run returns the plan; only `true` installs the new snapshot. |

The response reports `apply`, `applied`, and the result: `operation`, `hidden`,
`shown`, `deleted`, the remaining `markerCount`, and `missingNames`/`missingIds`
for selectors that matched nothing. `accepted` is `false` with a `refusalReason`
(the snapshot unchanged) when a selector entry is blank or when `delete` arrives
with no selector at all; that refusal reason points at `clear`. A request that
selects nothing changes nothing.

### `world_markers_list`

Read-only, and available in read-only mode. Inputs: optional `names` filter
(blank entries are ignored), optional `group` filter (blank means no group
restriction), plus the common `instanceId` and `navisworksVersion`.

The response lists the matching markers in snapshot order — `id`, `name`, `x`,
`y`, `z`, `style`, `sizePx`, `worldSize`, `color`, `alpha`, `label`,
`poleEnabled`/`poleBaseZ`/`poleTopZ`, `group`, and `visible` — plus
`markerCount`, the store's bound document (`documentFileName`,
`boundToActiveDocument`), and overlay diagnostics: `version`,
`storedMarkerCount`, `visibleMarkerCount`, `overlayRenderCount`,
`renderBoundsCount`, `lastDrawMarkerCount`, `lastDrawUtc`, `lastError`, and
`persistent=false`.

## `get_current_section_box`

Read-only capture of the enabled Section/Clip Box in the active view. The host strictly parses the `View.GetClippingPlanes()` `ClipPlaneSet` payload and accepts only enabled `OrientedBox3D` version 1 data. Disabled boxes, plane mode, malformed JSON, non-finite values, and unsupported versions return typed MCP errors. The tool does not change the viewpoint, clipping state, selection, or visibility and never exposes raw clipping JSON as its executable contract.

The returned `box` is canonical replay geometry:

| Field | Type | Notes |
| --- | --- | --- |
| `formatVersion` | int | Currently `1`. |
| `coordinateSpace` | string | Always `document_global`. |
| `documentUnits` | string | Normalized active-document units. |
| `center` | vector3 | Absolute world center in document units. |
| `halfExtents` | vector3 | Positive half sizes in document units. |
| `axes[3]` | vector3[] | Right-handed orthonormal world axes. Navisworks converts the source Euler rotation before these axes are returned. |

## `isolate_by_box`

Classifies visited `ModelItem` nodes by intersection between their world axis-aligned bounding boxes and the explicit oriented volume. The test uses the full 15-axis separating-axis theorem; touching the boundary counts as intersection. Autodesk defines `ModelItem.BoundingBox()` as the bounding box of the item and its children. Therefore, when a readable parent box is strictly outside the oriented volume, its entire subtree is outside: the traversal records that parent as a pruned subtree root, stops descending that branch, and hides only the parent visibility target. Matching items and all ancestors required to keep matching descendants visible remain visible.

An unreadable node with no own geometry is treated explicitly as structure rather than a geometry failure: a container is preserved while its children are inspected, and an empty leaf is preserved without descent. A node with geometry, or whose geometry status cannot be read, remains a genuine classification error and is conservatively preserved with all ancestors. Genuine classification errors reject `apply=true`.

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `box` | `SectionBoxGeometry` | required | Literal canonical geometry; units must match the active document. |
| `apply` | bool | `false` | Preview only unless true. |
| `maxScannedItems` | int | `500000` | Must be `1..500000`; reaching it before traversal finishes marks the result partial. Exact replay stores this value literally. |
| `maxDurationSeconds` | int | `60` | Must be `1..480`; bounds traversal, bounding-box/SAT classification, and visibility planning. Raise it explicitly on loaded workstations. Exact replay stores the literal value and repeats it in the step safety envelope. |
| `previewLimit` | int | `10` | Visibility-change preview limit (revealed or newly hidden items), maximum 50. |
| `countPrunedBranches` | bool | `false` | Include the direct child branch count for pruned subtrees. |
| `revealHiddenInside` | bool | `true` | Default traversal reveals hidden items inside the zone. False keeps fully contained subtree roots visible without walking their descendants; hidden descendants retain their current visibility. |

The complete hierarchy-aware traversal and conservative visibility plan are calculated before any visibility write. Timeout or truncation rejects `apply=true` with `applyRejected=true`, `applyRejectionCode=incomplete_box_traversal`, and no visibility mutation. A genuine geometry classification error rejects apply with `applyRejectionCode=box_classification_errors`. The duration check happens before each remaining traversal/classification/planning unit. If the last unit finishes at or just after the boundary and no work remains, completion wins; a late final stopwatch read does not turn a complete plan into a timeout. The response reports the effective `maxDurationSeconds` and `elapsedMilliseconds`.

The default scan count intentionally equals the 500,000 hard maximum so ordinary federated models are governed by the explicit duration rather than the former 100,000-item truncation. Callers may lower `maxScannedItems` for a stricter deterministic scope; reaching that lower limit still rejects apply atomically.

`scannedItemCount` is the number of nodes actually visited and classified; it is not a claim that every model descendant was enumerated. `prunedSubtreeRootCount` counts readable outside nodes whose descendants were skipped. `prunedDirectChildBranchCount` counts only their immediate skipped child branches; it is `null` unless `countPrunedBranches=true`, because counting requires one extra child enumeration per pruned subtree. The total number of pruned descendants is deliberately unknown because enumerating it would defeat the optimization. Direct classification counts obey `scannedItemCount = intersectingItemCount + outsideItemCount + conservativeUnclassifiedItemCount + structuralContainerItemCount + emptyItemCount`. `wouldHideItemCount` counts explicit visibility targets; hiding a pruned outside parent also hides its unenumerated descendants through Navisworks hierarchy semantics. `wouldChangeVisibilityItemCount` counts only explicit reveal/hide mutations.

`prunedInsideSubtreeCount` counts fully contained subtree roots whose descendants were skipped with `revealHiddenInside=false`, separately from outside pruning. Only a child-presence check is performed on these roots, even with `countPrunedBranches=true`. Containment checks all eight world-AABB corners against the oriented zone, with a 1e-9 tolerance; the default traversal and visibility plan are unchanged.

Genuine unreadable geometry nodes are reported as `conservativeUnclassifiedItemCount`, appear in `preservedUnclassifiedPreview`, and remain visible with their ancestors. Non-geometry invalid-bounds nodes are reported separately as `structuralContainerItemCount` or `emptyItemCount` and do not increment `classificationErrorCount`. Empty leaves appear in `preservedEmptyPreview` up to `previewLimit`, with the same item fields as `preservedUnclassifiedPreview` and `targetHidden` equal to their preserved `wasHidden`; `preservedEmptyPreviewTruncated` indicates omitted rows. Replay never reads or changes the active Section Box and preserves the current selection. Repeated successful apply calls converge on the same explicit parent visibility result; rollback restores only visibility targets actually written, so descendants retain their own prior flags.

All Autodesk `Document`/`ModelItem`/visibility access remains synchronous on the Navisworks UI thread; this implementation deliberately does not use `Task.Run` with Autodesk objects. A long traversal therefore blocks interactive Navisworks work until it completes or reaches its finite duration bound. The 60-second default covers the measured 73,579/111,599-item owner models (about 4–17 seconds) and extrapolates to roughly 25–46 seconds for 500,000 items at their unloaded rates. Contended multi-Navisworks smoke was materially slower, so callers can raise the explicit bound up to 480 seconds; no finite value guarantees completion.

Timeout layers are coordinated as follows. `isolate_by_box` gives HostBridge an effective budget of `maxDurationSeconds + 100` seconds: 90 seconds are reserved after planning for the two synchronous visibility writes, selection restore, redraw, response creation, and rollback if a write throws; 5 seconds cover bridge discovery/setup; and the named-pipe response margin is 5 seconds. Thus the default bridge/nominal-host budgets are 160/155 seconds and the hard-maximum budgets are 580/575 seconds, below the shared 600-second agent dispatcher cap. A client should allow an additional 5-second response margin: at least 165 seconds for the default or `maxDurationSeconds + 105` seconds in general (585 seconds at the hard maximum). The MCP stdio server adds no separate fixed request deadline, but an external MCP client may cancel earlier. Client cancellation cannot safely abort an already-running Navisworks UI callback; use `last_operation_status` after a disconnect or client timeout. Visibility writes are not split by the classification timer: if a Navisworks visibility call throws, the service attempts to restore the captured per-item visibility state, but forced process termination or an external client disconnect cannot make that synchronous Autodesk transaction universally atomic.

For Scenario Library exact replay: call `get_current_section_box` before authoring, preview/apply `isolate_by_box`, then save only `isolate_by_box` with the returned `box`, chosen `maxScannedItems`, and chosen `maxDurationSeconds` embedded as literals. The step safety envelope must repeat the same `maxDurationSeconds`; both the literal argument and safety value participate in the canonical fingerprint. Runtime references and argument/safety mismatches are rejected. Do not store capture, `$stepResult`, match handles, selection dependencies, or a fallback to the current Section Box. `get_current_section_box` is intentionally absent from the scenario allowlist; `isolate_by_box` is an allowlisted mutating tool with `apply`.

## `markup_selection`

Creates saved viewpoints with persistent `rectangle`, `target`, `arrow`, or `hatch` marks around hybrid groups of the current selection, as described in `docs/MTR_MARKUP_WORKFLOW.md`. These parameters extend that contract:

Like `create_viewpoint`, `name` is a leaf label: only outer whitespace is trimmed;
literal `/`, `\` and internal spaces are preserved. Only `folderPath` selects
folders. Name-based overwrite matches exact sibling labels case-insensitively;
ambiguous folders or labels fail with `saved_item_ambiguous`, including in preview.
A label occupied by another item type fails with `schema_violation` on overwrite.
Missing names may be created with `overwrite=true`; no sanitized twin is matched.

Optional `itemId` (prefer `stableItemId` when available) selects one existing `SavedViewpoint` from a fresh
`list_saved_viewpoints` listing (`includeItemIds=true`). Supply its exact `name`
and `folderPath` (`parentPath` from the listing), `overwrite=true`, and a plan
producing exactly one cluster. This permits duplicate labels. Missing/stale IDs
fail with `saved_viewpoint_not_found`; wrong types, mismatching names/parents,
missing overwrite or multiple clusters fail with `schema_violation`, even in
preview. This mode never creates folders, appends a view or resolves by name.
Apply uses the native update on that existing item to retain identity and stored
appearance/visibility overrides while updating camera, sectioning and redlines.
After a single view is saved, the response returns its actual `path`, `folderPath`,
`name`, `itemId` and optional `stableItemId`. IDs are absent for preview or multiple clusters.

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `worldBoxes` | array of `{min, max}` | `[]` | Optional explicit world boxes to mark in addition to the selection, for example a place a drawing says a pipe should occupy while the model has nothing there. Each `min`/`max` is an `{x, y, z}` point in raw global coordinates of the active document's native units, exactly like `find_items_by_bbox`; no local-origin, grid, rotation, or unit transform is applied. All six values of every box must be finite and each `min` component must not exceed its `max` component, otherwise `schema_violation`. |
| `preserveSectioning` | bool | `false` | With `autoTopView=true`, keep the current section box or section planes while applying the top camera. The default switches sectioning off. With `autoTopView=false`, sectioning is preserved regardless of this flag. |
| `minScreenRadiusPixels` | int | `8` | Minimum screen radius per axis (1–200 px) for `worldBoxes` with `autoTopView=false`. Use `2` for small exact-point marks. Independent of `minMarkSizeMm` and the deprecated `minRadiusPixels` alias; top/selection sizing stays unchanged. |
| `labelText` | string | `""` | Optional native `RedlineText` above each projected mark, including selection groups and world boxes. Null or empty disables labels. Maximum 256 UTF-16 code units; nonblank single-line Unicode (including Cyrillic), with no control characters, Unicode line/paragraph separators or unpaired surrogates. Invalid text fails with `schema_violation` before effects, even in dry-run. Quotes and backslashes are JSON-escaped; text is otherwise preserved verbatim. |

Labels use the mark's color and thickness, with an origin just above its upper-left corner.
They do not change shapes, arrows, grouping or numbering; `markStyle=target` still works with `arrowCallout=false`.
The response echoes enabled `labelText` (`label_text` on the wire). Applied labels report `labelCount`
(`label_count`): the total number of native `RedlineText` entries whose text exactly matches the request,
read from the actual active view after saving each cluster. A missing, extra or mismatched native text
entry produces an explicit warning with expected, native and matching counts. Unavailable or malformed
readback makes the total null with a warning; preview and disabled labels also leave the count null.
This readback does **not** establish that saved text survives viewpoint reactivation.
Technical acceptance is offline; runtime and persistence verification remain deferred to L3 (#389 stays open).

Rules for `worldBoxes`:

- Each world box becomes its own mark in the requested `markStyle`, with the same color, thickness, padding, and hatch settings as item marks. A world box is never merged with item groups or with other world boxes, regardless of `markSoloMinSizeMm` and `markMergeGapMm`.
- World boxes require `clusterBy=none` (an empty `clusterBy` without a positive legacy `clusterMaxDistanceMm` also resolves to `none`); any other effective clustering mode is a `schema_violation`. A plan with no selected items reports `clusterBy=none`.
- With `autoTopView=false`, world boxes use the active view's official perspective/orthographic projection and pixel-to-redline conversion, including its actual aspect. Camera and sectioning are preserved; `fitToSelection` is ignored and reported as `false` (with a warning if requested). There is no camera fit before projection.
- Zero extent on any or all axes is valid: `min=max` marks an exact world point. The projected corner envelope, padding and minimum pixel radius determine the mark; perspective boxes use the envelope center rather than the projected 3D center.
- Current-view boxes wholly outside the frame or touching/crossing/behind the camera plane are skipped with warnings. Marks crossing the frame are retained at their original coordinates with a warning, never clamped into the frame. If no marks remain, apply fails with projection reasons instead of saving an empty viewpoint; preview still returns the projection report.
- With `worldBoxes` present the selection may be empty: `selectedItemCount=0` is valid instead of `no_selection`. An empty selection produces exactly one viewpoint named `name`, marked only with the world boxes.
- In top-view mode, camera fit with `fitMarginFactor` covers the union of the selection cluster bounds and all world boxes.
- Box marks count in `markCount` and `soloMarkCount`; a box that cannot be projected into the active camera counts in `skippedItemCount`.

With nonempty `worldBoxes` and `autoTopView=false`, preview and successful apply return
`worldBoxProjections` (wire DTO: `world_box_projections`). Other modes leave it null.
Preview computes the same geometry against the current camera without setting redlines,
changing the camera/selection/sectioning, creating folders, or saving a viewpoint.
Preview leaves the existing applied mark counts unset. Apply reports the geometry used
to create the marks. Neither mode exports an image; visibility is geometric, without occlusion or section clipping.

The report contains actual active `viewportWidth`/`viewportHeight` in pixels,
`totalCount`, and `entries` for the first 100 inputs, including skipped inputs, in input order.
`truncated=true` explicitly means later inputs are omitted from the report only; all inputs still render normally.
Each entry has zero-based `sourceIndex`, `isPoint` (all three world extents zero), `status`,
nullable `offFrame`/`crossesFrame`, `skippedReason`, `pixelBounds`, `markPixelBounds`,
`arrowTailPixels`, and `arrowTipPixels` (snake_case on the wire).
Pixel origin is the viewport's top-left, X increases right and Y down; units are viewport pixels,
independent of model units or exported PNG dimensions. Bounds are `[left, top, right, bottom]`:
`pixelBounds` is the finite projected corner envelope, even for wholly outside inputs;
`markPixelBounds` includes padding/minimum radius and the integer rounding used by pixel-to-redline conversion.
`offFrame=true` means the projected box misses the frame and is skipped. `crossesFrame` includes
the rounded mark, target crosshair and emitted arrow strokes, without clamping.
Statuses are `projected`, `crossing_frame`, `outside_frame`, `behind_or_camera_plane_crossing`,
`projection_unavailable`, `coordinate_range`, or `conversion_unavailable`.
Skipped entries carry a reason; unavailable coordinates/visibility remain null rather than estimated.
Arrow endpoints are `[x,y]` converted from the actual emitted shaft; null means no arrow was emitted
or its pixel conversion was unavailable. `markPixelBounds` describes the sizing envelope even for arrow-only style.
Preview reports are camera/viewport snapshots; a later apply after either changes can differ.

## `section_box_viewpoint`

Creates saved viewpoints with a section box around each selection cluster plus `boxOffsetMm` context. Optional persistent markup is projected after applying the camera and clipping box. Defaults to dry-run and never hides or isolates model items.

Leaf-name, folder and overwrite rules match `markup_selection`, including literal
slashes and rejection of ambiguous overwrite in preview. A single saved view
returns its actual `path`, `folderPath`, `name` and positional `itemId`.
Explicit `itemId` targeting is available only on `markup_selection`.

Optional `boxFaceOffsetsMm` sets `top` (+Z), `bottom` (-Z), `north` (+Y), `south` (-Y), `east` (+X), and `west` (-X) independently in document axes. Null faces use `boxOffsetMm`; nonnegative values expand the cluster side in millimeters. A value of `-1` opens that face to the model extent (or the cluster extent if unavailable), plus `boxOffsetMm`, never inside the cluster. Other negative or nonfinite values fail with `schema_violation`, including on dry-run. The camera still fits the closed cluster box expanded by `boxOffsetMm`.

| Parameter | Type | Default | Notes |
| --- | --- | --- | --- |
| `camera` | string | `iso` | `iso`, `top`, `north`, `south`, `east`, or `west`; orthographic and fitted to each cluster box. North places the camera north of the box looking south (+Y to -Y); south looks north, east looks west (+X to -X), west looks east, and top looks down from +Z. ISO retains the existing diagonal view. |

Camera names are trimmed and case-insensitive; null or blank selects `iso`. Invalid names fail with `schema_violation` and `camera must be iso, top, north, south, east or west.` before changing the document, including on dry-run.

## `match_handle_items`

Pages through the items behind one `find_items`/`find_items_by_bbox` match
handle without searching again and without changing the selection, visibility,
or the camera. Use it when a match holds more items than the 20-row preview
shows. It is read-only, has no `apply` parameter, and is available in
read-only mode.

| Input | Type | Default | Meaning |
|---|---|---:|---|
| `matchHandle` | string | required | Opaque match handle returned by `find_items` or `find_items_by_bbox`. Runtime-only; never persist it in a scenario. |
| `offset` | int | `0` | Zero-based index of the first item to return. Negative values are treated as 0. |
| `limit` | int | `500` | Maximum items to return, `1..5000`. Out-of-range values are clamped, and the applied limit is echoed back. |
| `includePaths` | bool | `true` | Include each item's full root-to-item path joined with `' / '`. Set `false` for names only on a large page. |
| `includeSourceFiles` | bool | `false` | Include each item's source file. Defaults off because reading it walks the item's ancestors. |

The response reports `matchHandle`, `totalItemCount` (every item the handle
holds, not just the preview), the applied `offset` and `limit`,
`returnedItemCount`, `nextOffset`, and `hasMore`. Each item in `items[]`
carries `index`, `displayName`, `classDisplayName`, `path`, and `sourceFile`;
`path` and `sourceFile` are empty strings when their include flag is `false`,
never null. `sourceFile` is the nearest file node at or above the item: under
an `.rvm` appended to an `.nwd` it is the `.rvm`.

`totalItemCount` is what the handle holds, which is what the search returned,
not what it matched. `find_items_by_bbox` keeps at most `maxResults` (up to
10000) and says so with `resultsTruncated`, while its `matchedItemCount` counts
every match; on the NVK5 model a zone matched 69,277 items and its handle held
10,000. Narrow the zone or the conditions to reach the rest.

Paging follows one rule: keep passing `nextOffset` back as `offset` until
`hasMore` is `false`. `items[i].index == offset + i`, so pages splice in the
handle's own order and cannot be reassembled wrongly. An `offset` at or past
`totalItemCount` is an empty page (`returnedItemCount=0`, `hasMore=false`),
not an error. A page also stops early, with `sizeLimited=true`, once its items
reach 3 MiB, below the 4 MiB pipe frame; `returnedItemCount`, `nextOffset` and
`hasMore` then describe the rows actually returned, so the rule above still
holds. A whole match is covered exactly once by walking
`nextOffset` pages; `limit=1` walks one item at a time.

The handle is resolved against the same session store the search tools wrote:
no second search runs, and no new handle is issued. A blank `matchHandle` is
a `schema_violation`. A stale or unknown handle fails with
`stale_match_reference` and the reason — expired after idle, evicted from the
100 most recently used handles, cleared on a document change, or never issued
by this host — instead of an empty list. Re-run `find_items` or
`find_items_by_bbox` and retry with the fresh handle.

## Transfer tool path policy

`transfer_clash_tests(rootsOnly=true)` opts each call into explicit root binding,
including transfers from `sourceFilePath` via the hidden runner, open instances,
and JSON imports. The entire explicit reference `path` must equal a unique
target model root display name (ordinal ignore case). Source GUIDs and ElementIds
are ignored in this mode, including recycled identifiers. Children are never
visited; GUID, name-only and global-index fallbacks are disabled. Missing paths,
child paths and duplicate root names remain unresolved. A test with unresolved
explicit items or a truncated explicit side is reported as `blocked` and cannot
be created or overwritten. Dry-run and deadline budgets still apply. Search/Selection
Set handling and the default `rootsOnly=false` matcher are unchanged.

With `conflictPolicy=overwrite`, set and clash-test transfers never replace a working
item with an empty one. When the source has references but none of them is found in
the target (a static set's items, a search set's explicit or set scope, or either side of
a clash test), the item is reported as `blocked` with a warning, counts as failed,
and the existing one stays unchanged. A search set whose scope was to come from a later
set of the same package, which then failed, is restored and reported as `rolled_back`.
A partial match still overwrites and reports
the missing references; a source that is empty itself still overwrites. When a dry-run
index runs out of its budget the outcome is not predicted as `blocked`.

`transfer_saved_viewpoints`, `transfer_selection_sets`, `transfer_clash_tests`,
and `transfer_project_data` enforce a single path policy across `sourceFilePath`,
`exportPath`, and `importPath`:

- Every path must be a fully qualified local Windows path (`Path.IsPathFullyQualified`);
  device/NT prefixes (`\\?\`, `\\.\`, `\??\`) and UNC network paths (`\\server\share\...`,
  `//server/share/...`) are refused by default.
- Set `NAVISHELPER_TRANSFER_ALLOW_UNC=1` (or `true`) to opt in to UNC
  paths for transfer tools.
- `importPath` and `exportPath` must use the `.json` extension.
- `sourceFilePath` must point to an existing `.nwd`, `.nwf`, or `.nwc` file.

