import assert from "node:assert/strict";
import { test } from "node:test";
import { validateScl, validateExistingScl, validateSclPreview } from "../scl-validation.mjs";

const objectId = JSON.stringify({ Kind: "block", Unit: "Remplisseuse", Folders: [], Name: "Etat_axe_pos" });
const source = 'FUNCTION "Etat_axe_pos" : Void\nBEGIN\nRETURN;\nEND_FUNCTION';
const invalidSecondBlock = source + '\nFUNCTION "Extra" : Void\nBEGIN\nRETURN;\nEND_FUNCTION';

test("create validates one full block, ignoring declarations in comments and strings", () => {
  const comment = '// FUNCTION "Extra"\n';
  assert.doesNotThrow(() => validateScl({ name: "Etat_axe_pos", source: comment + source }));
  assert.throws(() => validateScl({ name: "Etat_axe_pos", source: invalidSecondBlock }));
  assert.throws(() => validateScl({ name: "Other", source }));
  assert.throws(() => validateScl({ name: "Etat_axe_pos", source: source.replace("END_FUNCTION", "") }));
});

test("update uses the exact block identifier and accepts addresses in an existing source", () => {
  const addressing = source.replace("RETURN;", "#Status := %I0.0;");
  assert.throws(() => validateScl({ name: "Etat_axe_pos", source: addressing }));
  assert.doesNotThrow(() => validateExistingScl({ objectId, source: addressing }));
  assert.throws(() => validateExistingScl({ objectId: "Etat_axe_pos", source }));
  assert.throws(() => validateExistingScl({ objectId: JSON.stringify({ Kind: "type", Name: "Etat_axe_pos" }), source }));
});

test("preview accepts one unambiguous target and shares the writer's validation", () => {
  assert.doesNotThrow(() => validateSclPreview({ objectId, source }));
  assert.doesNotThrow(() => validateSclPreview({ name: "Etat_axe_pos", unit: "Remplisseuse", source }));
  assert.throws(() => validateSclPreview({ objectId, unit: "Remplisseuse", source }));
  assert.throws(() => validateSclPreview({ objectId, name: "Etat_axe_pos", source }));
  assert.throws(() => validateSclPreview({ source }));
  assert.throws(() => validateSclPreview({ objectId, source: invalidSecondBlock }));
});

test("symbolic slice access remains available when creating a block", () => {
  const slice = source.replace("RETURN;", "#Status := #MotEtat.%X0;");
  assert.doesNotThrow(() => validateScl({ name: "Etat_axe_pos", source: slice }));
});
