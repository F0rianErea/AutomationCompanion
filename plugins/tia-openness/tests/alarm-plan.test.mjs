import assert from "node:assert/strict";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "node:test";
import { createAlarmPlan, resumeAlarmPlan, reportAlarmPlan } from "../alarm-plan.mjs";
import { draftAlarm, nativeTexts } from "../alarm-authoring.mjs";

function setup(t) {
  const parent = mkdtempSync(join(tmpdir(), "automationcompanion-plan-test-"));
  t.after(() => rmSync(parent, { recursive: true, force: true }));
  const folder = join(parent, "plan");
  const copy = join(parent, "copy.ap21");
  const ctx = { folder, copyProjectPath: copy, context: { pid: 1, project: "copy", plc: "plc" } };
  const rows = new Map(Array.from({ length: 3 }, (_, i) => [
    "id" + i, { id: "id" + i, location: "axis", name: "alarm" + i,
      sha256: "before" + i, texts: { "fr-FR": "Ancien" }, fieldInfo: "" },
  ]));
  const items = [...rows.keys()].map((objectId, index) => ({ objectId, definition: {
    code: "TEST-" + index, element: "axis", category: "state", description: "Essai " + index,
  } }));
  const counts = { writes: 0, recovered: 0 };
  let failReply = false;
  let lock;
  async function bridge(operation, args) {
    if (operation === "alarmPlanLock") {
      assert.equal(args.filePath, copy);
      assert.equal(lock, undefined);
      lock = "lock:" + args.pid;
      return { pid: args.pid, session: "started-" + args.pid, token: lock, copy, project: "copy", isModified: false };
    }
    if (operation === "alarmPlanUnlock") {
      assert.equal(args.planToken, lock);
      lock = undefined;
      return { released: true };
    }
    assert.ok(lock);
    const row = rows.get(args.objectId);
    if (operation === "alarmList") return { items: row ? [structuredClone(row)] : [], nextOffset: null };
    assert.equal(args.planToken, lock);
    if (operation === "alarmPlanCheckpoint") {
      assert.equal(args.expectedSha256, row.sha256);
      counts.recovered++;
      return { saved: true };
    }
    assert.equal(operation, "alarmApply");
    assert.equal(args.expectedSha256, row.sha256);
    counts.writes++;
    writeFileSync(args.outputPath, "backup", { flag: "wx" });
    for (const change of args.alarmTexts) row.texts[change.culture] = change.text;
    row.sha256 = "saved-" + row.id;
    if (failReply) {
      failReply = false;
      throw new Error("Processus interrompu après enregistrement");
    }
    return { saved: true, action: "update", sha256: row.sha256, importState: "OK" };
  }

  async function validate({ definition, objectId }, bridge) {
    const target = (await bridge("alarmList", { objectId })).items[0];
    const draft = draftAlarm(definition);
    return { valid: true, target, definition: draft,
      changes: nativeTexts(draft).map(change => ({ culture: change.culture, proposed: change.text })) };
  }

  return { rows, counts,
    interruptAfterSave() { failReply = true; },
    create() { return createAlarmPlan({ ...ctx, items }, bridge, validate); },
    resume(pid, maxItems) { return resumeAlarmPlan({ folder, pid, maxItems }, bridge); },
    report(pid) { return reportAlarmPlan({ folder, pid }, bridge); },
  };
}

test("resumes a bounded alarm plan without repeating saved work and verifies after reopen", async t => {
  const p = setup(t);
  await p.create();
  assert.equal((await p.resume(1, 1)).remaining, 2);
  assert.equal((await p.report(1)).report.verifiedAfterReopen, 0);
  const resumed = await p.resume(2, 5);
  assert.equal(resumed.processed, 2);
  assert.equal(resumed.remaining, 0);
  const { report, path } = await p.report(3);
  assert.equal(report.verifiedAfterReopen, 3);
  assert.equal(p.counts.writes, 3);
  assert.equal(report.items[0].backups[0].bytes, 6);
  assert.deepEqual(JSON.parse(readFileSync(path, "utf8")), JSON.parse(JSON.stringify(report)));
});

test("reconciles an alarm saved before the bridge reply was received", async t => {
  const p = setup(t);
  await p.create();
  p.interruptAfterSave();
  const interrupted = await p.resume(1, 1);
  assert.match(interrupted.blocked.error, /après enregistrement/);
  assert.equal(p.counts.writes, 1);
  assert.equal((await p.resume(2, 1)).remaining, 2);
  assert.equal(p.counts.writes, 1);
  assert.equal(p.counts.recovered, 1);
  assert.equal((await p.report(3)).report.items[0].state, "recovered");
});

test("blocks a stale preview and reports both the differing text and missing instance", async t => {
  const p = setup(t);
  await p.create();
  const changed = p.rows.get("id0");
  changed.sha256 = "external";
  changed.texts["fr-FR"] = "Changement hors plan";
  const result = await p.resume(1, 5);
  assert.equal(result.blocked.code, "TEST-0");
  assert.equal(p.counts.writes, 0);
  p.rows.delete("id1");
  const { report } = await p.report(2);
  assert.equal(report.verified, 0);
  assert.equal(report.items[0].match, false);
  assert.equal(report.items[1].missing, true);
});

