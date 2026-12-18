import assert from "node:assert/strict";
import { createHash, randomBytes } from "node:crypto";
import { existsSync, readFileSync, readdirSync } from "node:fs";
import { basename, dirname, join, relative, resolve, sep } from "node:path";
import { fileURLToPath } from "node:url";
import { parseArgs } from "node:util";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

const { values } = parseArgs({
  options: { pid: { type: "string" }, "copy-project": { type: "string" } },
});
const pid = Number(values.pid);
assert.ok(Number.isInteger(pid) && pid > 0 && values["copy-project"],
  'Utilisation : npm run test:integration -- --pid <PID> --copy-project "<copie temporaire .ap21>"');
const copy = resolve(values["copy-project"]);
assert.match(copy, /\.ap21$/i);
assert.ok(existsSync(copy), "Copie TIA introuvable");
const sha256 = value => createHash("sha256").update(value).digest("hex").toUpperCase();
const copyKey = sha256(copy);
const projectDir = dirname(copy);
const backupRoot = join(dirname(projectDir), basename(projectDir) + "_VCI_Backups");
const root = fileURLToPath(new URL("../", import.meta.url));
const client = new Client({ name: "automationcompanion-tia-copy", version: "1.0.0" });
const transport = new StdioClientTransport({
  command: process.execPath,
  args: [join(root, "server.mjs"), "--write"],
  cwd: root,
  env: { ...process.env },
  stderr: "inherit",
});

function invoke(name, args) {
  return client.callTool({ name, arguments: args }, undefined, { timeout: 210000 });
}

async function call(name, args = {}) {
  const result = await invoke(name, args);
  if (result.isError) throw new Error(name + " " + result.content[0]?.text);
  return [JSON.parse(result.content[0].text), result.content[1]?.text];
}

function snapshotFolders() {
  return existsSync(backupRoot) ? readdirSync(backupRoot).sort() : [];
}

function verifyBackup(backup, previousSha, marker) {
  assert.equal(backup.sourceSha256, previousSha);
  const local = relative(backupRoot, backup.file);
  assert.ok(local && local !== ".." && !local.startsWith(".." + sep) && resolve(backupRoot, local) === backup.file,
    "Sauvegarde hors du dossier de la copie");
  const file = readFileSync(backup.file);
  assert.equal(sha256(file), backup.fileSha256);
  assert.match(file.toString("utf8"), /Etat_axe_pos/);
  assert.ok(!file.toString("utf8").includes(marker), "La sauvegarde doit contenir l’ancienne source");
  assert.deepEqual(JSON.parse(readFileSync(join(backup.directory, "manifest.json"), "utf8")), backup);
}

function renderPilot(source, name) {
  const region = /^[ \t]*REGION[ \t]+Status[ \t]*\r?\n([\s\S]*?)^[ \t]*END_REGION\b/im.exec(source)?.[1];
  assert.ok(region, "Région Status de Etat_axe_pos introuvable");
  const assignments = ["Enable", "Error"].map(member => {
    const pattern = new RegExp("^[ \\t]*#Etat\\.StatusWord\\." + member + "[ \\t]*:=[^;\\r\\n]*;", "gmi");
    const statements = [...region.matchAll(pattern)];
    assert.equal(statements.length, 1, "Affectation de " + member + " introuvable ou ambiguë");
    return "    " + statements[0][0].trim();
  });
  const template = readFileSync(new URL("./fixtures/etat-axe-pos-status.scl", import.meta.url), "utf8");
  return template.replaceAll("{{name}}", name)
    .replace("{{statusAssignments}}", () => assignments.join("\n").replaceAll("#Axe.StatusWord.", "#MotEtat."));
}

async function readScl(target) {
  const [meta, source] = await call("tia_read_object", { ...target, format: "source", length: 16000 });
  assert.equal(meta.nextOffset, null, "Source trop longue pour ce scénario de test");
  assert.equal(sha256(source), meta.sha256);
  return { meta, source };
}

