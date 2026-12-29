# NavisHelper MCP Distribution Plan

This document defines the practical path for giving users MCP access independently from the WPF form.

## Deliverables

The user-facing distribution should have two installable parts:

- `NavisHelper.bundle`: Autodesk ApplicationPlugin bundle loaded by Navisworks. This contains the in-process host bridge and Navisworks API access.
- `NavisHelper.Contracts.dll`: shared command contract assembly deployed both with the Navisworks bundle and with the MCP server.
- `NavisHelper.McpServer`: standalone MCP stdio server used by Claude, Codex, Cursor, or another MCP-capable agent.
- `NavisHelper.McpConfigurator`: Windows helper that detects supported MCP clients and idempotently adds/updates the `navishelper` server entry.
- `docs/prompts/SETUP_PROMPT.md` and `docs/prompts/UPDATE_PROMPT.md`: copy-ready AI-agent instructions for installing/updating the MCP server and refreshing client config.

The MCP server is not a replacement for Navisworks. It connects to a running Navisworks process through the local host bridge.

## Publish Command

Full package with bundle + MCP server:

```powershell
powershell -ExecutionPolicy Bypass -File tools\package_distribution.ps1
```

Self-contained full package:

```powershell
powershell -ExecutionPolicy Bypass -File tools\package_distribution.ps1 -SelfContained
```

Output:

- `artifacts\distribution\NavisHelper-full-win-x64-framework-dependent-<timestamp>`
- `artifacts\distribution\NavisHelper-full-win-x64-framework-dependent-<timestamp>.zip`

The ZIP package contains `Install-NavisHelperBundle.ps1`. It always installs for the current user without administrator rights:

```powershell
powershell -ExecutionPolicy Bypass -File .\Install-NavisHelperBundle.ps1 -ConfigureMcp
```

That script installs the Autodesk bundle to `%APPDATA%\Autodesk\ApplicationPlugins\NavisHelper.bundle` and runs `McpConfigurator --install-server` with an explicit `--install-root "%LOCALAPPDATA%\NavisHelper"`. The MCP runtime goes into `versions\<version>-<treehash8>` behind the `McpServer` junction. Optional client configuration and detection use `%LOCALAPPDATA%\NavisHelper\McpServer\NavisHelper.McpServer.exe`, also printed as `MCP client path:`. Existing stdio processes remain on their previous version until their MCP client restarts or reloads.

`package_distribution.ps1` runs `scripts\test_package_install.ps1` against the final ZIP. The smoke covers fresh installation behind the junction and the `MCP client path:` line, same-version target reuse, preservation of older and package-version `McpServer-<version>` directories, migration of a legacy real `McpServer` directory with its files kept, and non-zero installer exit with that directory untouched while a legacy server runs. The smoke skips while Navisworks is running; CI exercises it on a clean worker.

`-SkipBuild` requires `artifacts/plugin-matrix.json` from a successful full package build at the same commit, with all 12 plugin DLL hashes unchanged. Otherwise run without `-SkipBuild`. The receipt is included in the manifest; CI's marked placeholder receipt is accepted only for `ci-package-smoke` on GitHub Actions.

When a legacy NavisHelper bundle or installation root is present under `ProgramData` or `Program Files`, the ZIP script and EXE installer stop before copying files. NavisHelper supports per-user installation only. Remove the legacy paths from elevated PowerShell with `tools\remove_machinewide_bundle.ps1 -Force`, then run the installer again.

`-ConfigureMcp` writes MCP config for the Windows profile that runs the script.

For local developer verification after a build, use `tools\install_local_bundle.ps1` from the repository instead of manually copying files into Autodesk folders. It installs only to `%APPDATA%\Autodesk\ApplicationPlugins\NavisHelper.bundle` and does not require admin rights. Remove any legacy system-wide copy before installing.

For local MCP server verification, build both the server and configurator in Release, then use `tools\install_local_mcp_server.ps1`. It invokes the built configurator's `--install-server` on `NavisHelper.McpServer\bin\Release\net10.0` and prints its JSON result. Missing builds and failed installation produce explicit errors. `-Source` overrides the server source; `-Destination` becomes `--install-root`, restricted to `%LOCALAPPDATA%\NavisHelper` and its subdirectories. Activation validation is mandatory; `-SkipVersionCheck` is removed. See [Version store commands](#version-store-commands) for layout and activation behavior.

