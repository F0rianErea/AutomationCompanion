import { z } from "zod";

export const alarmCode = z.string().trim().regex(/^[A-Za-z0-9][A-Za-z0-9._/-]{0,47}$/);
const language = z.string().regex(/^[a-z]{2,3}(?:-[a-zA-Z0-9]{2,8}){1,2}$/);
const label = z.string().trim().min(1).max(160);
const parameterKey = z.string().regex(/^[a-zA-Z][a-zA-Z0-9_]{0,30}$/);
const value = z.union([z.string().max(256), z.number().finite(), z.boolean(), z.null()]);

const parameter = z.object({
  key: parameterKey,
  type: z.enum(["real", "integer", "hex", "bool", "text"]),
  unit: z.string().trim().min(1).max(24).optional(),
  digits: z.number().int().min(0).max(6).optional(),
  tagId: z.string().min(1).max(4096).optional().describe("Identifiant de tia_list_tags"),
  fieldRef: z.number().int().min(0).max(1000).optional().describe("ID du champ existant dans le classeur Siemens"),
  sdSlot: z.number().int().min(1).max(10).optional().describe("Canal SD existant déjà référencé par un texte Siemens au format classique"),
  sample: value.optional(),
});

export const alarmDefinition = z.object({
  code: alarmCode,
  element: label,
  category: z.enum(["measurement", "state", "drive"]),
  description: label.describe("Cause ou état lisible par l’opérateur"),
  parameters: z.array(parameter).max(10).default([]),
  texts: z.record(language, z.string().trim().min(1).max(350)).optional(),
});

const token = /\{([a-zA-Z][a-zA-Z0-9_]{0,30})\}/g;
const siemensField = /<field\b|<ref\b|@\d+%/i;

function sampleFits(type, input) {
  if (input === undefined || input === null) return true;
  if (type === "bool") return typeof input === "boolean";
  if (type === "text") return typeof input === "string";
  if (type === "real") return typeof input === "number" && Number.isFinite(input);
  return Number.isSafeInteger(input) && (type !== "hex" || input >= 0);
}

export function acceptsPlcType(type, dataType) {
  const name = dataType?.toUpperCase().split("[", 1)[0].trim();
  if (type === "real") return name === "REAL" || name === "LREAL";
  if (type === "bool") return name === "BOOL";
  if (type === "text") return ["STRING", "WSTRING", "CHAR", "WCHAR"].includes(name);
  if (type === "hex") return ["BYTE", "WORD", "DWORD", "LWORD", "USINT", "UINT", "UDINT", "ULINT"].includes(name);
  return ["SINT", "INT", "DINT", "LINT", "USINT", "UINT", "UDINT", "ULINT"].includes(name);
}

export function draftAlarm(definition) {
  const draft = alarmDefinition.parse(definition);
  if (siemensField.test(draft.element) || siemensField.test(draft.description))
    throw new Error("Utilise les paramètres nommés pour les valeurs associées Siemens.");
  if (draft.texts && Object.keys(draft.texts).length === 0)
    throw new Error("Indique au moins un texte d’alarme.");
  const params = new Map();
  const refs = new Set();
  const slots = new Set();
  for (const p of draft.parameters) {
    if (p.key === "element" || p.key === "code" || params.has(p.key))
      throw new Error("Paramètre réservé ou en double : " + p.key);
    if (!sampleFits(p.type, p.sample)) throw new Error("Valeur d’essai incompatible : " + p.key);
    if (p.digits !== undefined && p.type !== "real") throw new Error("Précision réservée aux réels : " + p.key);
    if (p.fieldRef !== undefined && p.sdSlot !== undefined)
      throw new Error("Choisis un fieldRef ou un sdSlot pour " + p.key + ".");
    if (p.sdSlot !== undefined) {
      if (slots.has(p.sdSlot)) throw new Error("Canal SD en double : " + p.sdSlot);
      slots.add(p.sdSlot);
    }
    if (p.fieldRef !== undefined) {
      if (refs.has(p.fieldRef)) throw new Error("Référence de champ en double : " + p.fieldRef);
      refs.add(p.fieldRef);
    }
    params.set(p.key, p);
  }
  if (!draft.texts) {
    const suffix = draft.parameters.map(p => {
      const labels = { value: "Valeur", threshold: "Seuil", status: "État", returnCode: "Code de retour" };
      return (labels[p.key] ?? p.key) + " {" + p.key + "}";
    });
    draft.texts = { "fr-FR": "{element} — " + draft.description + (suffix.length ? ". " + suffix.join(" · ") : "") };
  }
  if (Object.keys(draft.texts).length > 12) throw new Error("Sélectionne au plus 12 langues.");
  for (const [locale, template] of Object.entries(draft.texts)) {
    if (siemensField.test(template) || /[{}]/.test(template.replace(token, "")))
      throw new Error("Utilise des paramètres nommés entre accolades dans " + locale);
    const keys = [...template.matchAll(token)].map(match => match[1]);
    if (keys.includes("code")) throw new Error("Le code interne est ajouté automatiquement.");
    if (!keys.includes("element")) throw new Error("Le texte " + locale + " doit inclure {element}.");
    const dynamic = keys.filter(key => key !== "element");
    if (dynamic.length !== params.size || new Set(dynamic).size !== params.size ||
        dynamic.some(key => !params.has(key)))
      throw new Error("Chaque paramètre déclaré doit apparaître une fois dans " + locale);
  }
  return draft;
}

