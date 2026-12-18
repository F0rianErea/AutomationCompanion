import assert from "node:assert/strict";
import { createHash, randomBytes } from "node:crypto";
import { readFileSync, writeFileSync } from "node:fs";
import { basename, dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

const projectFile = process.argv[2] && resolve(process.argv[2]);
assert.ok(projectFile && /\.ap21$/i.test(projectFile),
  'Indique une copie jetable du projet .ap21 comme argument.');
const root = fileURLToPath(new URL("../", import.meta.url));
const client = new Client({ name: "automationcompanion-bridge-review", version: "1.0.0" });
const transport = new StdioClientTransport({
  command: process.execPath,
  args: [join(root, "server.mjs"), "--write"],
  cwd: root,
  env: { ...process.env },
  stderr: "inherit",
});

function invoke(name, args = {}) {
  return client.callTool({ name, arguments: args }, undefined, { timeout: 270_000 });
}

async function call(name, args = {}) {
  const result = await invoke(name, args);
  assert.ok(!result.isError, name + " : " + result.content[0]?.text);
  return [JSON.parse(result.content[0].text), result.content[1]?.text];
}

async function catalog(name, args, select = result => result) {
  const items = [];
  let offset = 0;
  while (offset !== null) {
    const [result] = await call(name, { ...args, offset, limit: 50 });
    const page = select(result);
    items.push(...page.items);
    assert.ok(page.nextOffset === null || page.nextOffset > offset);
    offset = page.nextOffset;
  }
  return items;
}

async function watchXml(args) {
  let xml = "";
  let offset = 0;
  while (offset !== null) {
    const [meta, text] = await call("tia_export_watch_table", { ...args, offset, length: 4000 });
    xml += text;
    offset = meta.nextOffset;
  }
  return xml;
}

let pid;
try {
  await client.connect(transport);
  const discovered = (await client.listTools()).tools.map(tool => tool.name);
  for (const name of ["tia_doctor", "tia_export_review", "tia_import_watch_table"])
    assert.ok(discovered.includes(name), name + " indisponible");

  const [doctor] = await call("tia_doctor");
  assert.equal(doctor.available, true);
  assert.equal(doctor.writeEnabled, true);
  assert.equal(doctor.sessionsError, null);
  const [opened] = await call("tia_open_project_headless", { filePath: projectFile });
  pid = opened.pid;
  assert.equal(opened.mode, "WithoutUserInterface");
  assert.equal(opened.projectFile.toLowerCase(), projectFile.toLowerCase());
  const [reused] = await call("tia_open_project_headless", { filePath: projectFile });
  assert.equal(reused.pid, pid);
  assert.equal(reused.reused, true);
  console.log("OK diagnostic et ouverture de la copie", pid);

  const [inventory] = await call("tia_list_plcs", { pid });
  const selected = inventory.plcs.find(item => item.name === "CPU00-01");
  assert.ok(selected);
  const ctx = { pid, project: inventory.project, plc: selected.id };

  const tables = await catalog("tia_list_tag_tables", ctx);
  assert.ok(tables.length > 0);
  const draftAddress = await catalog("tia_list_tags", { ...ctx, address: "%Q22.2" });
  const table = tables.find(item => item.tagCount > 0);
  assert.ok(table);
  const tags = await catalog("tia_list_tags", { ...ctx, tableId: table.id });
  const addressed = tags.find(entry => entry.address?.startsWith("%"));
  assert.ok(addressed);
  const equivalent = await catalog("tia_list_tags", { ...ctx, address: addressed.address.slice(1).toLowerCase() });
  assert.ok(equivalent.some(entry => entry.id === addressed.id));
  const exactName = await catalog("tia_list_tags", { ...ctx, tableId: table.id, name: addressed.name });
  assert.deepEqual(exactName.map(item => item.id), [addressed.id]);
  const [tagXref] = await call("tia_cross_references", { ...ctx, objectId: addressed.id });
  assert.equal(tagXref.status, "ok");
  const [constants] = await call("tia_list_constants", { ...ctx, limit: 2 });
  assert.ok(Array.isArray(constants.items));
  console.log("OK tags, provenance, constantes et références croisées", JSON.stringify({
    tables: tables.length, q222: draftAddress.map(item => item.name), addressVerified: addressed.address,
    constants: constants.items.length
  }));

  const [objects] = await call("tia_list_objects", { ...ctx, scope: "unit", unit: "Remplisseuse", search: "Etat_axe_pos" });
  const block = objects.objects.find(item => item.item.name === "Etat_axe_pos");
  assert.ok(block);
  const declarations = await catalog("tia_read_block_interface", { ...ctx, objectId: block.id }, result => result.declaration);
  assert.ok(declarations.some(member => member.name === "Axe" && member.section === "Input" && member.dataType === "TO_SpeedAxis"));
  assert.ok(declarations.some(member => member.name === "Etat" && member.section === "Output" && member.dataType.includes("EtatAxe")));
  const [ref] = await call("tia_cross_references", { ...ctx, objectId: block.id, direction: "usedBy" });
  const caller = ref.references.find(entry => entry.target.name === "AM_Gestion_Axes" && entry.location.includes("NW6"));
  assert.ok(caller);
  const [lad] = await call("tia_list_objects", { ...ctx, scope: "unit", unit: "Remplisseuse", search: "AM_Gestion_Axes" });
  const [types] = await call("tia_list_objects", { ...ctx, kind: "type", search: "EtatAxe" });
  console.log("OK interface d’Etat_axe_pos et appel au réseau 6");

  const token = randomBytes(4).toString("hex");
  const parent = dirname(dirname(projectFile));
  const report = join(parent, "export-" + token);
  const ids = [block.id, lad.objects[0].id, types.objects[0].id, table.id];
  const [exported] = await call("tia_export_review", { ...ctx, objectIds: ids, outputPath: report });
  assert.equal(exported.manifest.items.length, ids.length, JSON.stringify(exported.manifest.failures));
  for (const item of exported.manifest.items)
    for (const file of item.files) {
      const digest = createHash("sha256").update(readFileSync(join(report, file.path))).digest("hex").toUpperCase();
      assert.equal(file.sha256, digest);
    }
  assert.ok(exported.manifest.items.some(item => item.files.some(file => file.path.endsWith(".s7dcl"))));
  assert.equal((await invoke("tia_export_review", { ...ctx, objectIds: ids, outputPath: report })).isError, true);
  console.log("OK export de deux blocs, d’un type et d’une table, manifeste et protection contre l’écrasement", report);

  const watches = await catalog("tia_list_watch_tables", ctx);
  const [created] = await call("tia_create_watch_table", { ...ctx, name: "WatchSeed_" + token });
  assert.equal(created.saved, false);
  assert.ok(!watches.some(item => item.id === created.id));
  const existing = watches[0] ?? created;
  const watchCtx = { ...ctx, objectId: existing.id };
  const [contents] = await call("tia_read_watch_table", watchCtx);
  assert.ok(Array.isArray(contents.items));
  const xml = await watchXml(watchCtx);
  const copyPath = join(parent, "watch-export-" + token + ".xml");
  const [watchFile] = await call("tia_export_watch_table", { ...watchCtx, outputPath: copyPath });
  const bytes = readFileSync(copyPath);
  assert.equal(watchFile.sha256, createHash("sha256").update(bytes).digest("hex").toUpperCase());
  assert.equal((await invoke("tia_export_watch_table", { ...watchCtx, outputPath: copyPath })).isError, true);
  console.log("OK export de table de visualisation", existing.name, xml.slice(0, 900).match(/<SW\.[\w.]+/g));
  const name = "WatchReview_" + token;
  const rewritten = xml.replace(/(<AttributeList>\s*<Name>)[\s\S]*?(<\/Name>)/, "$1" + name + "$2");
  assert.notEqual(rewritten, xml, "Nom de la table absent de l’export.");
  const filePath = join(parent, name + ".xml");
  writeFileSync(filePath, rewritten, "utf8");

  const [preview] = await call("tia_preview_watch_table_import", { ...ctx, filePath });
  assert.equal(preview.name, name);
  assert.equal(preview.existing, false);
  const [imported] = await call("tia_import_watch_table", { ...ctx, filePath });
  assert.equal(imported.name, name);
  assert.equal(imported.saved, false);
  const after = await catalog("tia_list_watch_tables", { ...ctx, search: name });
  assert.ok(after.some(item => item.id === imported.id));
  assert.equal((await invoke("tia_import_watch_table", { ...ctx, filePath })).isError, true);
  console.log("OK aperçu, import et refus de doublon pour une table de visualisation");
} finally {
  try {
    if (pid) {
      const [closed] = await call("tia_close_project_headless", { pid, discardChanges: true });
      assert.equal(closed.closed, true);
      console.log("OK fermeture de la copie sans enregistrer le test");
    }
  } finally { await client.close(); }
}

