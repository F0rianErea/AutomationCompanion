import { createHash, randomUUID } from "node:crypto";
import { lstatSync, mkdirSync, readFileSync, renameSync, writeFileSync, unlinkSync } from "node:fs";
import { basename, isAbsolute, join, resolve } from "node:path";
import { alarmDefinition, nativeTexts } from "./alarm-authoring.mjs";

const version = 1;
const planFile = "plan.json";
const stateFile = "progression.json";
const reportFile = "verification.json";
const now = () => new Date().toISOString();
const sha = value => createHash("sha256").update(value).digest("hex").toUpperCase();

function folderPath(value) {
  if (!isAbsolute(value)) throw new Error("Indique un chemin de dossier absolu.");
  return resolve(value);
}

function writeJson(path, data) {
  const temp = path + "." + randomUUID() + ".tmp";
  writeFileSync(temp, JSON.stringify(data, null, 2) + "\n", { flag: "wx", flush: true });
  try { renameSync(temp, path); }
  catch (error) {
    unlinkSync(temp);
    throw error;
  }
}

function readJournal(root) {
  const envelope = JSON.parse(readFileSync(join(root, planFile), "utf8"));
  if (envelope.plan?.version !== version || envelope.sha256 !== sha(JSON.stringify(envelope.plan)))
    throw new Error("Le plan est inconnu ou son contenu a changé.");
  const progress = JSON.parse(readFileSync(join(root, stateFile), "utf8"));
  if (progress.planSha256 !== envelope.sha256 || progress.items?.length !== envelope.plan.items.length)
    throw new Error("Le journal ne correspond pas au plan.");
  return { ...envelope, progress };
}

function saveJournal(root, progress) {
  progress.updatedAt = now();
  writeJson(join(root, stateFile), progress);
}

function contextFor(plan, pid) {
  return { pid, project: plan.project, plc: plan.plc };
}

async function withCopyLock(bridge, context, copy, handler) {
  const lock = await bridge("alarmPlanLock", { ...context, filePath: copy });
  let completed = false;
  try {
    const result = await handler(lock);
    completed = true;
    return result;
  } finally {
    try { await bridge("alarmPlanUnlock", { pid: context.pid, planToken: lock.token }); }
    catch (error) { if (completed) throw error; }
  }
}

const sessionKey = lock => lock.pid + "/" + lock.session;

function changedTexts(target, changes) {
  const texts = { ...target.texts };
  for (const { culture, proposed } of changes) {
    const key = Object.keys(texts).find(key => key.toLowerCase() === culture.toLowerCase());
    if (!key) throw new Error("Langue introuvable dans l’instance d’alarme : " + culture);
    texts[key] = proposed;
  }
  return texts;
}

function agrees(row, item) {
  const actual = Object.entries(row.texts);
  return row.fieldInfo === item.fieldInfo && actual.length === Object.keys(item.after).length &&
    actual.every(([culture, text]) => item.after[culture] === text);
}

async function lookup(bridge, context, objectId, allowMissing = false) {
  const data = await bridge("alarmList", { ...context, objectId, limit: 2, offset: 0 });
  if (allowMissing && data.items.length === 0) return null;
  if (data.items.length !== 1 || data.nextOffset !== null) throw new Error("Instance absente ou ambiguë : " + objectId);
  return data.items[0];
}

