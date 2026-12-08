import { execFile, spawn } from "node:child_process";
import { existsSync } from "node:fs";
import { resolve } from "node:path";
import { once } from "node:events";
import { createInterface } from "node:readline";
import { fileURLToPath } from "node:url";
import { promisify } from "node:util";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import { z } from "zod";
import { ExcelService } from "./ExcelService/ExcelService.js"

const excelMCP = new ExcelService();

const inputSchemaExtract = z.object({
  pdfPath: z.string().trim().min(1)
    .describe("Chemin du PDF source dont extraire les données vectorielles."),
  outputPath: z.string().trim().min(1)
    .describe("Chemin du fichier JSON à générer."),
});

const outputSchemaExtract = z.object({
  outputPath: z.string(),
});

const chemin = z.string().min(1);
const repere = z.string().min(1);
const reseau = z.string().min(1).optional()
  .describe("Nom exact du réseau. Omettre pour inclure tous les réseaux.");

const valeurJson = z.union([
  z.string(),
  z.number(),
  z.boolean(),
  z.null(),
  z.array(z.unknown()),
  z.record(z.string(), z.unknown()),
]);

const noeud = z.object({
  id: z.string(),
  tag: z.string().nullable().optional(),
  kind: z.string().optional(),
  page: z.number().int().positive(),
  ports: z.union([
    z.array(z.string()),
    z.record(z.string(), z.unknown()),
  ]).optional(),
}).passthrough();

const extremite = z.tuple([z.string(), z.string()])
  .describe("Couple [identifiant du nœud, nom du port].");

const point = z.tuple([z.number(), z.number()]);

const relation = z.object({
  id: z.string(),
  type: z.literal("CONNECTED_TO"),
  from: extremite,
  to: extremite,
  network: z.string(),
  flow_direction: z.enum(["from_to", "unknown"]),
  evidence: z.object({
    page: z.number().int().positive(),
    from_point: point,
    to_point: point,
    segments: z.array(z.object({
      path_index: z.number().int().nonnegative(),
      item_index: z.number().int().nonnegative(),
      a: point,
      b: point,
    })),
    flow: valeurJson,
  }),
});

const motifNonResolue = {
  page: z.number().int().positive(),
  reason: z.string(),
};

const problemeNonResolu = z.union([
  z.object({ node: z.string(), ...motifNonResolue }),
  z.object({ route: z.string(), ...motifNonResolue }),
]);

const terminal = z.object({
  node_id: z.string(),
  tag: z.string().nullable(),
  kind: z.string(),
  port: z.string(),
  via_edges: z.array(z.string()),
});

const entreeGraphe = {
  graphPath: chemin.describe("Chemin du fichier JSON du graphe P&ID."),
  tag: repere.describe("Identifiant ou repère exact du composant."),
};

export const schemasGraphePid = {
  build: {
    inputSchema: z.object({
      vectorsPath: chemin.describe("Chemin du JSON vectoriel extrait du PDF."),
      configPath: chemin.describe("Chemin du JSON de repérage des folios."),
      outputPath: chemin.describe("Chemin du fichier JSON du graphe à écrire."),
    }),
    outputSchema: z.object({
      output: chemin.describe("Chemin du fichier de graphe écrit par Python."),
      nodes: z.number().int().nonnegative(),
      edges: z.number().int().nonnegative(),
      unresolved: z.array(problemeNonResolu),
    }),
  },

  get: {
    inputSchema: z.object(entreeGraphe),
    outputSchema: z.object({
      matches: z.array(noeud),
    }),
  },

  neighbors: {
    inputSchema: z.object({
      ...entreeGraphe,
      network: reseau,
    }),
    outputSchema: z.object({
      node: noeud,
      neighbors: z.array(noeud),
      edges: z.array(relation),
    }),
  },

  path: {
    inputSchema: z.object({
      ...entreeGraphe,
      target: repere.describe("Identifiant ou repère exact du composant d’arrivée."),
      network: reseau,
    }),
    outputSchema: z.object({
      found: z.boolean(),
      from: z.string(),
      to: z.string(),
      edges: z.array(relation),
    }),
  },

  connections: {
    inputSchema: z.object({
      ...entreeGraphe,
      port: z.string().min(1).optional()
        .describe("Nom exact du port. Omettre pour inclure tous les ports."),
      network: reseau,
    }),
    outputSchema: z.object({
      node: noeud,
      scope: valeurJson,
      ports: z.array(z.object({
        port: z.string(),
        networks: z.array(z.object({
          network: z.string(),
          terminals: z.array(terminal),
          edges: z.array(relation),
        })),
      })),
    }),
  },
};

