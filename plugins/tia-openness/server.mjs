import { execFile, spawn } from "node:child_process";
import { existsSync } from "node:fs";
import { resolve } from "node:path";
import { once } from "node:events";
import { isIPv4 } from "node:net";
import { createInterface } from "node:readline";
import { fileURLToPath } from "node:url";
import { promisify } from "node:util";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import { z } from "zod";
import manifest from "./package.json" with { type: "json" };
import { validateScl, validateExistingScl, validateSclPreview } from "./scl-validation.mjs";
import { createAlarmPlan, resumeAlarmPlan, reportAlarmPlan } from "./alarm-plan.mjs";
import { acceptsPlcType, alarmCode, alarmDefinition, alarmTextFields, draftAlarm, nativeTexts, previewAlarm } from "./alarm-authoring.mjs";
import { ExcelService } from "./ExcelService/ExcelService.js"

const writeEnabled = process.argv.slice(2).includes("--write");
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
  const child = spawn(bridge, writeEnabled ? ["--write"] : [], { windowsHide: true, stdio: ["pipe", "pipe", "pipe"] });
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

async function callBridge(operation, args, signal, timeoutMs) {
  signal?.throwIfAborted();
  const current = session ??= startBridge();
  const deadline = AbortSignal.timeout(timeoutMs);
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
      throw new Error("Délai Openness dépassé. Consulte l’état de TIA avant de relancer l’opération.");
    }
    throw error;
  } finally {
    abortRead.abort();
  }
}

function queuedBridge(operation, args, signal, timeoutMs) {
  const pending = queue.then(() => callBridge(operation, args, signal, timeoutMs));
  queue = pending.catch(() => {});
  return pending;
}

const server = new McpServer({ name: "tia-openness", version: manifest.version });
const pid = z.number().int().positive().max(2147483647).describe("PID retourné par tia_list_sessions");
const project = z.string().min(1).max(512).optional().describe("Nom exact si plusieurs projets sont visibles");
const plc = z.string().min(1).max(4096).describe("Identifiant retourné par tia_list_plcs");
const kind = z.enum(["block", "type", "dataBlock"]);
const text = z.string().min(1).max(512);

