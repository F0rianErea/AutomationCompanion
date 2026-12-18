export function validateScl({ name, source }, { allowAbsoluteAddresses = false } = {}) {
  // Ignore comments and quoted literals before checking the declaration and its end.
  const lexer = /\s+|\/\/[^\r\n]*|\(\*[\s\S]*?\*\)|"(?:\$[\s\S]|[^"$])*"|'(?:\$[\s\S]|[^'$])*'|[A-Za-z_][A-Za-z0-9_]*|[^\s]/gu;
  const tokens = Array.from(source.matchAll(lexer), ([token]) => token).filter((token) => {
    if (token.startsWith("(*") && token.slice(2, -2).includes("(*")) {
      throw new Error("Les commentaires imbriqués doivent être simplifiés avant l’import.");
    }
    return !/^\s/u.test(token) && !token.startsWith("//") && !token.startsWith("(*");
  });
  const declaration = tokens[0]?.toUpperCase();
  const end = { FUNCTION: "END_FUNCTION", FUNCTION_BLOCK: "END_FUNCTION_BLOCK" }[declaration];
  if (typeof end !== "string" || tokens[1] !== `"${name}"` || tokens.at(-1)?.toUpperCase() !== end) {
    throw new Error('Fournis un FB ou un FC SCL complet, avec un nom entre guillemets identique au nom demandé.');
  }
  const nestedDeclaration = /^(?:FUNCTION(?:_BLOCK)?|ORGANIZATION_BLOCK|DATA_BLOCK|TYPE|NAMESPACE|END_(?:FUNCTION(?:_BLOCK)?|ORGANIZATION_BLOCK|DATA_BLOCK|TYPE|NAMESPACE))$/i;
  const invalid = tokens.slice(2, -1).some((token, index, body) => {
    // A Siemens slice of a symbolic operand, such as #word.%X0, is not a direct address.
    const symbolicSlice = body[index - 1] === "." && /^[XBWD]\d+$/i.test(body[index + 1] ?? "");
    const absoluteAddress = token === "%" && !symbolicSlice;
    return nestedDeclaration.test(token) || (!allowAbsoluteAddresses && absoluteAddress) || token === '"' || token === "'";
  });
  if (invalid) {
    throw new Error(allowAbsoluteAddresses
      ? "La source doit contenir un seul bloc SCL."
      : "La source doit contenir un seul bloc et utiliser un adressage symbolique.");
  }
}

export function validateExistingScl({ objectId, source }) {
  let identity;
  try {
    identity = JSON.parse(objectId);
  } catch {
    throw new Error("Utilise l’identifiant exact du bloc retourné par tia_list_objects.");
  }
  if (identity?.Kind !== "block" || typeof identity.Name !== "string" || !identity.Name) {
    throw new Error("Utilise l’identifiant exact du bloc retourné par tia_list_objects.");
  }
  validateScl({ name: identity.Name, source }, { allowAbsoluteAddresses: true });
}

export function validateSclPreview(args) {
  if (args.objectId) {
    if (args.name || args.unit || args.folders) throw new Error("Pour un bloc existant, fournis uniquement son identifiant et la source proposée.");
    validateExistingScl(args);
  } else {
    if (!args.name) throw new Error("Indique objectId pour un bloc existant ou name pour un nouveau bloc.");
    validateScl(args);
  }
}