export function previewAlarm(definition, samples = {}) {
  const draft = draftAlarm(definition);
  const params = new Map(draft.parameters.map(p => [p.key, p]));
  const unused = Object.keys(samples).find(key => !params.has(key));
  if (unused) throw new Error("Valeur d’essai sans paramètre : " + unused);

  return Object.fromEntries(Object.entries(draft.texts).map(([locale, template]) => [locale,
    "[" + draft.code + "] " + template.replace(token, (_, key) => {
      if (key === "element") return draft.element;
      const p = params.get(key);
      const input = Object.hasOwn(samples, key) ? samples[key] : p.sample;
      if (!sampleFits(p.type, input)) throw new Error("Valeur d’essai incompatible : " + key);
      if (input === null || input === undefined) return locale.startsWith("fr") ? "indisponible" : "unavailable";
      const format = new Intl.NumberFormat(locale, { useGrouping: false,
        maximumFractionDigits: p.digits ?? 6, minimumFractionDigits: p.digits ?? 0 });
      const rendered = p.type === "hex" ? "16#" + input.toString(16).toUpperCase() :
        p.type === "integer" || p.type === "real" ? format.format(input) :
        p.type === "bool" ? (locale.startsWith("fr") ? (input ? "actif" : "inactif") : (input ? "active" : "inactive")) :
        input;
      return rendered + (p.unit ? " " + p.unit : "");
    }),
  ]));
}

export function alarmTextFields(text) {
  return [...text.matchAll(/<field\s+ref="(\d+)"\s*\/>|@(10|[1-9])%[^@\r\n]{1,60}@/g)].map(match =>
    match[1] !== undefined ? "field:" + match[1] : match[0]);
}

export function nativeTexts(definition, currentTexts = {}) {
  const draft = draftAlarm(definition);
  const params = new Map(draft.parameters.map(p => [p.key, p]));
  if (draft.parameters.some(p => p.fieldRef === undefined && p.sdSlot === undefined))
    throw new Error("Indique fieldRef ou sdSlot pour chaque valeur associée, d’après les champs Siemens existants.");
  return Object.entries(draft.texts).map(([culture, template]) => ({
    culture,
    text: "[" + draft.code + "] " + template.replace(token, (_, key) => {
      if (key === "element") return draft.element;
      const p = params.get(key);
      let field = '<field ref="' + p.fieldRef + '" />';
      if (p.sdSlot !== undefined) {
        const locale = Object.keys(currentTexts).find(key => key.toLowerCase() === culture.toLowerCase());
        const known = alarmTextFields(currentTexts[locale] ?? "").filter(value => value.startsWith("@" + p.sdSlot + "%"));
        if (known.length !== 1) throw new Error("Canal SD_" + p.sdSlot + " absent ou ambigu dans le texte " + culture + ".");
        field = known[0];
      }
      return field + (p.unit ? " " + p.unit : "");
    }),
  }));
}

