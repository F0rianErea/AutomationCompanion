import assert from "node:assert/strict";
import { test } from "node:test";
import { acceptsPlcType, draftAlarm, nativeTexts, previewAlarm } from "../alarm-authoring.mjs";

const measurement = {
  code: "REM-0042",
  element: "PDT22-01",
  category: "measurement",
  description: "Pression différentielle trop haute",
  parameters: [
    { key: "value", type: "real", unit: "Pa", fieldRef: 0, sample: 125.5, digits: 1 },
    { key: "threshold", type: "real", unit: "Pa", fieldRef: 1, sample: 100 },
  ],
};

test("formats a measured value, threshold and company code in an operator message", () => {
  const draft = draftAlarm(measurement);
  assert.match(draft.texts["fr-FR"], /\{value\}.*\{threshold\}/);
  assert.equal(previewAlarm(draft)["fr-FR"],
    "[REM-0042] PDT22-01 — Pression différentielle trop haute. Valeur 125,5 Pa · Seuil 100 Pa");
  assert.match(nativeTexts(draft)[0].text, /<field ref="0" \/> Pa.*<field ref="1" \/> Pa/);
  assert.match(previewAlarm(draft, { value: null })["fr-FR"], /Valeur indisponible/);
});

test("keeps the company code distinct from the drive return code", () => {
  const drive = {
    code: "REM-0101", element: "SD22-03", category: "drive",
    description: "Défaut variateur",
    parameters: [{ key: "returnCode", type: "hex", sample: 42, fieldRef: 2 }],
  };
  assert.match(previewAlarm(drive)["fr-FR"], /^\[REM-0101\].*16#2A$/);
  assert.throws(() => previewAlarm(drive, { returnCode: "42" }), /incompatible/);
  assert.throws(() => previewAlarm(drive, { returnCode: -1 }), /incompatible/);
  assert.equal(acceptsPlcType("hex", "Word"), true);
  assert.equal(acceptsPlcType("hex", "REAL"), false);
});

test("rejects missing translated parameters, duplicate refs and unbound native writes", () => {
  assert.throws(() => draftAlarm({ ...measurement, texts: { "fr-FR": "{element} : {value}" } }), /Chaque paramètre/);
  const [a, b] = measurement.parameters;
  assert.throws(() => draftAlarm({ ...measurement, parameters: [a, { ...b, fieldRef: 0 }] }), /en double/);
  assert.throws(() => nativeTexts({ ...measurement, parameters: [a, { ...b, fieldRef: undefined }] }), /fieldRef/);
});


test("keeps the existing Siemens SD slot and display format for native rewording", () => {
  const definition = { ...measurement,
    parameters: [{ key: "value", type: "real", unit: "Pa", sdSlot: 1 }],
    texts: { "fr-FR": "{element} : {value}" },
  };
  assert.equal(nativeTexts(definition, { "fr-FR": "Ancienne mesure @1%6.1f@ Pa" })[0].text,
    "[REM-0042] PDT22-01 : @1%6.1f@ Pa");
  assert.throws(() => nativeTexts(definition, { "fr-FR": "@2%6.1f@" }), /SD_1 absent/);
});