## Windows Installer

The first user-facing installer target is Inno Setup:

```powershell
powershell -ExecutionPolicy Bypass -File tools\build_installer.ps1 -AppVersion 2.51.0.0
```

This script:

- builds a full distribution package;
- packages `NavisHelper.mcpb` from the distribution's MCP server and compiles `installer\NavisHelper.iss`;
- installs the Autodesk bundle into `%APPDATA%\Autodesk\ApplicationPlugins\NavisHelper.bundle`;
- stages MCP binaries in `{app}\McpServerPayload` and activates them through `McpConfigurator --install-server` in the selected installation root;
- offers a checked Finish-page action to connect detected AI apps for the current user, excluding Claude Desktop;
- installs `NavisHelper.mcpb` in `{app}\ClaudeDesktop`; the `NavisHelper extension for Claude Desktop` Start-menu shortcut opens that folder for installation through Settings → Desktop app → Extensions → Manage → Advanced settings → Install Extension….

The plugin and MCP binaries are fully installed even if the user clears that action. When checked, it runs `McpConfigurator --configure --clients claude-code,codex,cursor,opencode,kimi,zcode,antigravity,deepseek,qwen` without `--create-missing`: it may create or update a config file inside each detected client's existing user directory, while missing client applications and their config roots are skipped. Claude Desktop uses the bundled `.mcpb` extension instead. The same explicit client list is available later from the `Connect NavisHelper to AI apps` Start-menu shortcut. Creating missing client config roots requires this deliberate manual command:

```powershell
& "$env:LOCALAPPDATA\NavisHelper\McpConfigurator\NavisHelper.McpConfigurator.exe" --configure --clients all --create-missing
```

Inno Setup 6 must be installed on the release machine. Longer term, a WiX/MSI package is still the better enterprise target, but Inno is the fastest native Windows `.exe` path for the first external users.

The Inno uninstaller removes the `McpServer` junction itself before deleting `{app}\versions`, removes `{app}\ClaudeDesktop`, keeps the existing client-removal command, and removes `%APPDATA%\Autodesk\ApplicationPlugins\NavisHelper.bundle` wholesale. Do not place user-edited files inside that bundle directory.

Release-quality installer requirements:

- make install/update/uninstall behavior explicit and repeatable;
- keep MCP binaries outside the Autodesk bundle so user configuration and plugin deployment stay separable;
- refuse to replace the bundle while Navisworks is running, because loaded plugin assemblies cannot be reliably refreshed in place;
- detect or clearly report missing .NET runtime prerequisites;
- validate that Navisworks 2024, 2025, 2026, and 2027 bundle contents are present when packaging a full release;
- run `McpConfigurator --detect` or equivalent validation after packaging so supported clients point at the packaged server;
- keep the installer script small enough to maintain, with product/version paths centralized in build scripts instead of duplicated across docs and Inno code.

## MCP Server Only

Framework-dependent package:

```powershell
powershell -ExecutionPolicy Bypass -File tools\publish_mcp_server.ps1
```

Self-contained package:

```powershell
powershell -ExecutionPolicy Bypass -File tools\publish_mcp_server.ps1 -SelfContained
```

Output:

- `artifacts\mcp-server\NavisHelper.McpServer-win-x64-framework-dependent`
- `artifacts\mcp-server\NavisHelper.McpServer-win-x64-framework-dependent.zip`

## Claude Desktop extension (.mcpb)

Claude Desktop was observed on 2026-10-12 rewriting `claude_desktop_config.json`
on restart and dropping the server entry written by `McpConfigurator`. Desktop
extensions (`.mcpb`) provide the supported local-server installation path.

With Python 3.10 or later, package the framework-dependent output from
`tools/publish_mcp_server.ps1`:

```powershell
python scripts/build_mcpb.py --server-dir artifacts/mcp-server/NavisHelper.McpServer-win-x64-framework-dependent --output artifacts/NavisHelper.mcpb
```