const defaultBridge = fileURLToPath(new URL(
  "./bridge/bin/Release/net48/TiaOpennessBridge.exe", import.meta.url,
));

const bridge = process.env.TIA_BRIDGE_EXE || defaultBridge;
let session;
let queue = Promise.resolve();

function startBridge() {
  const child = spawn(bridge, [], { windowsHide: true, stdio: ["pipe", "pipe", "pipe"] });
  child.stderr.pipe(process.stderr, { end: false });
  child.stdin.on("error", (error) => console.error("Entrée du pont Openness :", error.message));

  const current = { child, lines: createInterface({ input: child.stdout }) };
  child.once("error", (error) => {
    console.error("Démarrage du pont Openness :", error.message);
    current.lines.close();
  });
  child.once("close", () => {
    if (session === current) session = undefined;
    current.lines.close();
  });
  return current;
}

async function callBridge(operation, args, signal) {
  signal?.throwIfAborted();
  const current = session ??= startBridge();
  const deadline = AbortSignal.timeout(90_000);
  const cancellation = signal ? AbortSignal.any([signal, deadline]) : deadline;
  const abortRead = new AbortController();
  try {
    const nextLine = once(current.lines, "line", {
      signal: AbortSignal.any([cancellation, abortRead.signal]),
    });
    const closed = once(current.lines, "close", { signal: abortRead.signal }).then(() => {
      throw new Error("Le pont Openness s’est arrêté. Vérifie sa compilation et la sortie stderr.");
    });
    current.child.stdin.write(JSON.stringify({ operation, ...args }) + "\n");
    const [line] = await Promise.race([nextLine, closed]);
    const reply = JSON.parse(line);
    if (typeof reply.ok !== "boolean") throw new Error("Réponse invalide du pont Openness.");
    return reply;
  } catch (error) {
    current.child.kill();
    if (session === current) session = undefined;
    if (deadline.aborted && !signal?.aborted) {
      throw new Error("Délai dépassé. Vérifie que TIA Portal attend une autorisation Openness.");
    }
    throw error;
  } finally {
    abortRead.abort();
  }
}

const server = new McpServer({ name: "tia-openness", version: "0.3.0" });
const pid = z.number().int().positive().max(2147483647).describe("PID retourné par tia_list_sessions");
const project = z.string().min(1).max(512).optional().describe("Nom exact si plusieurs projets sont visibles");
const plc = z.string().min(1).max(4096).describe("Identifiant retourné par tia_list_plcs");
const kind = z.enum(["block", "type"]);
const text = z.string().min(1).max(512);

function register(name, description, inputSchema, operation, validate) {
  const readOnly = validate === undefined;
  server.registerTool(name, {
    description,
    inputSchema,
    annotations: { readOnlyHint: readOnly, destructiveHint: false, idempotentHint: readOnly, openWorldHint: false },
  }, async (args, extra) => {
    try {
      validate?.(args);
      const pending = queue.then(() => callBridge(operation, args, extra.signal));
      queue = pending.catch(() => {});
      const result = await pending;
      if (!result.ok) throw new Error(result.error);
      const payload = result.data;
      const message = typeof payload.content === "string"
        ? [{ type: "text", text: JSON.stringify(payload.meta) }, { type: "text", text: payload.content }]
        : [{ type: "text", text: JSON.stringify(payload) }];
      return { content: message };
    } catch (error) {
      return { isError: true, content: [{ type: "text", text: error.message }] };
    }
  });
}