try {
  await client.connect(transport);
  const [inventory] = await call("tia_list_sessions");
  const session = inventory.sessions.find(item => item.pid === pid);
  assert.equal(session?.projectFile, basename(copy));
  assert.equal(session?.mode, "WithoutUserInterface", "Les écritures d’essai ciblent une copie TIA sans interface");
  const [listing] = await call("tia_list_plcs", { pid });
  const selected = listing.plcs.find(item => item.name === "CPU00-01");
  assert.ok(selected);
  assert.equal(JSON.parse(selected.id).key, copyKey, "Le PID ne désigne pas le chemin de copie fourni");
  const context = { pid, project: listing.project, plc: selected.id };

  const [blocks] = await call("tia_list_objects", { ...context, kind: "block", scope: "unit", unit: "Remplisseuse", search: "Etat_axe_pos" });
  const block = blocks.objects.find(entry => entry.item.name === "Etat_axe_pos");
  assert.ok(block);
  const target = { ...context, objectId: block.id };
  const initial = await readScl(target);
  const stamp = randomBytes(6).toString("hex");
  const marker = "CodexVciCheck_" + stamp;
  const changed = initial.source.replace(/^([ \t]*BEGIN)\b/im, "$1\n// " + marker);
  assert.notEqual(changed, initial.source);

  const [preview] = await call("tia_preview_scl_import", { ...target, source: changed });
  assert.equal(preview.action, "update");
  assert.equal(preview.declaration.changed, false);
  assert.equal(preview.expectedSha256, initial.meta.sha256);
  assert.equal((await readScl(target)).meta.sha256, initial.meta.sha256);
  console.log("OK aperçu sans modification du bloc");

  const before = snapshotFolders();
  const invalidSha = "0".repeat(64);
  const stale = await invoke("tia_update_scl_block", { ...target, source: changed, expectedSha256: invalidSha });
  assert.equal(stale.isError, true);
  assert.match(stale.content[0].text, /La source du bloc a changé/);
  const missing = await invoke("tia_update_scl_block", {
    ...target, source: changed, expectedSha256: initial.meta.sha256, workspaceName: "Absent_" + stamp,
  });
  assert.equal(missing.isError, true);
  assert.match(missing.content[0].text, /Workspace VCI introuvable/);
  assert.deepEqual(snapshotFolders(), before);
  assert.equal((await readScl(target)).meta.sha256, initial.meta.sha256);
  console.log("OK empreinte périmée et échec de sauvegarde bloquent l’import");

  const [standalone] = await call("tia_backup_scl_block_vci", target);
  verifyBackup(standalone, initial.meta.sha256, marker);
  const [updated] = await call("tia_update_scl_block", { ...target, source: changed, expectedSha256: preview.expectedSha256 });
  verifyBackup(updated.backup, initial.meta.sha256, marker);
  assert.notEqual(updated.backup.directory, standalone.directory);
  verifyBackup(standalone, initial.meta.sha256, marker);
  const [compiled] = await call("tia_compile_scl_block", target);
  assert.equal(compiled.succeeded, true, JSON.stringify(compiled.messages));
  const result = await readScl(target);
  assert.notEqual(result.meta.sha256, initial.meta.sha256);
  assert.ok(result.source.includes(marker));
  console.log("OK versions VCI conservées, import et relecture vérifiés");

  const pilotName = "Codex_EtatAxe_Test_" + stamp;
  const pilot = renderPilot(initial.source, pilotName);
  const [created] = await call("tia_create_scl_block", {
    ...context, unit: block.item.unit, folders: block.item.folders, name: pilotName, source: pilot,
  });
  const [pilotResult] = await call("tia_compile_scl_block", { ...context, objectId: created.id });
  assert.equal(pilotResult.succeeded, true, JSON.stringify(pilotResult.messages));
  console.log("OK pilote " + pilotName + " compilé (" + pilotResult.errorCount + " erreur, " + pilotResult.warningCount + " avertissement)");
  console.log("Les assertions SCL attendent une exécution en simulation compatible.");
} finally {
  await client.close();
}