Alternatively, pass `--server-dir NavisHelper.McpServer/bin/Release/net10.0`
after building the server. The builder uses the server project's `<Version>`
unless `--version a.b.c.d` is supplied: `a.b.c.0` becomes `a.b.c`, and a nonzero
revision becomes SemVer build metadata (`a.b.c+d`). It includes the server tree,
icon and manifest in a deterministic archive and replaces the output atomically.

The framework-dependent server needs the **.NET 10 runtime** on Windows. Open the
`.mcpb` in Claude Desktop to install it under **Settings > Extensions**. Configure
read-only mode and the tool profile there (`all` by default; `core` or server
tool set names are also supported). The bundled server is a separate copy from
`%LOCALAPPDATA%\NavisHelper\McpServer` junction; update the extension by building
and installing a new bundle. Navisworks still needs its NavisHelper plugin.

CI runs the fixture-only acceptance tests with
`python -m unittest scripts.tests.test_build_mcpb`; no .NET build is needed for them.

## Client Config

### Version store commands

The installer and developer script use the configurator to manage server copies:

```powershell
.\McpConfigurator\NavisHelper.McpConfigurator.exe --install-server <sourceDir> [--install-root <dir>]
.\McpConfigurator\NavisHelper.McpConfigurator.exe --rollback-server [--install-root <dir>]
.\McpConfigurator\NavisHelper.McpConfigurator.exe --prune-servers [--install-root <dir>]
```

The default root is `%LOCALAPPDATA%\NavisHelper`. Copies live in
`versions\<version>-<sha8>`; the version comes from the server dependency manifest
and `sha8` from SHA-256 of the whole server tree. The hash covers sorted,
case-preserving relative file paths and their content hashes, excluding empty
directories and rejecting reparse points within the tree. Installation copies
the complete source tree, reuses an existing version only if its tree still
matches its name (otherwise it puts an intact copy in its place, or stops without
changing anything while a running server holds the files), and checks
stdio initialization and a nonempty tool list within 30 seconds before activating
the `McpServer` directory junction.
Client configuration uses the stable path
`%LOCALAPPDATA%\NavisHelper\McpServer\NavisHelper.McpServer.exe`.
The installer stages files in `{app}\McpServerPayload`, then runs
`--install-server "{app}\McpServerPayload" --install-root "{app}"` at `ssPostInstall`,
hidden and waiting for completion, including in smoke builds. Only a successful
exit deletes the payload; failure displays a localized English/Russian error and
retains it for retry. Finish-page configuration and Start-menu shortcuts keep the
stable junction path. Existing stdio processes keep their loaded version until
the MCP client restarts or reloads.
The ZIP package also installs through `--install-server` with an explicit
`--install-root` and uses the same stable junction path for client configuration
and detection. Old `McpServer-<version>` directories are preserved.
A failed health check removes only a newly copied version and leaves activation
unchanged. A legacy real `McpServer` directory is moved into the version store;
if that move is blocked, close MCP clients and retry.

`versions\state.json` retains current and previous targets. Rollback checks the
previous server and swaps those targets; reinstalling the active version keeps
the previous target. Pruning preserves current, previous, and copies containing
a running executable. A server launched through a junction, or an inaccessible
server executable, conservatively prevents pruning because its loaded version
cannot be established. Close MCP clients to prune those copies. Run one store
operation at a time. Commands print one JSON line per result and return nonzero
on failure. The health check starts and kills its own probe process; it does not
test connectivity to a live Navisworks host.

The package contains `mcp-client-config.example.json`:

```json
{
  "mcpServers": {
    "navishelper": {
      "command": "<INSTALL_DIR>\\NavisHelper.McpServer.exe",
      "args": []
    }
  }
}
```

Replace `<INSTALL_DIR>` with the real folder where the MCP server was unpacked.
When editing JSON manually, use escaped Windows backslashes, for example `C:\\Tools\\NavisHelper\\McpServer\\NavisHelper.McpServer.exe`.

The repository README also exposes Cursor/VS Code MCP install buttons. If using per-user ZIP/package install, configure clients to this server path:

`%LOCALAPPDATA%\NavisHelper\McpServer\NavisHelper.McpServer.exe`