export async function createAlarmPlan({ context, copyProjectPath, folder, items }, bridge, validate) {
  const root = folderPath(folder);
  if (!isAbsolute(copyProjectPath)) throw new Error("Indique le chemin absolu de la copie TIA.");
  if (new Set(items.map(item => item.objectId)).size !== items.length ||
      new Set(items.map(item => item.definition.code.toUpperCase())).size !== items.length)
    throw new Error("Chaque code et chaque instance doivent être uniques dans le lot.");

  return withCopyLock(bridge, context, copyProjectPath, async lock => {
    if (lock.isModified) throw new Error("La copie contient déjà des changements non enregistrés.");
    const entries = [];
    for (const item of items) {
      const checked = await validate({ definition: item.definition, context,
        objectId: item.objectId, reservedCodes: [] }, bridge);
      if (!checked.valid) throw new Error(item.definition.code + " : " + checked.errors.join(" "));
      entries.push({
        objectId: item.objectId, definition: checked.definition, expectedSha256: checked.target.sha256,
        location: checked.target.location, name: checked.target.name, fieldInfo: checked.target.fieldInfo,
        before: checked.target.texts, after: changedTexts(checked.target, checked.changes),
      });
    }
    const plan = {
      version, type: "plc-alarm-texts", createdAt: now(), copyProjectPath: lock.copy,
      project: lock.project, plc: context.plc, items: entries,
    };
    const planSha256 = sha(JSON.stringify(plan));
    mkdirSync(root);
    mkdirSync(join(root, "sauvegardes"));
    writeJson(join(root, planFile), { plan, sha256: planSha256 });
    saveJournal(root, {
      planSha256, items: entries.map(() => ({ state: "pending", attempts: [] })),
    });
    return { plan: join(root, planFile), planSha256, copyProjectPath: lock.copy, planned: entries.length };
  });
}

function proof(lock, row, state) {
  return { state, session: sessionKey(lock), sha256: row.sha256, at: now() };
}

function pendingCount(progress) {
  return progress.items.filter(item => !["saved", "recovered", "unchanged"].includes(item.state)).length;
}

export async function resumeAlarmPlan({ folder, pid, maxItems }, bridge) {
  const root = folderPath(folder);
  const snapshot = readJournal(root);
  const context = contextFor(snapshot.plan, pid);
  return withCopyLock(bridge, context, snapshot.plan.copyProjectPath, async lock => {
    const { plan, sha256, progress } = readJournal(root);
    if (sha256 !== snapshot.sha256) throw new Error("Le plan a changé depuis sa lecture.");
    const session = sessionKey(lock);
    let mustReconcile = lock.isModified;
    const dirtyRecovery = progress.items.findIndex(entry =>
      entry.attempts.at(-1)?.session === session && !entry.proof);
    if (lock.isModified && dirtyRecovery < 0)
      throw new Error("La copie contient des modifications non attribuées au plan. Rouvre la copie enregistrée.");
    const order = plan.items.map((_, index) => index);
    if (lock.isModified && dirtyRecovery > 0) {
      order.splice(dirtyRecovery, 1);
      order.unshift(dirtyRecovery);
    }
    let processed = 0;
    for (const index of order) {
      const item = plan.items[index];
      const entry = progress.items[index];
      let row;
      try {
        row = await lookup(bridge, context, item.objectId);
        if (entry.proof) {
          if (!agrees(row, item) || row.sha256 !== entry.proof.sha256)
            throw new Error("Une alarme déjà traitée a changé depuis son enregistrement.");
          // A past failed review can be reconciled if the saved text is restored exactly.
          if (entry.state === "blocked") {
            entry.state = entry.proof.state;
            delete entry.error;
            saveJournal(root, progress);
          }
          continue;
        }
        if (processed >= maxItems) break;
        if (mustReconcile && !agrees(row, item))
          throw new Error("La copie contient des modifications qui ne correspondent pas à la tentative enregistrée. Rouvre la copie enregistrée.");
        if (row.sha256 === item.expectedSha256 && agrees(row, item)) {
          entry.proof = proof(lock, row, "unchanged");
        } else if (agrees(row, item)) {
          if (entry.attempts.length === 0)
            throw new Error("Le texte proposé est présent sans tentative enregistrée dans ce plan.");
          const recovered = await bridge("alarmPlanCheckpoint", { ...context, objectId: item.objectId,
            planToken: lock.token, expectedSha256: row.sha256 });
          if (!recovered.saved) throw new Error("L’enregistrement de reprise n’a pas été confirmé.");
          entry.proof = proof(lock, row, "recovered");
          mustReconcile = false;
        } else {
          if (row.sha256 !== item.expectedSha256)
            throw new Error("Le texte ou les champs d’origine ont changé depuis l’aperçu.");
          const backupPath = join(root, "sauvegardes", String(index + 1).padStart(3, "0") + "-" +
            randomUUID() + ".xlsx");
          const attempt = { at: now(), session, backupPath, beforeSha256: row.sha256 };
          entry.attempts.push(attempt);
          entry.state = "in-progress";
          saveJournal(root, progress);

          const definition = alarmDefinition.parse(item.definition);
          const result = await bridge("alarmApply", {
            ...context, objectId: item.objectId, planToken: lock.token, expectedSha256: item.expectedSha256,
            filePath: plan.copyProjectPath, outputPath: backupPath, code: definition.code,
            alarmTexts: nativeTexts(definition, row.texts),
          });
          if (!result.saved || result.action !== "update" || !result.sha256)
            throw new Error("L’écriture et l’enregistrement de l’alarme n’ont pas été confirmés.");
          attempt.importState = result.importState;
          attempt.diagnostics = result.diagnostics;
          entry.proof = proof(lock, result, "saved");
          attempt.backupSha256 = verifyBackup(root, backupPath).sha256;
        }
        entry.state = entry.proof.state;
        delete entry.error;
        saveJournal(root, progress);
        processed++;
      } catch (error) {
        entry.state = "blocked";
        entry.error = error.message;
        saveJournal(root, progress);
        return { processed, remaining: pendingCount(progress),
          blocked: { code: item.definition.code, error: entry.error, observedSha256: row?.sha256 },
          journal: join(root, stateFile) };
      }
    }
    return { processed, remaining: pendingCount(progress), journal: join(root, stateFile) };
  });
}

