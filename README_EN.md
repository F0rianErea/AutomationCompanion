# AutomationCompanion

**Version 0.8.8 · TIA Portal V21**

**English** · [Français](README_FR.md)

## Install with an AI assistant

Copy this prompt into an assistant with terminal and file access on your Windows computer, such as Codex or Claude Code. For Claude Desktop, use a local assistant to prepare the configuration. The server in this repository uses local `stdio` transport. [Codex documentation](https://learn.chatgpt.com/docs/extend/mcp?surface=cli) · [Claude Code](https://code.claude.com/docs/en/mcp#option-3-add-a-local-stdio-server) · [Claude Desktop](https://modelcontextprotocol.io/docs/develop/connect-local-servers) · [ChatGPT connections](https://help.openai.com/en/articles/12584461-connecting-custom-mcp-servers-in-chatgpt)

```text
Install AutomationCompanion on my Windows computer and configure it in my local MCP client. Carry out the steps you can access.

1. Reuse my clone of https://github.com/F0rianErea/AutomationCompanion.git if it exists. Otherwise, clone the repository into an accessible working directory. Read this README and follow the Installation section.
2. Check for Node.js (22+), then run npm ci in plugins/tia-openness. If Python 3.10+ is available, create the .venv environment and install pidService/requirements.txt. Build the Siemens bridge with npm run build if TIA Portal V21, the Openness DLLs, and the .NET build tools are available. Continue installing the server if an optional requirement is missing.
3. Configure one installation. In Codex, use either the local plugin or the direct MCP entry in this README. In Claude Code or Claude Desktop, register the local tia-openness MCP server over stdio using Node.js and the absolute path to plugins/tia-openness/server.mjs. Preserve the client's other settings and start in read-only mode: use direct MCP without --write. The local plugin manifest enables --write by default.
4. Check the connection by calling hello_world. If TIA Portal is open, check the bridge using tia_list_sessions. Report the steps that succeeded, what still needs testing, and whether a restart is required.
5. If you lack access to the terminal or local MCP client, explain what is blocking installation and provide the commands for the relevant client. Keep the server on the computer without exposing it to the internet.
```

<img src="plugins/tia-openness/assets/logo.png" alt="AutomationCompanion logo" width="96">

AutomationCompanion is a local MCP plugin for industrial automation engineering: offline inspection and modification of **Siemens TIA Portal V21** projects, PLC/PROFINET hardware and AML, SCL, alarms, WinCC Unified, Excel workbooks, and P&ID or electrical schematic knowledge graphs.

The Node.js server communicates with Codex over MCP stdio. It uses a C# bridge for Siemens Openness, ExcelJS for .xlsx workbooks, and Python scripts for PDF extraction and diagram graphs.

## Requirements

| Use case | Requirements |
| --- | --- |
| MCP server and Excel tools | Node.js 22 or later and npm |
| PDF extraction and diagram graphs | Python 3.10 or later. PDF extraction uses PyMuPDF. |
| Siemens Openness tools | Windows, TIA Portal V21 with Openness, an x64 .NET SDK, and the .NET Framework 4.8 Developer Pack to build the bridge |

For the Siemens tools, your Windows account must belong to the local **Siemens TIA Openness** group. TIA Portal may ask you to authorize the bridge the first time it connects.

## Installation

From the repository root, run the following in PowerShell.

```powershell
Set-Location .\plugins\tia-openness
npm.cmd ci

# P&ID tools
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r .\pidService\requirements.txt

# TIA Portal V21 bridge
npm.cmd run build
```

The server uses the Python interpreter in `.venv` when it is available. Set `PYTHON_BIN` to select a different interpreter. Build the Siemens bridge before calling any TIA tools.

### Direct MCP configuration in Codex

Add this block to `config.toml` and update both paths to match your clone. Tools resolve relative paths from `cwd`.

```toml
[mcp_servers.tia-openness-direct]
command = 'node'
args = ['C:\Dev\AutomationCompanion\plugins\tia-openness\server.mjs']
cwd = 'C:\Dev\AutomationCompanion\plugins\tia-openness'
tool_timeout_sec = 100
omit_tools_from = ["direct", "deferred"]
```

Restart your Codex client and call `hello_world` through Code Mode to check the connection. Open TIA Portal and call `tia_list_sessions` to check the Siemens bridge.

### Install as a local plugin

After installing the dependencies and building the bridge, run these commands from the repository root.

```powershell
codex plugin marketplace add .
codex plugin add tia-openness@AutomationCompanion
```

**Important:** the local plugin enables write mode (--write). For read-only operation, use direct MCP without that argument.

Use one installation method to avoid duplicate tools. If the installed copy needs to use the Python environment in your clone, set `PYTHON_BIN` to the absolute path of that Python executable.

### Optional settings

For direct MCP configuration, set these variables under `[mcp_servers.tia-openness-direct.env]`. For a plugin installation, set them in the environment of the process that launches the plugin.

| Variable | Purpose |
| --- | --- |
| `PYTHON_BIN` | Path to the Python interpreter. Install the diagram tools’ dependencies with the same interpreter. |
| `TiaApiDir` | Directory containing the Siemens Openness V21 DLLs for a custom installation. Set it when building the bridge as well. |
| `TIA_BRIDGE_EXE` | Path to an alternative Openness bridge executable. |
| `TIA_OPENNESS_LIBRARY` | Absolute path to the .al21 file for the global library to inventory. Restore .zal21 archives in TIA Portal first. |

## Available tools

### TIA Portal V21

Tools cover inspection and offline engineering. Groups or tools marked `*` require `--write`. Some inspection workflows still write local export, plan or report files.

| Area | MCP tools | Purpose |
| --- | --- | --- |
| Sessions and diagnostics | `tia_doctor`<br>`tia_list_sessions`<br>`tia_open_project_headless`<br>`tia_close_project_headless` | Detect TIA, inspect the bridge, open and close a headless project. |
| PLC inventory and sources | `tia_list_plcs`<br>`tia_list_objects`<br>`tia_read_object`<br>`tia_read_db`<br>`tia_read_block_interface`<br>`tia_list_technology_objects`<br>`tia_read_technology_object`<br>`tia_list_tag_tables`<br>`tia_list_tags`<br>`tia_list_constants`<br>`tia_list_library_objects` | List PLCs, Software Units, blocks, types and data block members; read interfaces, technology objects, tags and constants. |
| Impact and review | `tia_cross_references`<br>`tia_find_in_code`<br>`tia_export_review`<br>`tia_preview_scl_import` | Search source, inspect Siemens cross-references, export selected objects with a hash manifest and preview SCL changes. |
| SCL editing and compilation* | `tia_create_scl_block`<br>`tia_update_scl_block`<br>`tia_backup_scl_block_vci`<br>`tia_compile_scl_block` | Create or update an FB/FC, back up via VCI and compile offline. Updates require the expected source hash and a backup. |
| Hardware and AML | `tia_list_devices`<br>`tia_read_device`<br>`tia_search_hardware_catalog`<br>`tia_inspect_aml`<br>`tia_export_aml`<br>`tia_preview_plc_station` | Inspect devices, I/O ranges, network interfaces, catalog entries, AML structure and station plans; export AML. |
| Hardware configuration* | `tia_create_project_headless`<br>`tia_import_aml`<br>`tia_create_plc_station`<br>`tia_connect_profinet_device`<br>`tia_create_plc_tag_table`<br>`tia_repair_disconnected_et200sp`<br>`tia_compile_plc_station` | Create a headless project or PLC station, import AML, connect PROFINET devices, create tag tables, repair/readdress supported ET200SP IM 155-6 PN BA configurations and compile the station. |
| PLC comments* | `tia_update_plc_tag_comments`<br>`tia_import_plc_tag_comments_from_excel` | Update existing tag comments or import descriptions by PLC address from selected Excel sheets, with validation and readback. |
| WinCC inspection | `tia_list_hmi_devices`<br>`tia_list_hmi_connections`<br>`tia_list_hmi_tag_tables`<br>`tia_list_hmi_tags`<br>`tia_list_hmi_screens`<br>`tia_read_hmi_screen`<br>`tia_read_hmi_script` | Read devices, connections, tags, screens and Unified event scripts; classic WinCC screen reading uses XML where supported. |
| WinCC Unified editing* | `tia_write_hmi_screen`<br>`tia_write_hmi_tag`<br>`tia_write_hmi_script` | Create or modify supported screen elements (text, buttons, output fields), tags and screen/button event JavaScript. |
| Watch tables | `tia_list_watch_tables`<br>`tia_read_watch_table`<br>`tia_export_watch_table`<br>`tia_preview_watch_table_import`<br>`tia_create_watch_table`*<br>`tia_import_watch_table`* | List, read, export and preview offline watch tables; create/import only in write mode. No online monitoring or forcing. |
| Alarm engineering | `tia_list_alarms`<br>`tia_draft_alarm`<br>`tia_validate_alarm`<br>`tia_preview_alarm`<br>`tia_create_alarm_plan`<br>`tia_report_alarm_plan` | Inventory, draft, validate and preview existing PLC alarm texts with typed parameters, languages, codes and test values; create and report a batch plan. |
| Alarm changes* | `tia_apply_alarm`<br>`tia_resume_alarm_plan` | Apply revised texts to existing instances or resume a validated batch on a copy; back up to XLSX and verify. Does not create alarm triggers. |

Start with `hello_world`, then `tia_doctor` and `tia_list_sessions`. Use the correct session PID, project and identifiers returned by inventory tools. For paginated source, continue with `nextOffset` and verify that `sha256` remains stable.

### Excel

| Tool | Purpose |
| --- | --- |
| `describe_sheet` | Identifies a worksheet’s used range, headers, units, and tables. |
| `search_rows` | Searches a column with `exact` or `contains` matching and supports pagination. |
| `lookup_rows` | Looks up multiple exact values and reports missing entries and duplicates. |
| `compare_tables` | Compares two worksheets or workbooks by key column and reports additions, removals, and changed values. |
| `get_instrument` | Looks up an instrument tag in the LCA, then finds the parameters for its type in the LP. |

For `get_instrument`, pass `repere` and two sources, `lca` and `lp`. Each source takes a `filePath` and optional `sheet` and `headerRow` fields. The default column names are `Repère` and `Type capteur`. Use `repereColumn` and `typeColumn` if your workbooks use different headers.

```json
{
  "repere": "PT101",
  "lca": { "filePath": "C:/Donnees/LCA.xlsx", "sheet": "Instruments" },
  "lp": { "filePath": "C:/Donnees/LP.xlsx", "sheet": "Paramètres" }
}
```

The [Excel tool catalog](Catalogue_fonctions_MCP_Excel.pdf) also describes proposed features. The table above lists the Excel tools currently exposed by the server.

### P&ID

| Tool | Purpose |
| --- | --- |
| `extraire_vecteurs_pdf` | Exports vector paths and text from a PDF to JSON. |
| `construire_graph_connaissance` | Builds a graph from the vector JSON and a configuration that identifies components, ports, and connections. |
| `recuperer_donnees_graph` | Looks up a component by its exact tag or identifier. |
| `recuperer_voisins_graph` | Returns the components directly connected to a given component and the relationships between them. |
| `recuperer_chemin_graph` | Finds the shortest connection path between two components. |
| `recuperer_connexions_graph` | Follows junctions and groups connections by port and network. |

Run `extraire_vecteurs_pdf` with `pdfPath` and `outputPath`. To build the graph, provide `vectorsPath`, `configPath`, and `outputPath`. The configuration contains `schema_version` (currently `1`), `scope`, `nodes`, and `routes`. Each node needs at least `id`, `kind`, `page` (sheet number), and `ports`. Each route has an `id` and connects two `[id, port]` pairs using `from` and `to`. A route also specifies `network`, `page`, two points (`from_point` and `to_point`), a routing corridor (`bbox`), and a stroke style (`style`, with `rgb` and `width_pt`). Coordinates are in PDF points. Use `graphPath` and `tag` to query the completed graph.

Neighbor, path, and connection queries accept a `network` filter. A path query also requires `target`. Connection queries accept an optional `port` filter.

## Skills and guided workflows

Skills provide the assistant with procedures, checks and verification criteria; they are not additional MCP tools.

| Skill | Purpose |
| --- | --- |
| [diagnostiquer-tia-openness](plugins/tia-openness/skills/diagnostiquer-tia-openness/SKILL.md) | Diagnose the bridge and exposed tools. |
| [modifier-scl-tia](plugins/tia-openness/skills/modifier-scl-tia/SKILL.md) | Preview, back up, edit, compile and read back SCL. |
| [evaluer-impact-plc](plugins/tia-openness/skills/evaluer-impact-plc/SKILL.md) | Assess dependencies and affected callers. |
| [revoir-modification-plc](plugins/tia-openness/skills/revoir-modification-plc/SKILL.md) | Review exports, differences and evidence. |
| [verifier-intervention-tia](plugins/tia-openness/skills/verifier-intervention-tia/SKILL.md) | Verify the scope and actual results of an intervention. |
| [tester-logique-plc](plugins/tia-openness/skills/tester-logique-plc/SKILL.md) | Define unit/regression test cases and use a test block with compatible PLCSIM where available. |
| [integrer-station-et200sp](plugins/tia-openness/skills/integrer-station-et200sp/SKILL.md) | Validate addressing, integrate hardware and import I/O descriptions from Excel. |
| [executer-plan-alarmes-tia](plugins/tia-openness/skills/executer-plan-alarmes-tia/SKILL.md) | Prepare, resume and verify alarm text batches on a copy. |
| [concevoir-projet-tia-depuis-pid](plugins/tia-openness/skills/concevoir-projet-tia-depuis-pid/SKILL.md) | Plan a TIA project using P&IDs and engineering files; validate AML before building PLC and HMI. |
| [lire-projet-see-electrical](plugins/tia-openness/skills/lire-projet-see-electrical/lire-projet-see-electrical/SKILL.md) | Read stable SQLite SEE Electrical Expert exports without modifying the source; extract sheets, BOM, terminals, I/O and graphs. |

The SEE Electrical skill uses a standalone read-only Python 3.9+ script; it does not edit the SEE project or wiring. PLCSIM tests require a compatible environment and actual execution before assertions can be reported as passed.

## Access modes and safety

The direct server does not expose TIA modification tools by default. To enable them, add `--write` to the server arguments:

```toml
[mcp_servers.tia-openness-direct]
command = 'node'
args = ['C:\Dev\AutomationCompanion\plugins\tia-openness\server.mjs', '--write']
cwd = 'C:\Dev\AutomationCompanion\plugins\tia-openness'
tool_timeout_sec = 180
```

**Important:** the local plugin's `mcp.json` manifest in version 0.8.8 already includes `--write`. For a read-only installation, prefer direct MCP configuration without that argument. The former `TIA_OPENNESS_WRITE` environment variable is no longer used by the current server. Client permissions and TIA authorization still apply.

- Work on an identified offline TIA project copy, never on a production installation.
- Validate the plan and references before hardware, SCL, WinCC or alarm changes. Previews do not replace Siemens compilation.
- For SCL, use one complete FB/FC source, exact identifiers, a current hash and a VCI backup for updates; use optimized access inside a Software Unit.
- For alarms, preserve existing triggers and fields; verify codes, languages and backups. Batch plans may save the copy incrementally.
- Explicitly save changes where the tool does not save; use `tia_close_project_headless` with `save: true` for bridge-managed sessions, then reopen and read back. After interruption, check actual state before resuming.
- These MCP tools do not provide CPU downloads, online forcing or safety validation.

## Repository layout

```text
.agents/plugins/marketplace.json   Project-level Codex marketplace
plugins/tia-openness/
  assets/                         Plugin logo
  bridge/                         C# bridge and .NET Framework project
  ExcelService/                   Workbook reading and comparison
  pidService/                     PDF extraction and graph queries
  skills/                         Guided engineering workflows
  tests/                          Node.js tests and TIA copy test campaigns
  scl-validation.mjs              Local SCL source validation
  alarm-authoring.mjs             Alarm text drafting and validation
  alarm-plan.mjs                  Alarm plan execution and verification
  server.mjs                      MCP server and tool registrations
  mcp.json                        MCP server configuration for the plugin
  package-lock.json                Node.js dependency versions
```

Installed dependencies, build outputs, working spreadsheets, and project P&IDs stay local. Use synthetic or anonymized data when sharing examples.

## Quick checks

From `plugins/tia-openness`, run the following commands.

```powershell
npm.cmd test
node --check .\server.mjs
node --check .\ExcelService\ExcelService.js
.\.venv\Scripts\python.exe .\pidService\graph.py --help
.\.venv\Scripts\python.exe -m pip check
```

Then check that `hello_world` responds through Code Mode. To verify Siemens access, open a test project and call `tia_list_sessions` followed by `tia_list_plcs`.

Local tests (npm.cmd test) do not launch TIA. The test:integration, test:review and test:alarm-plan campaigns are separate and require a suitable project copy; see [test scenarios](plugins/tia-openness/tests/README.md). Distinguish plugin tests, Siemens compilation and actual PLCSIM execution.