The package should include [MCP_TOOL_CONTRACTS.md](MCP_TOOL_CONTRACTS.md) so MCP clients can inspect stable input/output fields without reading C# DTOs.

Those buttons are config shortcuts only. For a fresh machine, users should run the AI-agent install prompt or installer first so the executable and Navisworks bundle exist.

The package also contains `McpConfigurator\NavisHelper.McpConfigurator.exe`.
It supports:

- `claude-desktop`: `%APPDATA%\Claude\claude_desktop_config.json`, `mcpServers`.
- `claude-code`: native `claude mcp add --scope user`.
- `codex`: `%USERPROFILE%\.codex\config.toml`, or `config.toml` in `CODEX_HOME` when it is set to a full path; `[mcp_servers.navishelper]`. Removal also cleans the first file, where versions up to 2.49 always wrote.
- `cursor`: `%USERPROFILE%\.cursor\mcp.json`, `mcpServers`.
- `opencode`: `OPENCODE_CONFIG` override, otherwise the first existing of `%USERPROFILE%\.config\opencode\opencode.json`,
  `%USERPROFILE%\.config\opencode\opencode.jsonc`, `%APPDATA%\OpenCode\opencode.json`; new configs use the standard `.config` JSON path, `mcp`.
  Configs with comments can be inspected but must be edited manually.
- `kimi`: `%USERPROFILE%\.kimi-code\mcp.json`, `mcpServers`.
- `zcode`: `%USERPROFILE%\.zcode\cli\config.json`, `mcp.servers`.
- `antigravity`: `%USERPROFILE%\.gemini\config\mcp_config.json`, `mcpServers` (detected via `%USERPROFILE%\.gemini\antigravity`).
- `deepseek`: `%USERPROFILE%\.dsh\profiles\desktop\cordis.patch.yml`, MCP patch entry under `config.servers`.
- `qwen`: `%USERPROFILE%\.qwen\settings.json`, `mcpServers`.

Usage:

```powershell
.\McpConfigurator\NavisHelper.McpConfigurator.exe --detect
.\McpConfigurator\NavisHelper.McpConfigurator.exe --configure --clients all
.\McpConfigurator\NavisHelper.McpConfigurator.exe --configure --clients all --create-missing
.\McpConfigurator\NavisHelper.McpConfigurator.exe --configure --clients claude-desktop,cursor,opencode --dry-run
```

File-based adapters skip missing client config roots by default. Pass `--create-missing` when first-run client config directories should be created for the current Windows user. File-based adapters create a `.bak_navishelper_yyyyMMdd_HHmmss_fff` backup before writing.

Most MCP clients load server definitions at process or session startup. After `McpConfigurator` changes a client config, restart the client or use its MCP reload command before expecting the `navishelper` tools to appear in a chat.

### Read-only installation diagnostics

Run `NavisHelper.McpConfigurator.exe --doctor --clients codex` (or another single
client ID). Add `--json` for a machine-readable report with `schemaVersion: 1`.
Doctor reads the selected user configuration file, its actual server binding,
and the per-user bundle's four plugin assemblies. It does not resolve project,
managed or session overrides, execute configured commands, change files, or
choose a newer installation folder. Claude Code's CLI-owned configuration is
explicitly unsupported. Text follows the current UI culture (English/Russian);
JSON fields, statuses and action IDs stay invariant.

