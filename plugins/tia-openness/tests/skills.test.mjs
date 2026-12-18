import assert from "node:assert/strict";
import { readFileSync, readdirSync, existsSync } from "node:fs";
import { join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { test } from "node:test";

const root = fileURLToPath(new URL("../", import.meta.url));
const required = [
  "modifier-scl-tia", "diagnostiquer-tia-openness", "evaluer-impact-plc",
  "verifier-intervention-tia", "revoir-modification-plc", "tester-logique-plc", "executer-plan-alarmes-tia",
  "concevoir-projet-tia-depuis-pid", "integrer-station-et200sp",
];

test("Codex compatibility manifest points to the packaged skills and MCP", () => {
  const manifest = JSON.parse(readFileSync(join(root, ".codex-plugin", "plugin.json"), "utf8"));
  assert.equal(manifest.skills, "./skills/");
  assert.ok(existsSync(resolve(root, manifest.mcpServers)));
  const folders = readdirSync(join(root, "skills"), { withFileTypes: true })
    .filter(entry => entry.isDirectory()).map(entry => entry.name);
  for (const name of required) assert.ok(folders.includes(name), name);
});

for (const name of required) {
  test("skill metadata and references resolve: " + name, () => {
    const folder = join(root, "skills", name);
    const skill = readFileSync(join(folder, "SKILL.md"), "utf8");
    const header = /^---\r?\nname: ([a-z0-9-]+)\r?\ndescription: ([^\r\n]+)\r?\n---\r?\n/.exec(skill);
    assert.ok(header);
    assert.equal(header[1], name);
    assert.ok(header[2].length > 20);
    const mcpSource = readFileSync(join(root, "server.mjs"), "utf8");
    for (const [tool] of skill.matchAll(/\btia_[a-z_]+\b/g)) {
      assert.ok(["register", "registerAlarmTool", "server.registerTool"].some(name => mcpSource.includes(name + '("' + tool + '"')), tool);
    }
    for (const [, localPath] of skill.matchAll(/\]\(((?:references\/|scripts\/|\.\.?\/)[^)]+)\)/g)) {
      assert.ok(existsSync(resolve(folder, localPath)), localPath);
    }
  });
}