register("tia_list_sessions", "Liste les instances TIA Portal V21 déjà ouvertes sur ce poste.", {}, "sessions");
register("tia_list_plcs", "Liste les automates et Software Units standard d’un projet déjà ouvert.", {
  pid, project,
}, "plcs");
register("tia_list_objects", "Liste les blocs PLC et types de données avec leur identifiant exact.", {
  pid, project, plc,
  scope: z.enum(["all", "main", "unit"]).default("all"),
  unit: text.optional().describe("Nom exact de la Software Unit, requis si scope vaut unit"),
  kind: kind.optional(),
  search: text.optional().describe("Filtre insensible à la casse sur le nom"),
  offset: z.number().int().min(0).max(2147483547).default(0),
  limit: z.number().int().min(1).max(100).default(40),
}, "objects");
register("tia_read_object", "Lit un bloc ou un type à partir de son identifiant. Demande la suite avec nextOffset.", {
  pid, project, plc,
  objectId: z.string().min(1).max(4096).describe("Identifiant exact retourné par tia_list_objects"),
  format: z.enum(["auto", "source", "xml"]).default("auto"),
  offset: z.number().int().min(0).max(2147483647).default(0),
  length: z.number().int().min(2).max(16000).default(10000),
}, "read");

register("tia_list_library_objects", "Inventorie les types, leurs versions et les copies maîtres de la bibliothèque globale configurée sur le poste TIA. Aucun projet ouvert n’est nécessaire.", {
  pid,
  kind: z.enum(["type", "masterCopy"]).optional(),
  search: text.optional().describe("Filtre insensible à la casse sur le nom ou les dossiers"),
  offset: z.number().int().min(0).max(2147483547).default(0),
  limit: z.number().int().min(1).max(100).default(40),
}, "libraryObjects");

function validateScl({ name, source }) {
  // Ignore comments and quoted literals before checking the declaration and its end.
  const lexer = /\s+|\/\/[^\r\n]*|\(\*[\s\S]*?\*\)|"(?:\$[\s\S]|[^"$])*"|'(?:\$[\s\S]|[^'$])*'|[A-Za-z_][A-Za-z0-9_]*|[^\s]/gu;
  const tokens = Array.from(source.matchAll(lexer), ([token]) => token).filter((token) => {
    if (token.startsWith("(*") && token.slice(2, -2).includes("(*")) {
      throw new Error("Les commentaires imbriqués doivent être simplifiés avant l’import.");
    }
    return !/^\s/u.test(token) && !token.startsWith("//") && !token.startsWith("(*");
  });
  const declaration = tokens[0]?.toUpperCase();
  const end = { FUNCTION: "END_FUNCTION", FUNCTION_BLOCK: "END_FUNCTION_BLOCK" }[declaration];
  if (typeof end !== "string" || tokens[1] !== `"${name}"` || tokens.at(-1)?.toUpperCase() !== end) {
    throw new Error('Fournis un FB ou un FC SCL complet, avec un nom entre guillemets identique au nom demandé.');
  }
  const nestedDeclaration = /^(?:FUNCTION(?:_BLOCK)?|ORGANIZATION_BLOCK|DATA_BLOCK|TYPE|NAMESPACE|END_(?:FUNCTION(?:_BLOCK)?|ORGANIZATION_BLOCK|DATA_BLOCK|TYPE|NAMESPACE))$/i;
  if (tokens.slice(2, -1).some((token) => nestedDeclaration.test(token) || token === "%" || token === '"' || token === "'")) {
    throw new Error("La source doit contenir un seul bloc et utiliser un adressage symbolique.");
  }
}

if (process.env.TIA_OPENNESS_WRITE === "1") {
  register("tia_create_scl_block", "Crée un nouveau FB ou FC SCL dans le projet ouvert et hors ligne. Utilise cet outil uniquement à la demande explicite de l’utilisateur. Un nom existant dans la cible entraîne un refus.", {
    pid, project, plc,
    name: z.string().regex(/^[A-Za-z_][A-Za-z0-9_]{0,79}$/).describe("Nom exact du nouveau bloc"),
    unit: text.optional().describe("Nom exact de la Software Unit. Sans valeur, cible le programme principal"),
    folders: z.array(text).max(15).default([]).describe("Chemin de sous-dossiers existants, en partant de la racine"),
    source: z.string().min(1).max(100000).describe("Source SCL complète d’un seul FB ou FC, avec le nom entre guillemets"),
  }, "createSclBlock", validateScl);
}