The report includes assembly versions and SHA256 values, file failures and
version disagreement. Equal versions establish only agreement of the inspected
disk metadata, not identical code or an updated running process. Compare hashes
with a validated package; developers can use the
[installed-bundle drift check](../BUILD_BUNDLE_RULES.md#mcp-сервер-mcp-server-drift).
Direct executable presence is checked; a `dotnet <server.dll>` binding leaves
the launcher unverified. `readiness` remains `unverified` until a separate
`mcp_health_check` is performed in the intended client/host session.

Exit codes: `0` means a recognized binding, present executable and matching
readable disk versions; `1` means a problem or incomplete evidence; `2` means
invalid usage. Neither code `0` nor an inventory row proves live connectivity.
Use exactly one explicit client, and do not combine doctor with other operations.
The report supplies repair, client reload, build verification and existing MCP
diagnostic next actions without performing them.

The `runtime` section adds bounded observations from doctor's own environment:
up to 64 discovery records (32 KiB each) and 64 named MCP server executables.
It reads `NAVISHELPER_INSTANCES_DIR` from that environment or the default per-user
discovery directory; the selected client's environment overrides are not resolved.
The optional `runtime` field is an additive schema-version-1 extension. Relative,
UNC and detected reparse-point discovery paths remain unverified; filesystem
enumeration and process metadata access have no hard time guarantee.
Records are never deleted and missing directories are never created. PID, process
name and start time are checked using the same identity logic as server discovery;
doctor requires start-time evidence, while the server retains legacy compatibility.
Stale, malformed, oversized, inaccessible and truncated evidence remains explicit.
Discovery versions are metadata from records, not fresh host replies. Multiple
hosts remain separate. Document names, logs, raw errors and configuration secrets
are omitted. Server processes are not attributed to the selected client; a matching
executable path does not prove the loaded image is current. Servers hosted through
`dotnet` are outside this process inventory. Runtime observations do not change
the disk-only meaning of exit code `0` or establish readiness. No pipes are opened
and no processes are started, closed or retargeted.

## Verification

With Navisworks running and a model open:

```powershell
python <INSTALL_DIR>\mcp_smoke_test.py --version 2027
```

The smoke test checks:

- host discovery;
- active document/root items;
- selection report;
- CSV/XLSX property export;
- distinct property values;
- color-by-property dry-run;
- clash test listing;
- MCP stdio tool listing.

## Current MCP Tool Surface

Core diagnostics:

- `list_navisworks_hosts`
- `mcp_diagnostics`
- `mcp_recent_calls`
- `mcp_error_contract`
- `mcp_health_check`
- `host_status`

Selection/reporting:

- `selection_status`
- `selection_copy_names`
- `selection_property_report`
- `selection_export_properties`
- `selection_distinct_property_values`
- `selection_color_by_property`
- `dump_subtree_names`
- `start_subtree_names_dump`
- `dump_subtree_names_status`
- `cancel_subtree_names_dump`
- `selected_items_preview`
- `selected_items_ancestry`
- `selected_items_tree`
- `item_properties_by_handle`

Model navigation:

- `active_model_context`
- `list_root_items`
- `find_root_items_by_name`
- `find_items`
- `find_items_by_bbox`
- `select_items`
- `list_saved_viewpoints`
- `saved_viewpoints_export`
- `saved_viewpoints_manage`
- `saved_viewpoints_reorder`
- `activate_saved_viewpoint`
- `list_selection_sets`
- `select_selection_set`
- `create_search_set`
- `selection_sets_manage`
- `selection_sets_reorder`
- `current_viewpoint_info`
- `zoom_to_selection`
- `focus_on_selection`
- `fit_all`

`find_items` property searches should use display category/property names with `dataType`; internal names are fallback-only. The hard per-call limit is exactly one logical query/search; run multiple targets as separate sequential `find_items` calls. For raw global-document spatial search, use `find_items_by_bbox` with `min`/`max` AABB bounds in the active document units; it is read-only and does not transform local/grid coordinates.

Visibility and saved items:

- `hide_unselected`
- `hide_selected`
- `unhide_selected`
- `reveal_selected`
- `isolate_selected`
- `show_all`
- `create_selection_set`
- `create_viewpoint`

Clash Detective:

- `clash_list_tests`
- `clash_list_results`
- `clash_bbox_pair_plan`
- `clash_pair_tests_create`
- `clash_create_matrix_from_selection`
- `clash_generate_report`
- `clash_save_viewpoints`
- `clash_report_status`
- `cancel_clash_report`
- `clash_manage_tests`

## Current Full Package Contents

The full distribution package contains:

- MCP server package;
- MCP configurator package;
- MCP config example;
- NavisHelper bundle installation instructions;
- MCP tool contracts, client guide, command catalog, quickstart, and project README under `docs`;
- versioned bundle DLLs for 2024, 2025, 2026, and 2027;
- `NavisHelper.Contracts.dll` next to every binary that depends on it;
- smoke-test instructions.