function verifyBackup(root, path) {
  const base = join(root, "sauvegardes");
  const normalize = value => process.platform === "win32" ? value.toLowerCase() : value;
  if (!path || normalize(resolve(path)) !== normalize(join(base, basename(path))))
    throw new Error("Référence de sauvegarde hors du dossier du plan.");
  try {
    const info = lstatSync(path);
    if (!info.isFile() || info.size > 64 * 1024 * 1024) return { path, unreadable: true };
    const bytes = readFileSync(path);
    return { path, sha256: sha(bytes), bytes: bytes.length };
  } catch (error) {
    if (error.code !== "ENOENT") throw error;
    return { path, missing: true };
  }
}

export async function reportAlarmPlan({ folder, pid }, bridge) {
  const root = folderPath(folder);
  const snapshot = readJournal(root);
  const context = contextFor(snapshot.plan, pid);
  return withCopyLock(bridge, context, snapshot.plan.copyProjectPath, async lock => {
    if (lock.isModified) throw new Error("Enregistre ou rouvre la copie avant de vérifier ce qui est sur disque.");
    const { plan, sha256, progress } = readJournal(root);
    if (sha256 !== snapshot.sha256) throw new Error("Le plan a changé depuis sa lecture.");
    const observations = [];
    for (const [index, item] of plan.items.entries()) {
      const entry = progress.items[index];
      const observed = await lookup(bridge, context, item.objectId, true);
      const match = !!observed && agrees(observed, item) && (!entry.proof || observed.sha256 === entry.proof.sha256);
      const verified = !!entry.proof && entry.state !== "blocked" && match;
      observations.push({
        code: item.definition.code, objectId: item.objectId, location: item.location, name: item.name,
        state: entry.state, beforeSha256: item.expectedSha256, before: item.before, expected: item.after,
        observedSha256: observed?.sha256, observed: observed?.texts, missing: !observed, match, verified,
        verifiedAfterReopen: verified && entry.proof.session !== sessionKey(lock),
        checkpoint: entry.proof, attempts: entry.attempts,
        backups: entry.attempts.map(attempt => {
          const backup = verifyBackup(root, attempt.backupPath);
          return { ...backup, matchesCheckpoint: attempt.backupSha256 && backup.sha256 === attempt.backupSha256 };
        }),
        error: entry.error,
      });
    }
    const report = {
      generatedAt: now(), planSha256: sha256, copyProjectPath: plan.copyProjectPath, project: plan.project,
      plc: plan.plc, readingSession: sessionKey(lock), items: observations,
      planned: observations.length, verified: observations.filter(item => item.verified).length,
      verifiedAfterReopen: observations.filter(item => item.verifiedAfterReopen).length,
      compilation: "hors du plan", simulation: "hors du plan", winccRuntime: "hors du plan",
    };
    const path = join(root, reportFile);
    writeJson(path, report);
    return { path, report };
  });
}