function sayHello(name) {
  return `Bonjour, ${name ?? "le monde"} !`;
}

server.registerTool(
  "hello_world",
  {
    description:"",
    inputSchema:{
      name: z.string().trim().min(1).optional(),
    },
  },
  async ({ name }) => {
    const message = sayHello(name);
    return {
      content: [{ type: "text", text: message }],
    };
  },
)

//-----------------------------------------------------
// DECLARATION AU MCP DES FONCTIONS EXCEL
//-----------------------------------------------------
function excelResult(result) {
  // Les dates Excel brutes deviennent des chaînes ISO sur le transport JSON.
  const text = JSON.stringify(result);
  return {
    content: [{ type: "text", text }],
    structuredContent: JSON.parse(text),
  };
}

server.registerTool(
  "describe_sheet",
  {
    description:"Permet de décrire le contenu d'une feuille (sheet) ",
    inputSchema:excelMCP.describeSheetInput,
    outputSchema:excelMCP.describeSheetOutput
  },
  async ({ workbook, sheet, headerRow, unitRow }) => {

    const result = await excelMCP.describeSheet({
      filePath: workbook,
      sheet,
      headerRow,
      unitRow,
    });

    return excelResult(result);
  }
)

server.registerTool(
  "search_rows",
  {
    description:"Permet de récupèrer un tag spécifique dans toutes les lignes",
    inputSchema:excelMCP.searchSheetInput,
    outputSchema:excelMCP.searchSheetOutput
  },
  async ({ workbook,sheet,headerRow = 1,column,value,match = 'exact',offset = 0,limit = 50, }) => {

    const result = await excelMCP.searchRows({
      filePath:workbook,
      sheet,
      headerRow,
      column,
      value,
      match,
      offset,
      limit
    });

    return excelResult(result);
  }
)

server.registerTool(
  "lookup_rows",
  {
    description:"Permet de récupèrer les valeurs / informations de plusieurs tags.",
    inputSchema:excelMCP.lookSheetInput,
    outputSchema:excelMCP.lookSheetOutput
  },
  async ({ workbook,sheet,headerRow = 1,column,values, limitPerValue = 20, }) => {

    const result = await excelMCP.lookupRows({
      filePath:workbook,
      sheet,
      headerRow,
      column,
      values,
      limitPerValue
    });

    return excelResult(result);
  }
)

server.registerTool(
  'compare_tables',
  {
    description: 'Compare deux tableaux Excel à partir d’une colonne clé.',
    inputSchema: excelMCP.compareSheetInput,
    outputSchema: excelMCP.compareTablesOutput,
  },
  async ({ before, after, keyColumn }) => {
    const result = await excelMCP.compareTables({
      before,
      after,
      keyColumn,
    });

    return excelResult(result);
  },
);


//-----------------------------------------------------
// DECLARATION AU MCP DES FONCTIONS PID 
//-----------------------------------------------------

const execFileAsync = promisify(execFile);
const pythonInPlugin = fileURLToPath(new URL(
  process.platform === "win32" ? "./.venv/Scripts/python.exe" : "./.venv/bin/python",
  import.meta.url,
));
const python = process.env.PYTHON_BIN
  || (existsSync(pythonInPlugin) ? pythonInPlugin : process.platform === "win32" ? "python" : "python3");

async function runPythonScript(scriptPath, args, signal) {
  const script = fileURLToPath(new URL(scriptPath, import.meta.url));
  const { stdout } = await execFileAsync(python, [script, ...args], {
    encoding: "utf8",
    env: { ...process.env, PYTHONIOENCODING: "utf-8" },
    signal,
    windowsHide: true,
  });
  return stdout.trim();
}

async function runGraph(args, signal) {
  try {
    const stdout = await runPythonScript("./pidService/graph.py", args, signal);
    return {
      content: [{ type: "text", text: stdout }],
      structuredContent: JSON.parse(stdout),
    };
  } catch (error) {
    return pythonError(error);
  }
}

