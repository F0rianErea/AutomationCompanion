import assert from "node:assert/strict";
import { existsSync, readFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

assert.ok(process.argv[2], "Indique le chemin d’une copie jetable TIA V21.");
const copy = resolve(process.argv[2]);
assert.ok(/\.ap21$/i.test(copy) && existsSync(copy));
assert.match(dirname(dirname(copy)), /plan-alarmes-validation-/i,
  "Le scénario écrit et enregistre. Place une copie jetable sous un parent plan-alarmes-validation-…");
const folder = join(dirname(dirname(copy)), "plan");
const root = fileURLToPath(new URL("../", import.meta.url));

async function withSession(handle) {
  const client = new Client({ name: "test-plan-alarmes-tia", version: "1.0.0" });
  const transport = new StdioClientTransport({
    command: process.execPath, cwd: root, args: [join(root, "server.mjs"), "--write"],
    env: { ...process.env }, stderr: "inherit",
  });
  const call = async (name, args = {}) => {
    const result = await client.callTool({ name, arguments: args }, undefined, { timeout: 270_000 });
    if (result.isError) throw new Error(name + " : " + result.content[0]?.text);
    return JSON.parse(result.content[0].text);
  };

  let pid;
  try {
    await client.connect(transport);
    for (let attempt = 0; attempt < 8; attempt++) {
      try {
        const opened = await call("tia_open_project_headless", { filePath: copy });
        pid = opened.pid;
        assert.equal(opened.projectFile.toLowerCase(), copy.toLowerCase());
        break;
      } catch (error) {
        if (!/Le projet est déjà ouvert/.test(error.message) || attempt === 7) throw error;
        await delay(5000);
      }
    }
    const { project, plcs } = await call("tia_list_plcs", { pid });
    const cpu = plcs.find(item => item.name === "CPU00-01");
    assert.ok(cpu);
    await handle(call, { pid, project, plc: cpu.id });
  } finally {
    try {
      if (pid) await call("tia_close_project_headless", { pid, discardChanges: true });
    } finally { await client.close(); }
  }
}

await withSession(async (call, context) => {
  const { items } = await call("tia_list_alarms", { ...context, search: "R_MO22-03", limit: 30 });
  const labels = new Map([
    ["MC Fatal Alarm", ["FATAL", "Défaut critique", "Critical fault", "Kritischer Fehler"]],
    ["MC Alarm", ["DEF", "Défaut", "Fault", "Fehler"]],
    ["MC Warning", ["AVT", "Avertissement", "Warning", "Warnung"]],
  ]);
  assert.equal(items.length, 3);
  const draft = items.map(({ name, id }) => {
    const [code, fr, en, de] = labels.get(name);
    return { objectId: id, definition: { code: "PLAN-MO22-03-" + code, element: "R_MO22-03",
      category: "state", description: fr, texts: { "fr-FR": "{element} - " + fr,
        "en-US": "{element} - " + en, "de-DE": "{element} - " + de } } };
  });
  const plan = await call("tia_create_alarm_plan", { folder, context, copyProjectPath: copy, items: draft });
  assert.equal(plan.planned, 3);
  console.log("OK plan et empreintes des trois alarmes");
  const step = await call("tia_resume_alarm_plan", { folder, pid: context.pid, maxItems: 1 });
  assert.equal(step.processed, 1, JSON.stringify(step));
  assert.equal(step.remaining, 2);
  const { report } = await call("tia_report_alarm_plan", { folder, pid: context.pid });
  assert.equal(report.verified, 1);
  assert.equal(report.verifiedAfterReopen, 0);
  assert.equal(report.items.filter(item => item.attempts.length === 1).length, 1);
  console.log("OK un item enregistré. Arrêt volontaire du premier client et de TIA.");
});

await withSession(async (call, { pid }) => {
  const step = await call("tia_resume_alarm_plan", { folder, pid, maxItems: 5 });
  assert.equal(step.processed, 2, JSON.stringify(step));
  assert.equal(step.remaining, 0);
  console.log("OK reprise sur un nouveau client MCP, deux items appliqués.");
});

await withSession(async (call, { pid }) => {
  const { path, report } = await call("tia_report_alarm_plan", { folder, pid });
  assert.equal(report.verified, 3);
  assert.equal(report.verifiedAfterReopen, 3);
  assert.ok(report.items.every(item => item.attempts.length === 1 &&
    item.backups.length === 1 && item.backups[0].bytes > 0 && item.match));
  assert.deepEqual(JSON.parse(readFileSync(path, "utf8")), report);
  console.log("OK trois alarmes vérifiées après réouverture, trois sauvegardes et un seul import par alarme.", path);
});