function register(name, description, inputSchema, operation, validate, {
  readOnly = validate === undefined,
  destructive = false,
  timeoutMs = 90_000,
} = {}) {
  server.registerTool(name, {
    description,
    inputSchema,
    annotations: { readOnlyHint: readOnly, destructiveHint: destructive, idempotentHint: readOnly, openWorldHint: false },
  }, async (args, extra) => {
    try {
      if (operation === "doctor" && !existsSync(bridge)) {
        return { content: [{ type: "text", text: JSON.stringify({ bridge, available: false, error: "Exécutable du bridge introuvable. Compile le projet bridge." }) }] };
      }
      validate?.(args);
      const result = await queuedBridge(operation, args, extra.signal, timeoutMs);
      if (!result.ok) throw new Error(result.error);
      const payload = operation === "doctor" ? { bridge, available: true, nodePid: process.pid, nodeWriteEnabled: writeEnabled, ...result.data } : result.data;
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
register("tia_list_objects", "Liste les blocs PLC et types de données avec leur identifiant exact. Utilise kind = dataBlock pour les DB conventionnels.", {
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

register("tia_read_db", "Lit un DB conventionnel hors ligne. Le format members lit les types, valeurs initiales et la rémanence directement, sans export. Les formats xml et source restent disponibles. Demande la suite avec nextOffset.", {
  pid, project, plc,
  objectId: z.string().min(1).max(4096).describe("Identifiant exact retourné par tia_list_objects avec kind = dataBlock"),
  format: z.enum(["xml", "source", "members"]).default("xml"),
  memberPaths: z.array(text).min(1).max(50).optional().describe("Chemins exacts de membres, par exemple Motor.InitialSpeed[0], avec format = members"),
  attributes: z.array(z.enum(["DataTypeName", "StartValue", "DefaultValue", "Retain", "ExternalAccessible",
    "ExternalVisible", "ExternalWritable", "SetPoint", "Snapshot"])).min(1).max(9).optional()
    .describe("Attributs pour format = members. Par défaut : DataTypeName, StartValue, DefaultValue et Retain"),
  search: text.optional().describe("Filtre insensible à la casse sur le chemin du membre, pour format = members"),
  offset: z.number().int().min(0).max(2147483547).default(0),
  limit: z.number().int().min(1).max(100).default(30).describe("Nombre de membres par page"),
  length: z.number().int().min(2).max(16000).default(10000).describe("Nombre de caractères par page XML ou source"),
}, "readDataBlock");

register("tia_list_devices", "Inventorie les équipements matériels et leurs interfaces réseau configurées dans le projet TIA.", {
  pid, project,
  search: text.optional().describe("Filtre sur le nom de l’équipement, de son module de tête ou de sa station PROFINET"),
  offset: z.number().int().min(0).max(2147483547).default(0),
  limit: z.number().int().min(1).max(100).default(30),
}, "listDevices");

register("tia_read_device", "Lit un équipement TIA avec ses interfaces, ses modules et les plages d’adresses d’E/S de projet.", {
  pid, project,
  objectId: z.string().min(1).max(4096).describe("Identifiant exact retourné par tia_list_devices"),
  search: text.optional().describe("Filtre insensible à la casse sur le nom du module"),
  offset: z.number().int().min(0).max(2147483547).default(0),
  limit: z.number().int().min(1).max(100).default(30),
}, "readDevice");

register("tia_list_technology_objects", "Inventorie les objets technologiques de l’automate et de leurs sous-dossiers.", {
  pid, project, plc,
  search: text.optional().describe("Filtre insensible à la casse sur le nom de l’objet"),
  offset: z.number().int().min(0).max(2147483547).default(0),
  limit: z.number().int().min(1).max(100).default(40),
}, "technologyObjects");

register("tia_read_technology_object", "Lit la configuration projet d’un objet technologique via Openness. parameters retourne les paramètres exposés par Siemens, xml son DB de paramétrage et connections les raccordements d’un axe. Demande la suite avec nextOffset.", {
  pid, project, plc,
  objectId: z.string().min(1).max(4096).describe("Identifiant exact retourné par tia_list_technology_objects"),
  format: z.enum(["parameters", "xml", "connections"]).default("parameters"),
  search: text.optional().describe("Filtre insensible à la casse sur le nom du paramètre, pour format = parameters"),
  offset: z.number().int().min(0).max(2147483547).default(0),
  limit: z.number().int().min(1).max(100).default(40).describe("Nombre de paramètres par page"),
  length: z.number().int().min(2).max(16000).default(10000).describe("Nombre de caractères par page XML"),
}, "readTechnologyObject");

register("tia_list_library_objects", "Inventorie les types, leurs versions et les copies maîtres de la bibliothèque globale configurée sur le poste TIA. Aucun projet ouvert n’est nécessaire.", {
  pid,
  kind: z.enum(["type", "masterCopy"]).optional(),
  search: text.optional().describe("Filtre insensible à la casse sur le nom ou les dossiers"),
  offset: z.number().int().min(0).max(2147483547).default(0),
  limit: z.number().int().min(1).max(100).default(40),
}, "libraryObjects");

register("tia_cross_references", "Lit les références croisées Siemens d’un bloc, DB, type ou tag. Utilise un identifiant exact, ou un nom et un type d’objet pour obtenir des candidats en cas d’ambiguïté.", {
  pid, project, plc,
  objectId: z.string().min(1).max(4096).optional().describe("Identifiant retourné par tia_list_objects ou par une recherche ambiguë"),
  name: text.optional().describe("Nom exact, insensible à la casse. Fourni à la place de objectId"),
  kind: z.enum(["block", "type", "tag"]).optional().describe("Type de la cible. Omettre pour chercher parmi les trois types"),
  unit: text.optional().describe("Nom exact de la Software Unit pour limiter la recherche"),
  direction: z.enum(["all", "uses", "usedBy"]).default("all").describe("Toutes les relations, ou seulement Uses ou UsedBy"),
  depth: z.number().int().min(1).max(4).default(2).describe("Profondeur de parcours des sources Siemens, membres de DB compris"),
  offset: z.number().int().min(0).max(2147483547).default(0),
  limit: z.number().int().min(1).max(100).default(30),
}, "crossReferences");

register("tia_find_in_code", "Recherche du texte ou un motif regex ligne par ligne dans les blocs PLC. La réponse indique le format analysé, les blocs indisponibles et la prochaine page. Les numéros de ligne désignent le texte exporté.", {
  pid, project, plc,
  search: text.describe("Texte littéral ou expression régulière .NET à rechercher"),
  format: z.enum(["literal", "regex"]).default("literal"),
  caseSensitive: z.boolean().default(false),
  unit: text.optional().describe("Nom exact de la Software Unit. Omettre pour rechercher dans toutes les unités et le programme principal"),
  folders: z.array(text).max(15).optional().describe("Chemin de dossier relatif à la racine des blocs. Inclut les sous-dossiers"),
  name: text.optional().describe("Filtre insensible à la casse sur le nom du bloc"),
  offset: z.number().int().min(0).max(2147483547).default(0),
  limit: z.number().int().min(1).max(30).default(10).describe("Nombre maximal de blocs examinés sur cette page"),
  matchLimit: z.number().int().min(1).max(20).default(10).describe("Nombre maximal d’occurrences retournées par bloc"),
}, "findInCode");

const sclObjectId = z.string().min(1).max(4096).describe("Identifiant exact du bloc retourné par tia_list_objects");
const newSclName = z.string().regex(/^[A-Za-z_][A-Za-z0-9_]{0,79}$/).describe("Nom exact du nouveau bloc");

register("tia_preview_scl_import", "Compare une source SCL proposée au bloc existant, ou vérifie la destination d’un nouveau FB ou FC. Renvoie les plages modifiées de la source et de la déclaration. L’aperçu ne lance aucun import ni aucune compilation.", {
  pid, project, plc,
  objectId: sclObjectId.optional(),
  name: newSclName.optional().describe("Nom du nouveau bloc. Omettre pour comparer un bloc existant"),
  unit: text.optional().describe("Software Unit du nouveau bloc. Sans valeur, cible le programme principal"),
  folders: z.array(text).max(15).optional().describe("Dossier existant du nouveau bloc, à partir de la racine"),
  source: z.string().min(1).max(100000).describe("Source SCL complète du FB ou FC proposé"),
}, "previewSclImport", validateSclPreview, { readOnly: true });

const tiaObjectId = z.string().min(1).max(4096);
const tiaFilePath = z.string().trim().min(1).max(2048);
const catalogPage = {
  offset: z.number().int().min(0).max(2147483547).default(0),
  limit: z.number().int().min(1).max(100).default(40),
};
const amlPath = tiaFilePath.refine(path => /\.aml$/i.test(path), "Indique un fichier .aml.");
const hardwareType = z.string().trim().min(3).max(512).regex(/^[^:\s]+:.+$/);
const hardwareDigest = z.string().regex(/^[a-f0-9]{64}$/i);
const hardwareCopyPath = tiaFilePath.describe("Chemin exact de la copie .ap21 ouverte par tia_open_project_headless");
const stationName = z.string().trim().min(1).max(128);
const ipv4 = z.string().refine(isIPv4, "Indique une adresse IPv4 en notation décimale pointée.");
const startByte = z.number().int().min(0).max(65535);
const ioTagAddress = z.string().trim().min(3).max(16)
  .regex(/^%[IQ](?:\d+\.[0-7]|[BWD]\d+)$/i, "Indique une adresse E/S explicite, par exemple %I52.0 ou %QW46.")
  .transform(address => address.toUpperCase());
const existingPlcTagTable = z.object({
  name: stationName,
  tags: z.array(z.object({
    name: stationName, dataType: z.enum(["Bool", "Byte", "Word", "Int", "UInt", "DWord", "DInt", "UDInt", "Real"]),
    address: ioTagAddress,
  }).strict()).min(1).max(200),
}).strict();
function validateExistingPlcTags({ plcTagTable }) {
  ensureUnique(plcTagTable.tags.map(tag => tag.name), "nom de tag PLC");
  ensureUnique(plcTagTable.tags.map(tag => tag.address), "adresse de tag PLC");
}
const plcStationConfiguration = z.object({
  stationName,
  cpuName: stationName,
  cpuTypeIdentifier: hardwareType.describe("Identifiant exact avec version, retourné par tia_search_hardware_catalog"),
  modules: z.array(z.object({
    name: stationName, typeIdentifier: hardwareType,
    containerName: stationName.nullish().describe("Nom du rack ou conteneur à utiliser si plusieurs sont compatibles"),
    slot: z.number().int().min(0).max(255),
    inputStartByte: startByte.nullish(), outputStartByte: startByte.nullish(),
  }).strict()).max(64).default([]),
  network: z.object({
    interfaceName: stationName.nullish().describe("Nom exact nécessaire si le CPU a plusieurs interfaces Ethernet"),
    subnet: stationName, address: ipv4, mask: ipv4,
    ioSystem: stationName.nullish().describe("Nom du système PROFINET IO à créer sur cette interface"),
  }).strict().nullish(),
  tagTables: z.array(z.object({
    name: stationName,
    tags: z.array(z.object({
      name: stationName, dataType: stationName, address: z.string().trim().min(2).max(64),
    }).strict()).min(1).max(200),
  }).strict()).max(24).default([]),
}).strict();
function ensureUnique(values, label) {
  const keys = values.map(value => String(value).toUpperCase());
  if (new Set(keys).size !== keys.length) throw new Error("Doublon dans la configuration : " + label);
}
function validatePlcStation({ configuration }) {
  const { network, modules, tagTables } = configuration;
  ensureUnique(modules.map(module => (module.containerName ?? "") + "/" + module.slot), "emplacement");
  ensureUnique(modules.map(module => module.name), "nom de module");
  ensureUnique(tagTables.map(table => table.name), "nom de table de tags");
  ensureUnique(tagTables.flatMap(table => table.tags.map(tag => tag.name)), "nom de tag PLC");
  if (network) {
    const bytes = address => address.split(".").reduce((result, value) => (result << 8) | Number(value), 0);
    const mask = bytes(network.mask);
    const hostMask = ~mask;
    const host = bytes(network.address) & hostMask;
    if (!mask || (hostMask & (hostMask + 1)) !== 0 || !host || host === hostMask)
      throw new Error("Indique un masque IPv4 contigu et une adresse d’hôte du sous-réseau.");
  }
}
register("tia_inspect_aml", "Contrôle la structure CAEX d’un fichier AML et retourne son empreinte et un résumé, sans ouvrir de projet.", {
  amlPath,
}, "inspectAml");
register("tia_export_aml", "Exporte le matériel CAx AutomationML du projet entier ou d’un appareil vers un nouveau fichier AML.", {
  pid, project, objectId: tiaObjectId.optional().describe("Sans identifiant, exporte le projet entier. Sinon utilise l’ID retourné par tia_list_devices"),
  outputPath: amlPath.describe("Nouveau fichier AML, dans un dossier existant"),
}, "exportAml", undefined, { readOnly: false, timeoutMs: 240_000 });
register("tia_search_hardware_catalog", "Recherche les références et versions disponibles dans le catalogue local TIA, éventuellement compatibles avec un matériel donné.", {
  pid, project, search: text, source: hardwareType.optional().describe("TypeIdentifier du matériel servant de filtre de compatibilité"), ...catalogPage,
}, "hardwareCatalog");
register("tia_preview_plc_station", "Prépare le plan JSON d’une nouvelle station PLC. Vérifie les références du catalogue et les conflits détectables avant création.", {
  pid, project, configuration: plcStationConfiguration,
}, "previewPlcStation", validatePlcStation, { readOnly: true, timeoutMs: 120_000 });
if (writeEnabled) {
  register("tia_create_project_headless", "Crée un projet TIA V21 vierge dans un dossier parent existant et l’ouvre sans interface.", {
    name: stationName, outputPath: tiaFilePath,
  }, "createHeadlessProject", undefined, { readOnly: false, timeoutMs: 240_000 });
  register("tia_import_aml", "Importe le matériel d’un AML contrôlé via tia_inspect_aml dans une copie fraîche ouverte par le bridge. Conserve les appareils existants en cas de conflit. Retourne le rapport natif CAx.", {
    pid, project, amlPath, filePath: hardwareCopyPath, expectedSha256: hardwareDigest,
  }, "importAml", undefined, { readOnly: false, timeoutMs: 240_000 });
  register("tia_create_plc_station", "Applique le plan vérifié sur une copie TIA. Crée le CPU, les modules et leurs adresses E/S, l’interface Ethernet avec système PROFINET IO optionnel, et les tables de tags. Laisse la copie ouverte pour contrôle avant enregistrement.", {
    pid, project, filePath: hardwareCopyPath, expectedSha256: hardwareDigest, configuration: plcStationConfiguration,
  }, "createPlcStation", validatePlcStation, { timeoutMs: 180_000 });
  register("tia_compile_plc_station", "Compile le matériel puis le programme d’une station PLC hors ligne sur une copie TIA. Retourne les messages Siemens.", {
    pid, project, filePath: hardwareCopyPath, objectId: tiaObjectId,
  }, "compilePlcStation", undefined, { readOnly: false, timeoutMs: 240_000 });
  register("tia_connect_profinet_device", "Rattache un appareil PROFINET existant au système IO d’une CPU existante. Opère hors ligne sur une copie déjà ouverte. Refuse un raccordement conflictuel et relit le résultat.", {
    pid, project, plc, filePath: hardwareCopyPath,
    objectId: tiaObjectId.describe("Identifiant de l’appareil déporté retourné par tia_list_devices"),
    controllerInterface: stationName.describe("Nom du nœud ou de l’interface de la CPU, par exemple X1"),
    deviceInterface: stationName.describe("Nom du nœud ou de l’interface de l’appareil, par exemple IE1"),
    ioSystem: stationName.describe("Nom exact du système IO existant"),
  }, "connectProfinetDevice", undefined, { readOnly: false, timeoutMs: 120_000 });
  register("tia_create_plc_tag_table", "Crée ou complète une table de tags E/S dans le programme principal d’une CPU existante. Réutilise les tags strictement identiques et refuse les conflits. Travaille hors ligne sur une copie déjà ouverte.", {
    pid, project, plc, filePath: hardwareCopyPath, plcTagTable: existingPlcTagTable,
  }, "createPlcTagTable", validateExistingPlcTags, { readOnly: false, timeoutMs: 120_000 });
  register("tia_update_plc_tag_comments", "Met à jour les commentaires de tags PLC existants sur une copie ouverte hors ligne. Vérifie le symbole, l’adresse, le type et le commentaire précédent de chaque tag avant écriture. Laisse la copie ouverte pour contrôle avant enregistrement.", {
    pid, project, plc, filePath: hardwareCopyPath,
    tableId: tiaObjectId.describe("Identifiant exact retourné par tia_list_tag_tables"),
    commentCulture: z.string().regex(/^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*$/).optional()
      .describe("Langue active TIA. Par défaut, utilise la langue d’édition du projet."),
    plcTagComments: z.array(z.object({
      name: stationName,
      address: z.string().trim().min(1).max(128),
      dataType: z.string().trim().min(1).max(256),
      expectedText: z.string().max(4096).describe("Commentaire actuel relu dans la langue ciblée, ou chaîne vide"),
      text: z.string().max(1024).describe("Nouveau commentaire, chaîne vide pour effacer"),
    }).strict()).min(1).max(200),
  }, "updatePlcTagComments", args => ensureUnique(args.plcTagComments.map(tag => tag.name), "nom de tag PLC"),
  { readOnly: false, timeoutMs: 180_000 });
  server.registerTool("tia_import_plc_tag_comments_from_excel", {
    description: "Lit les adresses API et les descriptions d’un classeur Excel et renseigne les commentaires des tags PLC existants dans une table TIA hors ligne. Relit chaque commentaire et laisse la copie ouverte pour enregistrement.",
    inputSchema: {
      pid, project, plc, filePath: hardwareCopyPath,
      tableId: tiaObjectId.describe("Identifiant exact retourné par tia_list_tag_tables"),
      workbook: tiaFilePath.refine(path => /\.xlsx$/i.test(path), "Indique un classeur .xlsx."),
      sheets: z.array(z.string().min(1).max(31)).min(1).max(32)
        .describe("Noms exacts des feuilles à importer. Seules les feuilles indiquées sont lues."),
      headerRow: excelMCP.excelRowNumber.default(2),
      addressColumn: text.default("ADRESSE API"),
      commentColumn: text.default("DESCRIPTION"),
      commentCulture: z.string().regex(/^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*$/).optional()
        .describe("Langue active TIA. Par défaut, utilise la langue d’édition du projet."),
      preview: z.boolean().default(false).describe("Vérifie les correspondances sans écrire."),
      overwriteExisting: z.boolean().default(false).describe("Autorise le remplacement d’un commentaire déjà renseigné et différent."),
    },
    annotations: { readOnlyHint: false, destructiveHint: false, idempotentHint: true, openWorldHint: false },
  }, async ({ workbook, sheets, headerRow, addressColumn, commentColumn, preview, overwriteExisting, ...target }, extra) => {
    try {
      ensureUnique(sheets, "feuille Excel");
      const excelPlcTagComments = await excelMCP.readPlcTagComments({
        workbook, sheets, headerRow, addressColumn, commentColumn,
      });
      const result = await queuedBridge("importPlcTagCommentsFromExcel", {
        ...target, excelPlcTagComments, previewTagComments: preview, overwriteTagComments: overwriteExisting,
      }, extra.signal, 180_000);
      if (!result.ok) throw new Error(result.error);
      return excelResult({ ...result.data, sourceRows: excelPlcTagComments.length });
    } catch (error) {
      return { isError: true, content: [{ type: "text", text: error.message }] };
    }
  });
  register("tia_repair_disconnected_et200sp", "Répare un IM 155-6 PN BA sur une copie hors ligne. Peut réadresser seul un appareil déjà rattaché, en omettant la table de tags. Avec une table, peut aussi reconstruire et rattacher un appareil non affecté. Ne sauvegarde pas.", {
    pid, project, plc, filePath: hardwareCopyPath, objectId: tiaObjectId,
    controllerInterface: stationName, deviceInterface: stationName, ioSystem: stationName,
    moduleAddresses: z.array(z.object({
      name: stationName, inputStartByte: startByte.optional(), outputStartByte: startByte.optional(),
    }).strict().refine(item => (item.inputStartByte === undefined) !== (item.outputStartByte === undefined),
      "Renseigne exactement une adresse de départ par module.")).min(1).max(12),
    plcTagTable: existingPlcTagTable.optional(),
  }, "repairDisconnectedEt200sp", args => {
    ensureUnique(args.moduleAddresses.map(module => module.name), "nom de module");
    if (args.plcTagTable) validateExistingPlcTags(args);
  }, { readOnly: false, timeoutMs: 120_000 });
}
const hmiSelection = { pid, project, hmi: tiaObjectId.describe("Identifiant retourné par tia_list_hmi_devices") };
const hmiCatalog = { ...hmiSelection, search: text.optional(), ...catalogPage };
const hmiScriptTarget = {
  ...hmiSelection, objectId: tiaObjectId.describe("Identifiant de l’écran"), itemName: text.optional().describe("Nom du bouton, à omettre pour un événement de l’écran"),
  eventName: text.describe("Événement WinCC, par exemple Loaded pour un écran ou Tapped pour un bouton"),
};
register("tia_list_hmi_devices", "Liste les appareils WinCC Unified et classiques pris en charge dans le projet TIA.", {
  pid, project, search: text.optional(), ...catalogPage,
}, "hmiDevices");
register("tia_list_hmi_connections", "Liste les connexions configurées d’un appareil IHM et leurs paramètres disponibles hors ligne.", hmiCatalog, "hmiConnections");
register("tia_list_hmi_tag_tables", "Liste les tables de tags IHM et leur dossier.", hmiCatalog, "hmiTables");
register("tia_list_hmi_tags", "Lit les tags IHM, leurs types, leurs connexions et leur adressage configurés. L’empreinte permet de vérifier un tag avant modification.", {
  ...hmiCatalog, tableId: tiaObjectId.optional(), objectId: tiaObjectId.optional(),
}, "hmiTags");
register("tia_list_hmi_screens", "Liste les écrans IHM et retourne leurs identifiants.", hmiCatalog, "hmiScreens");
register("tia_read_hmi_screen", "Lit un écran Unified avec ses objets ou un export XML paginé pour WinCC classique.", {
  ...hmiSelection, objectId: tiaObjectId,
  offset: z.number().int().min(0).max(8388608).default(0),
  limit: catalogPage.limit,
  length: z.number().int().min(1).max(16000).default(8000),
}, "hmiReadScreen");
register("tia_read_hmi_script", "Lit le JavaScript d’un événement d’écran ou de bouton WinCC Unified et son empreinte.", hmiScriptTarget, "hmiReadScript");

const hmiCopyPath = tiaFilePath.describe("Chemin absolu du projet .ap21 de la copie ouverte sans interface");
const hmiFingerprint = z.string().regex(/^[0-9a-f]{64}$/i).describe("Empreinte retournée par la dernière lecture de l’objet");
const hmiDestination = {
  ...hmiSelection, filePath: hmiCopyPath,
  objectId: tiaObjectId.optional(), expectedSha256: hmiFingerprint.optional(),
  name: text.optional(), folders: z.array(text).max(15).optional(),
};
const dimension = z.number().int().positive().max(65535);
const position = z.number().int().min(-65535).max(65535);
const hmiWidget = z.object({
  name: text, kind: z.enum(["text", "button", "output"]),
  left: position.optional(), top: position.optional(), width: dimension.optional(), height: dimension.optional(),
  text: z.string().max(4096).optional(), culture: z.string().min(2).max(35).optional(),
  tag: text.optional().describe("Nom exact du tag IHM à afficher dans un champ de sortie"),
}).strict();
function validateHmiDestination(args) {
  if (args.objectId) {
    if (!args.expectedSha256 || args.name || args.folders !== undefined)
      throw new Error("Pour modifier un objet, indique objectId et expectedSha256 uniquement pour sa sélection.");
  } else if (!args.name || args.expectedSha256) {
    throw new Error("Pour créer un objet, indique son nom et éventuellement son dossier existant.");
  }
}
function validateHmiScreen(args) {
  validateHmiDestination(args);
  const names = new Set();
  for (const widget of args.widgets ?? []) {
    const name = widget.name.toUpperCase();
    if (names.has(name)) throw new Error("Objet visuel indiqué plusieurs fois : " + widget.name);
    names.add(name);
    if (widget.kind === "output" && (widget.text !== undefined || widget.culture !== undefined))
      throw new Error("Le champ de sortie utilise un tag IHM. Le texte est configuré sur les boutons et objets texte.");
    if (widget.kind !== "output" && widget.tag !== undefined)
      throw new Error("Le paramètre tag est réservé aux champs de sortie.");
    if (widget.culture !== undefined && widget.text === undefined)
      throw new Error("Indique le texte à écrire pour la langue précisée.");
  }
  if (args.objectId && args.width === undefined && args.height === undefined && !names.size)
    throw new Error("Indique au moins un changement à apporter à l’écran.");
}
function validateHmiTag(args) {
  validateHmiDestination(args);
  if (args.objectId ? args.table || args.createTable : !args.table)
    throw new Error("Indique la table de destination uniquement pour la création d’un tag.");
  if (args.mode === "absolute" || args.mode === "symbolic") {
    const absolute = args.mode === "absolute";
    if (!args.connection || (absolute ? !args.address || args.plcTag : !args.plcTag || args.address))
      throw new Error("Indique la connexion et l’adresse en mode absolu, ou la connexion et le symbole PLC en mode symbolique.");
  } else if (args.connection || args.address || args.plcTag) {
    throw new Error("Pour configurer une liaison PLC, sélectionne le mode absolute ou symbolic.");
  }
  if (args.objectId && !args.mode && !args.dataType)
    throw new Error("Indique le mode d’accès ou le type à modifier.");
}
if (writeEnabled) {
  register("tia_write_hmi_screen", "Crée ou modifie un écran WinCC Unified, ses textes, boutons et champs de sortie. Laisse la copie ouverte pour vérification avant enregistrement.", {
    ...hmiDestination, width: dimension.optional(), height: dimension.optional(), widgets: z.array(hmiWidget).max(50).optional(), ...catalogPage,
  }, "hmiWriteScreen", validateHmiScreen);
  register("tia_write_hmi_tag", "Crée ou modifie un tag WinCC Unified interne, à adresse absolue ou à liaison symbolique.", {
    ...hmiDestination, table: text.optional(), createTable: z.boolean().default(false), dataType: text.optional(),
    mode: z.enum(["internal", "absolute", "symbolic"]).optional(), connection: text.optional(), address: text.optional(), plcTag: text.optional(),
  }, "hmiWriteTag", validateHmiTag);
  register("tia_write_hmi_script", "Écrit un script JavaScript d’événement d’écran ou de bouton WinCC Unified. Vérifie sa syntaxe via Openness avant validation.", {
    ...hmiScriptTarget, filePath: hmiCopyPath, expectedSha256: hmiFingerprint.optional(),
    source: z.string().min(1).max(100000), globalCode: z.string().max(100000).optional(), asyncScript: z.boolean().optional(),
  }, "hmiWriteScript", undefined, { readOnly: false });
}
const tagScope = {
  pid, project, plc,
  scope: z.enum(["all", "main"]).default("all"),
  unit: text.optional().describe("Nom exact de la Software Unit"),
  search: text.optional().describe("Fragment du nom, sans distinction de casse"),
  ...catalogPage,
};
function validateTagScope(args) {
  if (args.unit && args.scope === "main")
    throw new Error("Choisis un périmètre principal ou une Software Unit.");
}
register("tia_list_tag_tables", "Liste les tables de tags et leur provenance dans le programme principal et les Software Units.", tagScope, "listTagTables", validateTagScope, { readOnly: true });
register("tia_list_tags", "Recherche les tags PLC par nom ou adresse exacte. Retourne le symbole, l’adresse, le type, les commentaires et un identifiant utilisable dans les références croisées.", {
  ...tagScope,
  tableId: tiaObjectId.optional(),
  address: text.optional().describe("Adresse exacte, par exemple %Q22.2"),
  name: text.optional().describe("Nom exact du symbole, sans distinction de casse"),
}, "listTags", validateTagScope, { readOnly: true });
register("tia_list_constants", "Lit les constantes utilisateur ou système et leurs valeurs configurées dans les tables PLC.", {
  ...tagScope,
  tableId: tiaObjectId.optional(),
  kind: z.enum(["all", "user", "system"]).default("all"),
}, "listConstants", validateTagScope, { readOnly: true });

register("tia_read_block_interface", "Lit la déclaration SimaticML d’un bloc par section, avec noms, types et valeurs initiales disponibles.", {
  pid, project, plc, objectId: tiaObjectId, ...catalogPage,
}, "readBlockInterface");

register("tia_doctor", "Vérifie le bridge, les versions Openness et la détection des sessions TIA V21. Ne tente aucun attachement.", {}, "doctor");
register("tia_open_project_headless", "Ouvre le fichier .ap21 indiqué dans une session TIA sans interface appartenant au bridge. Utilise une copie pour les essais. Retourne le PID à réutiliser.", {
  filePath: tiaFilePath,
}, "openHeadlessProject", undefined, { readOnly: false, timeoutMs: 240_000 });
register("tia_close_project_headless", "Ferme une session ouverte par ce bridge. Si le projet a été modifié, indique explicitement s’il faut enregistrer ou abandonner les changements.", {
  pid,
  save: z.boolean().default(false),
  discardChanges: z.boolean().default(false),
}, "closeHeadlessProject", ({ save }) => {
  if (save && !writeEnabled)
    throw new Error("L’enregistrement du projet requiert le mode écriture Openness.");
}, { readOnly: false, destructive: true, timeoutMs: 120_000 });

register("tia_export_review", "Exporte des blocs, types et tables de tags sélectionnés dans un nouveau dossier, avec un manifeste d’empreintes et les éventuels échecs par objet.", {
  pid, project, plc,
  objectIds: z.array(tiaObjectId).min(1).max(50),
  format: z.enum(["auto", "source", "xml", "simaticSd"]).default("auto"),
  outputPath: tiaFilePath.describe("Chemin absolu d’un nouveau dossier, sous un dossier parent existant"),
}, "exportReview", undefined, { readOnly: false, timeoutMs: 240_000 });

register("tia_list_watch_tables", "Liste les tables de visualisation et leurs dossiers, hors ligne.", {
  pid, project, plc, search: text.optional(), ...catalogPage,
}, "listWatchTables");
register("tia_read_watch_table", "Lit les variables configurées d’une table de visualisation, sans surveillance ni forçage en ligne.", {
  pid, project, plc, objectId: tiaObjectId, ...catalogPage,
}, "readWatchTable");
register("tia_export_watch_table", "Retourne le XML SimaticML par pages, ou l’exporte vers un nouveau fichier XML si outputPath est fourni.", {
  pid, project, plc, objectId: tiaObjectId,
  outputPath: tiaFilePath.optional().describe("Nouveau fichier .xml. Omettre pour lire le XML en ligne dans la réponse MCP"),
  offset: z.number().int().min(0).max(8388608).default(0),
  length: z.number().int().min(1).max(16000).default(8000),
}, "exportWatchTable", undefined, { readOnly: false });
const watchImportInput = {
  pid, project, plc,
  filePath: tiaFilePath,
  folders: z.array(text).max(15).default([]).describe("Dossier existant à partir de la racine des tables"),
};
register("tia_preview_watch_table_import", "Vérifie qu’un XML contient une table de visualisation et indique si son nom existe déjà dans le dossier cible.", watchImportInput, "previewWatchTableImport");

const alarmProject = z.object({ pid, project, plc });
const alarmTarget = alarmProject.extend({ objectId: tiaObjectId });
const alarmSamples = z.record(z.string(), z.union([z.string().max(256), z.number().finite(), z.boolean(), z.null()]));
const alarmDraftInput = { definition: alarmDefinition };
const alarmValidInput = {
  ...alarmDraftInput,
  context: alarmProject.optional(),
  objectId: tiaObjectId.optional(),
  reservedCodes: z.array(alarmCode).max(200).default([]),
};

function registerAlarmTool(name, description, inputSchema, handle, write = false) {
  server.registerTool(name, {
    description,
    inputSchema,
    annotations: { readOnlyHint: !write, destructiveHint: write, idempotentHint: !write, openWorldHint: false },
  }, async (args, { signal }) => {
    try {
      const result = await handle(args, async (operation, bridgeArgs) => {
        const reply = await queuedBridge(operation, bridgeArgs, operation === "alarmPlanUnlock" ? undefined : signal, 120_000);
        if (!reply.ok) throw new Error(reply.error);
        return reply.data;
      });
      return { content: [{ type: "text", text: JSON.stringify(result) }] };
    } catch (error) {
      return { isError: true, content: [{ type: "text", text: error.message }] };
    }
  });
}

register("tia_list_alarms", "Inventorie les textes d’instances d’alarme PLC exportés par Siemens, leurs champs et les codes internes placés entre crochets en début de texte.", {
  pid, project, plc,
  search: text.optional(),
  code: alarmCode.optional(),
  objectId: tiaObjectId.optional(),
  ...catalogPage,
}, "alarmList", undefined, { timeoutMs: 120_000 });

registerAlarmTool("tia_draft_alarm", "Rédige un modèle paramétré pour une mesure, un état ou un défaut variateur, avec son code interne.", alarmDraftInput,
  ({ definition }) => ({ definition: draftAlarm(definition) }));

async function validateAlarm({ definition, context, objectId, reservedCodes }, bridgeCall) {
  if (objectId && !context) throw new Error("Indique le contexte TIA pour sélectionner une alarme existante.");
  const draft = draftAlarm(definition);
  const errors = [];
  if (reservedCodes.some(code => code.toLowerCase() === draft.code.toLowerCase()))
    errors.push("Code déjà réservé dans le catalogue fourni.");
  if (!context) return { valid: errors.length === 0, projectChecked: false, errors, definition: draft };
  const existing = await bridgeCall("alarmList", { ...context, code: draft.code, limit: 3 });
  if (existing.items.some(item => item.id !== objectId) || existing.nextOffset !== null)
    errors.push("Code déjà affiché par une autre instance d’alarme sur cet automate.");

  const ids = draft.parameters.flatMap(p => p.tagId ? [p.tagId] : []);
  const bindings = ids.length ? (await bridgeCall("alarmBindings", { ...context, bindingIds: ids })).tags : [];
  for (const p of draft.parameters.filter(item => item.tagId)) {
    const tag = bindings.find(item => item.id === p.tagId);
    if (!tag) errors.push("Tag introuvable pour " + p.key + ".");
    else if (!acceptsPlcType(p.type, tag.dataType))
      errors.push("Type incompatible pour " + p.key + " : " + tag.dataType + ".");
  }

  let target;
  let changes;
  if (objectId) {
    const selected = await bridgeCall("alarmList", { ...context, objectId, limit: 2 });
    if (selected.items.length !== 1) throw new Error("Sélectionne une instance unique via tia_list_alarms.");
    target = selected.items[0];
    if (target.inherited && Object.keys(target.texts).some(locale =>
      !Object.keys(draft.texts).some(culture => culture.toLowerCase() === locale.toLowerCase())))
      errors.push("Le texte est hérité du type. Fournis une version pour chaque langue active : " + Object.keys(target.texts).join(", ") + ".");
    if (target.codes.some(code => code.toLowerCase() !== draft.code.toLowerCase()))
      errors.push("L’instance possède déjà un autre code interne.");
    try {
      changes = nativeTexts(draft, target.texts).map(({ culture, text }) => {
        const locale = Object.keys(target.texts).find(key => key.toLowerCase() === culture.toLowerCase());
        const current = locale && target.texts[locale];
        if (!locale) errors.push("Langue absente de l’instance : " + culture + ".");
        else {
          if (JSON.stringify(alarmTextFields(current)) !== JSON.stringify(alarmTextFields(text)))
            errors.push("Les références et l’ordre des champs Siemens diffèrent pour " + culture + ".");
        }
        if (text.length > 512) errors.push("Texte Siemens supérieur à 512 caractères pour " + culture + ".");
        return { culture, current, proposed: text };
      });
    } catch (error) { errors.push(error.message); }
  }
  return { valid: errors.length === 0, projectChecked: true, errors, definition: draft,
    parameterBindings: bindings, target, changes };
}

registerAlarmTool("tia_validate_alarm", "Vérifie le code, les paramètres typés, les tags et les langues. Avec un identifiant d’instance, contrôle les champs Siemens existants.", alarmValidInput, validateAlarm);

registerAlarmTool("tia_preview_alarm", "Affiche le rendu avec des valeurs d'essai et les différences de texte pour une instance choisie, sans écriture.", {
  ...alarmValidInput,
  samples: alarmSamples.default({}),
}, async (args, bridgeCall) => {
  const validated = await validateAlarm(args, bridgeCall);
  return { ...validated, rendered: previewAlarm(validated.definition, args.samples) };
});

if (writeEnabled) {
  registerAlarmTool("tia_apply_alarm", "Applique des textes et un code interne à une instance PLC existante, sur la copie .ap21 ouverte sans interface, avec sauvegarde XLSX et relecture. Le programme conserve ses déclencheurs et ses champs associés.", {
    ...alarmDraftInput,
    target: alarmTarget,
    expectedSha256: z.string().regex(/^[0-9a-f]{64}$/i).describe("Empreinte target.sha256 de l’aperçu"),
    copyProjectPath: tiaFilePath,
    backupPath: tiaFilePath,
  }, async ({ definition, target, expectedSha256, copyProjectPath, backupPath }, bridgeCall) => {
    const { objectId, ...context } = target;
    const valid = await validateAlarm({ definition, context, objectId, reservedCodes: [] }, bridgeCall);
    if (!valid.valid) throw new Error(valid.errors.join(" "));
    if (valid.target.sha256.toUpperCase() !== expectedSha256.toUpperCase())
      throw new Error("Le texte ou les champs d’alarme ont changé. Relance l’aperçu.");
    return bridgeCall("alarmApply", {
      ...target, expectedSha256, filePath: copyProjectPath, outputPath: backupPath,
      code: valid.definition.code, alarmTexts: nativeTexts(valid.definition, valid.target.texts),
    });
  }, true);
}


const alarmPlanLocation = {
  folder: tiaFilePath.describe("Dossier absolu du plan"),
  pid: pid.describe("PID de la copie ouverte via tia_open_project_headless"),
};
registerAlarmTool("tia_create_alarm_plan", "Valide et enregistre le plan d’un lot de textes d’alarmes, avec avant/après et empreintes. Crée un nouveau dossier de plan. La copie TIA reste en lecture seule pendant la préparation.", {
  folder: tiaFilePath.describe("Nouveau dossier de plan sous un dossier parent existant"),
  context: alarmProject,
  copyProjectPath: tiaFilePath,
  items: z.array(z.object({ objectId: tiaObjectId, definition: alarmDefinition })).min(1).max(25),
}, (args, bridgeCall) => createAlarmPlan(args, bridgeCall, validateAlarm), true);

if (writeEnabled) {
  registerAlarmTool("tia_resume_alarm_plan", "Applique puis enregistre les items restants sur la copie prévue par le plan. Reprend avec contrôle des empreintes et sauvegarde XLSX par tentative.", {
    ...alarmPlanLocation,
    maxItems: z.number().int().min(1).max(5).default(3),
  }, resumeAlarmPlan, true);
}

registerAlarmTool("tia_report_alarm_plan", "Relit la copie et écrit verification.json dans le dossier du plan. Distingue la relecture immédiate de la vérification après réouverture et contrôle les fichiers de sauvegarde.", alarmPlanLocation, reportAlarmPlan, true);

const vciWorkspaceName = text.optional().describe("Nom exact d’un workspace VCI existant. Omettre pour sauvegarder dans un dossier VCI dédié à côté du projet");

if (writeEnabled) {
  register("tia_create_watch_table", "Crée une table de visualisation vide hors ligne dans un dossier existant. Utilise cet outil à la demande explicite de l’utilisateur. La création reste à enregistrer.", {
    pid, project, plc, name: text,
    folders: z.array(text).max(15).default([]),
  }, "createWatchTable", undefined, { readOnly: false });
  register("tia_import_watch_table", "Importe une table SimaticML de visualisation dans le projet hors ligne, sans écrasement. Utilise cet outil à la demande explicite de l’utilisateur. L’import reste à enregistrer.", watchImportInput, "importWatchTable", undefined, { readOnly: false });
  register("tia_backup_scl_block_vci", "Crée une sauvegarde XML VCI horodatée d’un FB ou FC SCL, avec les empreintes de la source et du fichier sauvegardé.", {
    pid, project, plc,
    objectId: sclObjectId,
    workspaceName: vciWorkspaceName,
  }, "backupSclBlockVci", undefined, { readOnly: false });
  register("tia_compile_scl_block", "Compile un FB ou FC SCL précis dans le projet hors ligne. Retourne les diagnostics du compilateur Siemens. Ne télécharge rien sur la CPU.", {
    pid, project, plc,
    objectId: z.string().min(1).max(4096).describe("Identifiant exact retourné par tia_list_objects"),
  }, "compileSclBlock", undefined, { readOnly: false, timeoutMs: 180_000 });

  register("tia_create_scl_block", "Crée un nouveau FB ou FC SCL dans le projet ouvert et hors ligne. Utilise cet outil uniquement à la demande explicite de l’utilisateur. Un nom existant dans la cible entraîne un refus. Le résultat indique si une compilation reste nécessaire.", {
    pid, project, plc,
    name: newSclName,
    unit: text.optional().describe("Nom exact de la Software Unit. Sans valeur, cible le programme principal"),
    folders: z.array(text).max(15).default([]).describe("Chemin de sous-dossiers existants, en partant de la racine"),
    source: z.string().min(1).max(100000).describe("Source SCL complète d’un seul FB ou FC, avec le nom entre guillemets"),
  }, "createSclBlock", validateScl);

  register("tia_update_scl_block", "Met à jour un FB ou FC SCL hors ligne après vérification de l’empreinte et sauvegarde VCI obligatoire du bloc existant. Retourne la sauvegarde et l’état de cohérence. Utilise cet outil à la demande explicite de l’utilisateur.", {
    pid, project, plc,
    objectId: sclObjectId,
    expectedSha256: z.string().regex(/^[0-9a-f]{64}$/i).describe("Empreinte retournée par tia_read_object ou tia_preview_scl_import"),
    workspaceName: vciWorkspaceName,
    source: z.string().min(1).max(100000).describe("Source SCL complète du FB ou FC à mettre à jour"),
  }, "updateSclBlock", validateExistingScl);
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