function pythonError(error) {
  const message = error.stderr?.trim() || error.message;
  return { isError: true, content: [{ type: "text", text: message }] };
}

server.registerTool(
  "extraire_vecteurs_pdf",
  {
    description: "Extrait les données vectorielles du PID en PDF.",
    inputSchema:inputSchemaExtract,
    outputSchema:outputSchemaExtract,
  },
  async ({ pdfPath, outputPath }, { signal }) => {
    const source = resolve(pdfPath);
    const destination = resolve(outputPath);

    try {
      await runPythonScript("./pidService/extract.py", [source, "-o", destination], signal);
      const result = { outputPath: destination };
      return {
        content: [{ type: "text", text: JSON.stringify(result) }],
        structuredContent: result,
      };
    } catch (error) {
      return pythonError(error);
    }
  },
);


server.registerTool(
  'get_instrument',
  {
    description:
      'Recherche un instrument par son repère dans la LCA, puis ses paramètres par type dans la LP.',
    inputSchema: excelMCP.getInstrumentInput,
    outputSchema: excelMCP.getInstrumentOutput,
  },
  async ({ repere, lca, lp }) => {
    const result = await excelMCP.getInstrument({ repere, lca, lp });

    return excelResult(result);
  },
);


server.registerTool(
  "construire_graph_connaissance",
  { 
    description:"Permet de construire le graph de connaissance grâce aux informations extraite",
    inputSchema:schemasGraphePid.build.inputSchema,
    outputSchema:schemasGraphePid.build.outputSchema
  },
  ({ vectorsPath, configPath, outputPath }, { signal }) =>
    runGraph(["build", resolve(vectorsPath), "--config", resolve(configPath), "-o", resolve(outputPath)], signal),
);

server.registerTool(
  "recuperer_donnees_graph",
  { 
    description:"Permet de récupérer des information à propois d'un tag dans le grpah",
    inputSchema:schemasGraphePid.get.inputSchema,
    outputSchema:schemasGraphePid.get.outputSchema
  },
  ({ graphPath, tag }, { signal }) =>
    runGraph(["get", graphPath, tag], signal),
);

server.registerTool(
  "recuperer_voisins_graph",
  {
    description:
      "Renvoie les voisins directs d’un composant du graphe P&ID et les relations qui les relient.",
    inputSchema: schemasGraphePid.neighbors.inputSchema,
    outputSchema: schemasGraphePid.neighbors.outputSchema,
  },
  ({ graphPath, tag, network }, { signal }) => {
    const args = ["neighbors", graphPath, tag];
    if (network !== undefined) args.push("--network", network);
    return runGraph(args, signal);
  },
);

server.registerTool(
  "recuperer_chemin_graph",
  {
    description:
      "Recherche le chemin de raccordement le plus court entre deux composants du graphe P&ID.",
    inputSchema: schemasGraphePid.path.inputSchema,
    outputSchema: schemasGraphePid.path.outputSchema,
  },
  ({ graphPath, tag, target, network }, { signal }) => {
    const args = ["path", graphPath, tag, target];
    if (network !== undefined) args.push("--network", network);
    return runGraph(args, signal);
  },
);

server.registerTool(
  "recuperer_connexions_graph",
  {
    description:
      "Liste les connexions d’un composant P&ID par port et par réseau, en suivant les jonctions.",
    inputSchema: schemasGraphePid.connections.inputSchema,
    outputSchema: schemasGraphePid.connections.outputSchema,
  },
  ({ graphPath, tag, port, network }, { signal }) => {
    const args = ["connections", graphPath, tag];
    if (port !== undefined) args.push("--port", port);
    if (network !== undefined) args.push("--network", network);
    return runGraph(args, signal);
  },
);

//-----------------------------------------------------
// DECLARATION AU MCP DES FONCTIONS SCHEMA
//-----------------------------------------------------


process.on("exit", () => session?.child.kill());
process.stdin.once("end", () => session?.child.kill());
await server.connect(new StdioServerTransport());
