# AutomationCompanion

**English** · [Français](README_FR.md)

## Install with an AI assistant

Copy this prompt into an assistant with terminal and file access on your Windows computer, such as Codex or Claude Code. For Claude Desktop, use a local assistant to prepare the configuration. The server in this repository uses local `stdio` transport. [Codex documentation](https://learn.chatgpt.com/docs/extend/mcp?surface=cli) · [Claude Code](https://code.claude.com/docs/en/mcp#option-3-add-a-local-stdio-server) · [Claude Desktop](https://modelcontextprotocol.io/docs/develop/connect-local-servers) · [ChatGPT connections](https://help.openai.com/en/articles/12584461-connecting-custom-mcp-servers-in-chatgpt)

```text
Install AutomationCompanion on my Windows computer and configure it in my local MCP client. Carry out the steps you can access.

1. Reuse my clone of https://github.com/F0rianErea/AutomationCompanion.git if it exists. Otherwise, clone the repository into an accessible working directory. Read this README and follow the Installation section.
2. Check for Node.js (22+), then run npm ci in plugins/tia-openness. If Python 3.10+ is available, create the .venv environment and install pidService/requirements.txt. Build the Siemens bridge with npm run build if TIA Portal V21, the Openness DLLs, and the .NET build tools are available. Continue installing the server if an optional requirement is missing.
3. Configure one installation. In Codex, use either the local plugin or the direct MCP entry in this README. In Claude Code or Claude Desktop, register the local tia-openness MCP server over stdio using Node.js and the absolute path to plugins/tia-openness/server.mjs. Preserve the client's other settings and keep SCL write access disabled.
4. Check the connection by calling hello_world. If TIA Portal is open, check the bridge using tia_list_sessions. Report the steps that succeeded, what still needs testing, and whether a restart is required.
5. If you lack access to the terminal or local MCP client, explain what is blocking installation and provide the commands for the relevant client. Keep the server on the computer without exposing it to the internet.
```

<img src="plugins/tia-openness/assets/logo.png" alt="AutomationCompanion logo" width="96">

AutomationCompanion is an MCP plugin for industrial automation. It lets you inspect **Siemens TIA Portal V21** projects, look up instruments in **Excel** workbooks, and explore connections in **P&IDs** or **electrical schematics** through a knowledge graph.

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
[mcp_servers.tia-openness]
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
codex plugin add tia-openness@tia-project-creator
```

Use one installation method to avoid duplicate tools. If the installed copy needs to use the Python environment in your clone, set `PYTHON_BIN` to the absolute path of that Python executable.

### Optional settings

For direct MCP configuration, set these variables under `[mcp_servers.tia-openness.env]`. For a plugin installation, set them in the environment of the process that launches the plugin.

| Variable | Purpose |
| --- | --- |
| `PYTHON_BIN` | Path to the Python interpreter. Install the diagram tools’ dependencies with the same interpreter. |
| `TiaApiDir` | Directory containing the Siemens Openness V21 DLLs for a custom installation. Set it when building the bridge as well. |
| `TIA_BRIDGE_EXE` | Path to an alternative Openness bridge executable. |
| `TIA_OPENNESS_LIBRARY` | Absolute path to the .al21 file for the global library to inventory. Restore .zal21 archives in TIA Portal first. |
| `TIA_OPENNESS_WRITE` | Set to `1` to enable the SCL block creation tool. |

## Available tools

### TIA Portal V21

| Tool | Purpose |
| --- | --- |
| `tia_list_sessions` | Lists running TIA Portal instances and their process IDs. |
| `tia_list_plcs` | Lists PLCs and their standard Software Units. |
| `tia_list_objects` | Lists PLC blocks and data types with filters and pagination. |
| `tia_read_object` | Reads a block or type as source or SimaticML XML, depending on the formats Siemens supports for that object. |
| `tia_list_library_objects` | Inventories types, versions, and master copies in the configured global library. |
| `tia_create_scl_block` | Creates a new SCL FB or FC in an offline project when writing is enabled. |

Start with `tia_list_sessions` and pass the PID to `tia_list_plcs`. Use `tia_list_objects` to get the exact identifier before reading a block or type. For paginated source, continue with `nextOffset` and check that `sha256` stays the same across calls.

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

## SCL write access

For direct MCP configuration, add the settings below to enable the write tool. If the environment section already exists, add the variable there.

```toml
[mcp_servers.tia-openness.env]
TIA_OPENNESS_WRITE = '1'

[mcp_servers.tia-openness.tools.tia_create_scl_block]
approval_mode = 'prompt'
```

Use an offline test project. The tool requires a complete SCL FB or FC, a new name in the target location, and symbolic addressing. In a Software Unit, the block must use optimized access. TIA commits the import as a transaction. Save the project in TIA to keep the change. If a call is interrupted, check whether the block was created with `tia_list_objects` before retrying.

## Repository layout

```text
.agents/plugins/marketplace.json   Project-level Codex marketplace
plugins/tia-openness/
  assets/                         Plugin logo
  bridge/                         C# bridge and .NET Framework project
  ExcelService/                   Workbook reading and comparison
  pidService/                     PDF extraction and graph queries
  server.mjs                      MCP server and tool registrations
  mcp.json                        MCP server configuration for the plugin
  package-lock.json                Node.js dependency versions
```

Installed dependencies, build outputs, working spreadsheets, and project P&IDs stay local. Use synthetic or anonymized data when sharing examples.

## Quick checks

From `plugins/tia-openness`, run the following commands.

```powershell
node --check .\server.mjs
node --check .\ExcelService\ExcelService.js
.\.venv\Scripts\python.exe .\pidService\graph.py --help
.\.venv\Scripts\python.exe -m pip check
```

Then check that `hello_world` responds through Code Mode. To verify Siemens access, open a test project and call `tia_list_sessions` followed by `tia_list_plcs`.
