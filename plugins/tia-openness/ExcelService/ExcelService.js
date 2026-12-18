import ExcelJS from 'exceljs';
import { basename } from 'node:path';
import { z } from "zod";

function normalizeTableKey(text) {
  return text.trim().normalize('NFC').toLocaleLowerCase('fr-FR');
}

class ExcelService {

  //Input and output schema for MCP 

excelRowNumber = z.number().int().min(1).max(1_048_576);

 describeSheetInput = z.object({
  workbook: z.string().trim().min(1)
    .describe('Chemin vers le classeur, exemple => C:\\Documents\\LCA240149.xlsx.'),

  sheet: z.string().min(1).optional()
    .describe('Nom exact de la feuille. Si omis, utilise la première feuille.'),

  headerRow: this.excelRowNumber.optional()
    .describe('Numéro de la ligne des en-têtes. Si omis, la fonction propose une ligne.'),

  unitRow: this.excelRowNumber.optional()
    .describe('Numéro de la ligne des unités, si les unités sont sur une ligne dédiée.'),
});

 describeSheetOutput = z.object({
  file: z.string(),
  sheet: z.string(),
  usedRange: z.string().nullable(),

  headerRow: this.excelRowNumber.nullable(),
  suggestedHeaderRow: this.excelRowNumber.nullable(),
  headerCandidates: z.array(this.excelRowNumber),

  columns: z.array(z.object({
    column: z.string(),
    header: z.string().nullable(),
    unit: z.string().nullable(),
  })),

  blocks: z.array(z.object({
    firstRow: this.excelRowNumber,
    lastRow: this.excelRowNumber,
  })),

  mergedRanges: z.array(z.string()),

  tables: z.array(z.object({
    name: z.string(),
    range: z.string(),
  })),
});


excelScalarSchema = z.union([
  z.string().min(1),
  z.number().finite(),
  z.boolean(),
]);

searchSheetInput = z.object({
  workbook: z.string().trim().min(1).describe('Chemin vers le classeur Excel.'),
  sheet: z.string().min(1).optional().describe('Nom exact de la feuille. Si omis, cherche dans toutes les feuilles.'),
  headerRow: this.excelRowNumber.default(1),
  column: z.string().trim().min(1).describe('Nom de la colonne dans laquelle chercher.'),
  value: this.excelScalarSchema,
  match: z.enum(['exact', 'contains']).default('exact'),
  offset: z.number().int().min(0).default(0),
  limit: this.excelRowNumber.default(50),
});

excelCellValueSchema = z.union([
  z.string(),
  z.number(),
  z.boolean(),
  z.null(),
  z.object({}).passthrough(),
]);

excelCellSchema = z.object({
  cell: z.string().min(1),
  header: z.string().nullable(),
  value: this.excelCellValueSchema,
  text: z.string().optional(),
});

excelRowSchema = z.object({
  sheet: z.string(),
  row: z.number().int().positive(),
  cells: z.array(this.excelCellSchema),
});

searchSheetOutput = z.object({
  file: z.string(),
  rows: z.array(this.excelRowSchema),
  hasMore: z.boolean(),
  nextOffset: z.number().int().nonnegative().nullable(),
});

lookSheetInput = z.object({
  workbook: z.string().trim().min(1).describe('Chemin vers le classeur Excel.'),
  sheet: z.string().min(1).optional().describe('Nom exact de la feuille. Si omis, cherche dans toutes les feuilles.'),
  headerRow: this.excelRowNumber.default(1),
  column: z.string().trim().min(1).describe('Nom de la colonne dans laquelle chercher.'),
  values: z.array(this.excelScalarSchema).min(1).describe('Valeurs exactes à chercher.'),
  limitPerValue: this.excelRowNumber.default(20),
});

lookSheetOutput = z.object({
  file: z.string(),
  results: z.array(z.object({
    value: z.union([z.string(), z.number(), z.boolean()]),
    status: z.enum(['missing', 'found', 'duplicate']),
    count: z.number().int().nonnegative(),
    rows: z.array(this.excelRowSchema),
    hasMore: z.boolean(),
  })),
});

compareSheetSourceSchema = z.object({
  filePath: z.string().trim().min(1),
  sheet: z.string().min(1),
  headerRow: this.excelRowNumber.default(1),
  lastRow: this.excelRowNumber.default(1_048_576),
});

compareSheetInput = z.object({
  before: this.compareSheetSourceSchema,
  after: this.compareSheetSourceSchema,
  keyColumn: z.string().trim().min(1),
});



comparedTableSchema = z.object({
  file: z.string(),
  sheet: z.string(),
});

comparedRowSchema = z.object({
  key: z.string(),
  row: this.excelRowNumber,
  values: z.record(z.string(), this.excelCellValueSchema),
});

compareTablesOutput = z.object({
  before: this.comparedTableSchema,
  after: this.comparedTableSchema,
  added: z.array(this.comparedRowSchema),
  removed: z.array(this.comparedRowSchema),
  modified: z.array(z.object({
    key: z.string(),
    beforeRow: this.excelRowNumber,
    afterRow: this.excelRowNumber,
    changes: z.array(z.object({
      column: z.string(),
      before: this.excelCellValueSchema,
      after: this.excelCellValueSchema,
    })),
  })),
  duplicateKeys: z.array(z.object({
    key: z.string(),
    beforeRows: z.array(this.excelRowNumber),
    afterRows: z.array(this.excelRowNumber),
  })),
  rowsWithoutKey: z.object({
    before: z.array(this.excelRowNumber),
    after: z.array(this.excelRowNumber),
  }),
  addedColumns: z.array(z.string()),
  removedColumns: z.array(z.string()),
});

getInstrumentInput = z.object({
  repere: z.string().trim().min(1),

  lca: z.object({
    filePath: z.string().trim().min(1),
    sheet: z.string().min(1).optional(),
    headerRow: z.number().int().min(1).max(1_048_576).default(1),
    repereColumn: z.string().trim().min(1).default('Repère'),
    typeColumn: z.string().trim().min(1).default('Type capteur'),
  }),

  lp: z.object({
    filePath: z.string().trim().min(1),
    sheet: z.string().min(1).optional(),
    headerRow: z.number().int().min(1).max(1_048_576).default(1),
    typeColumn: z.string().trim().min(1).default('Type capteur'),
  }),
});

instrumentRowSchema = this.excelRowSchema.extend({
  file: z.string(),
});

getInstrumentOutput = z.object({
  status: z.enum([
    'instrument_not_found',
    'instrument_ambiguous',
    'type_column_missing',
    'type_column_ambiguous',
    'type_missing',
    'parameters_not_found',
    'parameters_ambiguous',
    'found',
  ]),
  repere: z.string(),
  instrument: this.instrumentRowSchema.optional(),
  column: z.string().optional(),
  type: z.string().optional(),
  parameters: this.instrumentRowSchema.optional(),
  candidates: z.array(this.instrumentRowSchema).optional(),
  hasMore: z.boolean().optional(),
});

  constructor() {
  }

  //Permet de lire le label d'une cellule
  readLabel(cell) {
    const value = cell.type === ExcelJS.ValueType.Formula
      ? cell.result
      : cell.value;

    if (typeof value === 'string') return value.trim() || null;
    if (value?.richText) {
      return value.richText.map((part) => part.text).join('').trim() || null;
    }
    return null;
  }

  //Permet de valider que le numéro est bien un num de ligne
  checkRowNumber(number, name) {
    if (
      number !== undefined &&
      (!Number.isInteger(number) || number < 1 || number > 1_048_576)
    ) {
      throw new Error(`${name} doit être un numéro de ligne Excel valide.`);
    }
  }


  //PUBLISHED : Permet de décrire une feuille 
  async describeSheet({ filePath, sheet, headerRow, unitRow }) {

    //Lecture du fichier
    const workbook = new ExcelJS.Workbook();
    await workbook.xlsx.readFile(filePath);

    //Permet de récupèrer le worksheet , ici si sheet n'est pas déclaré alors on utilise le 0
    const worksheet = sheet
      ? workbook.worksheets.find((item) => item.name === sheet)
      : workbook.worksheets[0];

    if (!worksheet) {
      throw new Error(`Feuille introuvable : ${sheet ?? '(première feuille)'}`);
    }


    //Vérifie le numéro de ligne 
    this.checkRowNumber(headerRow, 'headerRow');
    this.checkRowNumber(unitRow, 'unitRow');

    const usedColumns = new Set();
    const blocks = [];
    const candidates = [];
    let inspectedRows = 0;

    //Pour toute les lignes dans le worksheet
    worksheet.eachRow((row, number) => {
      let filled = 0;
      let labels = 0;

      //Pour toutes les cellules dans la ligne 
      row.eachCell((cell, index) => {
        //Si fusionner return
        if (cell.type === ExcelJS.ValueType.Merge) return;
        if (typeof cell.value === 'string' && !cell.value.trim()) return;

        //On récupère les colonnes 
        usedColumns.add(index);
        filled += 1;
        if (this.readLabel(cell)) labels += 1;
      });

      if (filled === 0) return;

      //On récupère le dernie bloc des lignes
      const lastBlock = blocks.at(-1);
      if (lastBlock && number === lastBlock.lastRow + 1) {
        lastBlock.lastRow = number;
      } else {
        blocks.push({ firstRow: number, lastRow: number });
      }

      inspectedRows += 1;
      if (inspectedRows <= 20 && labels >= 2 && labels === filled) {
        candidates.push({ row: number, labels });
      }
    });

    //on tri les headers
    candidates.sort((a, b) => b.labels - a.labels || a.row - b.row);

    const suggestedHeaderRow = candidates[0]?.row ?? null;
    const selectedHeaderRow = headerRow ?? suggestedHeaderRow;
    const header = selectedHeaderRow ? worksheet.findRow(selectedHeaderRow) : undefined;
    const units = unitRow ? worksheet.findRow(unitRow) : undefined;
    const indexes = [...usedColumns].sort((a, b) => a - b);

    //Liste des unités
    const knownUnit =
      /^(?:mbar|bar|hpa|kpa|pa|°c|°f|%\s*(?:rh|hr)?|ma|a|mv|v|hz|khz|rpm|tr\/min|mm|cm|m|m\/s|mm\/s|m³\/h|m3\/h|l\/min|kg|g|mg|s|ms|min|h|ppm)$/i;

    const columns = indexes.map((index) => {
      const label = header ? this.readLabel(header.getCell(index)) : null;
      const suffix = label?.match(/\(([^()]+)\)$|\[([^\[\]]+)\]$/);
      const unitHint = (suffix?.[1] ?? suffix?.[2])?.trim();

      return {
        column: worksheet.getColumn(index).letter,
        header: label,
        unit: (units && this.readLabel(units.getCell(index)))
          || (unitHint && knownUnit.test(unitHint) ? unitHint : null),
      };
    });

    return {
      file: basename(filePath),
      sheet: worksheet.name,
      usedRange: columns.length
        ? `${columns[0].column}${blocks[0].firstRow}:${columns.at(-1).column}${blocks.at(-1).lastRow}`
        : null,
      headerRow: selectedHeaderRow,
      suggestedHeaderRow,
      headerCandidates: candidates.slice(0, 5).map(({ row }) => row),
      columns,
      blocks,
      mergedRanges: worksheet.model.merges ?? [],
      tables: worksheet.getTables().map((table) => ({
        name: table.name,
        range: table.model.tableRef ?? table.ref,
      })),
    };
  }


  //Permet de lire la valeur d'une cellule
  readValue(cell) {
    const raw = cell.type === ExcelJS.ValueType.Formula
      ? cell.result
      : cell.value;

    if (raw?.richText) return raw.richText.map(({ text }) => text).join('');
    if (raw?.hyperlink) return raw.text ?? raw.hyperlink;
    return raw ?? null;
  }

  //Permet convertir la valeur en valeur valable
  displayValue(cell, raw) {
    const format = cell.numFmt ?? '';

    // Exemple : la valeur 12 s’affiche 0012 avec le format 0000.
    if (Number.isSafeInteger(raw) && /^0+$/.test(format)) {
      const sign = raw < 0 ? '-' : '';
      return sign + String(Math.abs(raw)).padStart(format.length, '0');
    }

    return raw;
  }

  //PUBLISHED : Permet de chercher un tag dans toutes les rows 
  async searchRows({filePath,sheet,headerRow = 1,column,value,match = 'exact',offset = 0,limit = 50,}) {

    const normalize = (text) =>
    String(text).trim().normalize('NFC').toLocaleLowerCase('fr-FR');

    if (!Number.isInteger(headerRow) || headerRow < 1) {
      throw new Error('headerRow doit être un numéro de ligne Excel positif.');
    }
    if (!Number.isInteger(offset) || offset < 0 || !Number.isInteger(limit) || limit < 1) {
      throw new Error('offset doit être positif ou nul et limit doit être supérieur à zéro.');
    }
    if (!['exact', 'contains'].includes(match) || (match === 'contains' && typeof value !== 'string')) {
      throw new Error('Utilise exact, ou contains avec une valeur texte.');
    }

    //Lecture fichier xlsx
    const workbook = new ExcelJS.Workbook();
    await workbook.xlsx.readFile(filePath);

    //On sélectionne la sheet 
    const selectedSheet = sheet ? workbook.getWorksheet(sheet) : null;
    if (sheet && !selectedSheet) throw new Error(`Feuille introuvable : ${sheet}`);

    //On vérifie si une sheet est ésélectionnée
    const worksheets = selectedSheet ? [selectedSheet] : workbook.worksheets;
    const scopes = [];

    //Pour toutes les sheet 
    for (const worksheet of worksheets) {
      const headers = new Map();
      const targets = [];

      //on récuèper la colonne et on boucle sur les lignes
      worksheet.getRow(headerRow).eachCell((cell, index) => {

        //On vérifie si la cellule est merge si oui next 
        if (cell.type === ExcelJS.ValueType.Merge) return;
        const header = this.readValue(cell);
        if (typeof header !== 'string' || !header.trim()) return;

        //On récpère le header
        headers.set(index, header.trim());
        if (normalize(header) === normalize(column)) targets.push(index);
      });

      if (targets.length > 1) {
        throw new Error(`En-tête « ${column} » en double dans ${worksheet.name}.`);
      }
      if (targets.length === 1) scopes.push({ worksheet, headers, target: targets[0] });
    }

    if (scopes.length === 0) {
      throw new Error(`En-tête « ${column} » introuvable à la ligne ${headerRow}.`);
    }

    const query = typeof value === 'string' ? normalize(value) : value;
    const result = { file: basename(filePath), rows: [], hasMore: false, nextOffset: null };
    let matched = 0;

    //on boucle sur les scopes, c'est à dire les worksheets sélectionné
    for (const { worksheet, headers, target } of scopes) {
      const lastRow = worksheet.rowCount;

      //On boucle pour trouver la ligne recherchée
      for (let number = headerRow + 1; number <= lastRow; number++) {
        const row = worksheet.findRow(number);
        const cell = row?.findCell(target);
        if (!cell) continue;

        //On lit la valeur
        const raw = this.readValue(cell);
        if (raw == null || raw.error) continue;

        const candidate = typeof query === 'string'
          ? normalize(this.displayValue(cell, raw))
          : raw;

          //On vérifie le match avec la recherche , notamment sur le tag
        const isMatch = match === 'contains'
          ? candidate.includes(query)
          : candidate === query;

        if (!isMatch) continue;
        if (matched++ < offset) continue;

        if (result.rows.length === limit) {
          return { ...result, hasMore: true, nextOffset: offset + limit };
        }

        const columns = new Set(headers.keys());
        row.eachCell((_, index) => columns.add(index));

        const cells = [...columns].sort((a, b) => a - b).map((index) => {
          const current = row.getCell(index);
          const rawValue = this.readValue(current);
          const text = this.displayValue(current, rawValue);

          //On retourne l'adresse de la cellule trouvée
          return {
            cell: current.address,
            header: headers.get(index) ?? null,
            value: rawValue,
            ...(text !== rawValue ? { text } : {}),
          };
        });

        result.rows.push({ sheet: worksheet.name, row: number, cells });
      }
    }

    //On retourne le résultat 
    return result;
  }

  //PUBLISHED : Permet de recherche plusieurs repères PID 
  async lookupRows({filePath,sheet,headerRow = 1,column,values, limitPerValue = 20,}) {
    const normalize = (text) =>
      text.trim().normalize('NFC').toLocaleLowerCase('fr-FR');

    const isSearchValue = (value) =>
      (typeof value === 'string' && value.trim() !== '') ||
      (typeof value === 'number' && Number.isFinite(value)) ||
      typeof value === 'boolean';

    if (!Array.isArray(values) || values.length === 0 || !values.every(isSearchValue)) {
      throw new Error('values doit contenir des textes non vides, des nombres ou des booléens.');
    }
    if (typeof column !== 'string' || !column.trim()) {
      throw new Error('column doit contenir le nom de la colonne.');
    }
    if (!Number.isInteger(headerRow) || headerRow < 1 || headerRow > 1_048_576) {
      throw new Error('headerRow doit être un numéro de ligne Excel valide.');
    }
    if (!Number.isInteger(limitPerValue) || limitPerValue < 1) {
      throw new Error('limitPerValue doit être un entier positif.');
    }

    //On crée la requete 
    const requests = values.map((value) => ({
      value,
      key: typeof value === 'string' ? normalize(value) : value,
    }));

    //on crée la table match
    const matchesByKey = new Map();
    for (const { key } of requests) {
      if (!matchesByKey.has(key)) matchesByKey.set(key, { count: 0, rows: [] });
    }

    //Lecture fichier
    const workbook = new ExcelJS.Workbook();
    await workbook.xlsx.readFile(filePath);

    //Lecture de la sheet
    const worksheets = sheet
      ? workbook.worksheets.filter((item) => item.name === sheet)
      : workbook.worksheets;

    if (sheet && worksheets.length === 0) {
      throw new Error(`Feuille introuvable : ${sheet}`);
    }

    const requestedHeader = normalize(column);
    let columnFound = false;

    //On boucle sur les worksheet
    for (const worksheet of worksheets) {
      const headers = new Map();
      const targets = [];

      worksheet.findRow(headerRow)?.eachCell((cell, index) => {
        if (cell.type === ExcelJS.ValueType.Merge) return;

        const label = this.readValue(cell);
        if (typeof label !== 'string' || !label.trim()) return;

        headers.set(index, label.trim());
        if (normalize(label) === requestedHeader) targets.push(index);
      });

      if (targets.length > 1) {
        throw new Error(`En-tête « ${column} » en double dans ${worksheet.name}.`);
      }
      if (targets.length === 0) continue;

      columnFound = true;
      const [target] = targets;

      //On boucle sur les lignes de la sheet 
      worksheet.eachRow((row, number) => {
        if (number <= headerRow) return;

        //On cherche la cellule cible
        const cell = row.findCell(target);
        if (!cell) return;

        //On lit la velur
        const value = this.readValue(cell);
        if (!isSearchValue(value)) return;

        // Un nombre se recherche par sa valeur brute ou par son affichage en texte.
        const displayedKey = normalize(String(this.displayValue(cell, value)));
        const keys = typeof value === 'string' ? [displayedKey] : [value, displayedKey];
        const buckets = keys.map((key) => matchesByKey.get(key)).filter(Boolean);

        if (buckets.length === 0) return;

        for (const bucket of buckets) bucket.count += 1;
        const bucketsToFill = buckets.filter((bucket) => bucket.rows.length < limitPerValue);
        if (bucketsToFill.length === 0) return;

        const indexes = new Set(headers.keys());
        row.eachCell((_, index) => indexes.add(index));

        //On tri le tableau puis fonction sur le tableau trié
        const cells = [...indexes].sort((a, b) => a - b).map((index) => {
          const current = row.getCell(index);
          const raw = this.readValue(current);
          const text = this.displayValue(current, raw);

          //On renvoi l'adresse de la cellule
          return {
            cell: current.address,
            header: headers.get(index) ?? null,
            value: raw,
            ...(text !== raw ? { text } : {}),
          };
        });

        //On répare le résultat matché
        const match = { sheet: worksheet.name, row: number, cells };
        for (const bucket of bucketsToFill) bucket.rows.push(match);
      });
    }

    if (!columnFound) {
      throw new Error(`En-tête « ${column} » introuvable à la ligne ${headerRow}.`);
    }

    //On retourne le résultat 
    return {
      file: basename(filePath),
      results: requests.map(({ value, key }) => {
        const { count, rows } = matchesByKey.get(key);
        const status = count === 0 ? 'missing' : count === 1 ? 'found' : 'duplicate';

        return { value, status, count, rows, hasMore: count > rows.length };
      }),
    };
  }

  readKey(cell) {
      const value = this.readValue(cell);

      if (typeof value === 'string') return value.trim();
      if (typeof value !== 'number') return '';

      // Avec le format Excel 0000, la valeur numérique 12 donne la clé « 0012 ».
      const format = cell.numFmt ?? '';
      if (Number.isSafeInteger(value) && /^0+$/.test(format)) {
        const sign = value < 0 ? '-' : '';
        return sign + String(Math.abs(value)).padStart(format.length, '0');
      }
      return String(value);
  }

  sameValue(left, right) {
      if (left instanceof Date && right instanceof Date) {
        return left.getTime() === right.getTime();
      }
      if (left?.error && right?.error) return left.error === right.error;
      return left === right;
  }

  async openWorkbook(filePath) {
      const workbook = new ExcelJS.Workbook();
      await workbook.xlsx.readFile(filePath);
      return workbook;
  }

  async readPlcTagComments({ workbook, sheets, headerRow, addressColumn, commentColumn }) {
    const book = await this.openWorkbook(workbook);
    const addressHeader = normalizeTableKey(addressColumn);
    const commentHeader = normalizeTableKey(commentColumn);
    if (addressHeader === commentHeader) {
      throw new Error("Les colonnes d’adresse et de description doivent être distinctes.");
    }

    const byAddress = new Map();
    for (const sheet of sheets) {
      const worksheet = book.getWorksheet(sheet);
      if (!worksheet) throw new Error(`Feuille Excel introuvable : ${sheet}.`);
      const columns = new Map();
      worksheet.findRow(headerRow)?.eachCell((cell, index) => {
        if (cell.type === ExcelJS.ValueType.Merge) return;
        const label = this.readLabel(cell);
        if (!label) return;
        const key = normalizeTableKey(label);
        if (key !== addressHeader && key !== commentHeader) return;
        if (columns.has(key)) throw new Error(`En-tête « ${label} » en double dans ${sheet}.`);
        columns.set(key, index);
      });

      const addressIndex = columns.get(addressHeader);
      const commentIndex = columns.get(commentHeader);
      if (!addressIndex || !commentIndex) {
        throw new Error(`Colonnes « ${addressColumn} » et « ${commentColumn} » attendues dans ${sheet}, ligne ${headerRow}.`);
      }

      worksheet.eachRow((row, number) => {
        if (number <= headerRow) return;
        const addressCell = row.getCell(addressIndex);
        const rawAddress = this.readValue(addressCell);
        if (rawAddress === null && addressCell.type !== ExcelJS.ValueType.Formula) return;
        if (typeof rawAddress === "string" && !rawAddress.trim()) return;
        const location = `${sheet}!${addressCell.address}`;
        if (typeof rawAddress !== "string" || rawAddress.length > 128) {
          throw new Error(`Adresse PLC textuelle attendue dans ${location}.`);
        }

        const address = rawAddress.replace(/\s/gu, "").replace(/^%+/, "").toUpperCase();
        if (!address) throw new Error(`Adresse PLC vide dans ${location}.`);
        const previous = byAddress.get(address);
        if (previous) throw new Error(`Adresse PLC en double : ${location} et ${previous.location}.`);

        const commentCell = row.getCell(commentIndex);
        const text = this.readValue(commentCell);
        if (typeof text !== "string" || !text.trim() || text.length > 1024) {
          throw new Error(`Description textuelle de 1 à 1024 caractères attendue dans ${sheet}!${commentCell.address}.`);
        }
        byAddress.set(address, { address, text, location });
        if (byAddress.size > 200) throw new Error("Le lot dépasse 200 adresses PLC.");
      });
    }

    if (!byAddress.size) throw new Error("Aucune adresse PLC renseignée dans les feuilles sélectionnées.");
    return [...byAddress.values()];
  }


  readTable(workbook, {
      filePath,
      sheet,
      headerRow = 1,
      lastRow = 1_048_576,
    }, keyColumn) {
      const keyHeader = normalizeTableKey(keyColumn);
      if (
        !Number.isInteger(headerRow) || !Number.isInteger(lastRow) ||
        headerRow < 1 || lastRow < headerRow || lastRow > 1_048_576
      ) {
        throw new Error('headerRow et lastRow doivent délimiter des lignes Excel valides.');
      }

      const file = basename(filePath);
      const worksheet = workbook.getWorksheet(sheet);
      if (!worksheet) throw new Error(`Feuille « ${sheet} » introuvable dans ${file}.`);

      const headers = new Map();

      worksheet.findRow(headerRow)?.eachCell((cell, index) => {
        if (cell.type === ExcelJS.ValueType.Merge) return;

        const label = this.readValue(cell);
        if (typeof label !== 'string' || !label.trim()) return;

        const name = normalizeTableKey(label);
        if (headers.has(name)) {
          throw new Error(`En-tête « ${label} » en double dans ${file} / ${worksheet.name}.`);
        }

        headers.set(name, { label: label.trim(), index });
      });

      const keyIndex = headers.get(keyHeader)?.index;
      if (keyIndex === undefined) {
        throw new Error(`Colonne clé « ${keyColumn} » introuvable dans ${file} / ${worksheet.name}.`);
      }

      const rowsByKey = new Map();
      const rowsWithoutKey = [];

      worksheet.eachRow((row, number) => {
        if (number <= headerRow || number > lastRow) return;

        const values = new Map();
        for (const [name, { index }] of headers) {
          values.set(name, this.readValue(row.getCell(index)));
        }

        const empty = [...values.values()].every((value) =>
          value === null || (typeof value === 'string' && !value.trim())
        );
        if (empty) return;

        const key = this.readKey(row.getCell(keyIndex));
        if (!key) {
          rowsWithoutKey.push(number);
          return;
        }

        const normalizedKey = normalizeTableKey(key);
        if (!rowsByKey.has(normalizedKey)) rowsByKey.set(normalizedKey, []);
        rowsByKey.get(normalizedKey).push({ key, row: number, values });
      });

      return { file, sheet: worksheet.name, headers, rowsByKey, rowsWithoutKey };
  }

  outputRow({ key, row, values }, headers) {
      return {
        key,
        row,
        values: Object.fromEntries(
          [...values].map(([name, value]) => [headers.get(name).label, value])
        ),
      };
  }

  //PUBLISHED : Permet de comparer les versions 
  async compareTables({ before, after, keyColumn }) {
    if (typeof keyColumn !== 'string' || !keyColumn.trim()) {
      throw new Error('Indique le nom de la colonne clé.');
    }
    const keyHeader = normalizeTableKey(keyColumn);

    const [oldBook, newBook] = before.filePath === after.filePath
      ? await this.openWorkbook(before.filePath).then((book) => [book, book])
      : await Promise.all([this.openWorkbook(before.filePath), this.openWorkbook(after.filePath)]);

    const oldTable = this.readTable(oldBook, before, keyColumn);
    const newTable = this.readTable(newBook, after, keyColumn);

    const commonColumns = [...newTable.headers.keys()].filter((name) =>
      name !== keyHeader && oldTable.headers.has(name)
    );

    const added = [];
    const removed = [];
    const modified = [];
    const duplicateKeys = [];

    const keys = new Set([...oldTable.rowsByKey.keys(), ...newTable.rowsByKey.keys()]);

    for (const key of keys) {
      const oldRows = oldTable.rowsByKey.get(key) ?? [];
      const newRows = newTable.rowsByKey.get(key) ?? [];
      const [oldRow] = oldRows;
      const [newRow] = newRows;

      if (oldRows.length > 1 || newRows.length > 1) {
        duplicateKeys.push({
          key: newRow?.key ?? oldRow.key,
          beforeRows: oldRows.map(({ row }) => row),
          afterRows: newRows.map(({ row }) => row),
        });
        continue;
      }

      if (!oldRow) {
        added.push(this.outputRow(newRow, newTable.headers));
        continue;
      }

      if (!newRow) {
        removed.push(this.outputRow(oldRow, oldTable.headers));
        continue;
      }

      const changes = [];

      for (const name of commonColumns) {
        const previous = oldRow.values.get(name);
        const current = newRow.values.get(name);

        if (!this.sameValue(previous, current)) {
          changes.push({
            column: newTable.headers.get(name).label,
            before: previous,
            after: current,
          });
        }
      }

      if (changes.length > 0) {
        modified.push({
          key: newRow.key,
          beforeRow: oldRow.row,
          afterRow: newRow.row,
          changes,
        });
      }
    }

    return {
      before: { file: oldTable.file, sheet: oldTable.sheet },
      after: { file: newTable.file, sheet: newTable.sheet },
      added,
      removed,
      modified,
      duplicateKeys,
      rowsWithoutKey: {
        before: oldTable.rowsWithoutKey,
        after: newTable.rowsWithoutKey,
      },
      addedColumns: [...newTable.headers]
        .filter(([name]) => !oldTable.headers.has(name))
        .map(([, { label }]) => label),
      removedColumns: [...oldTable.headers]
        .filter(([name]) => !newTable.headers.has(name))
        .map(([, { label }]) => label),
    };
  }

  async lookup(source, column, value) {
      const result = await this.searchRows({
        filePath: source.filePath,
        sheet: source.sheet,
        headerRow: source.headerRow ?? 1,
        column,
        value,
        match: 'exact',
        limit: 10,
      });

      return {
        rows: result.rows.map((row) => ({ ...row, file: result.file })),
        hasMore: result.hasMore,
      };
    }

  //PUBLISHED : Permet de récupèrer les infos d'un instrument 
  async  getInstrument({ repere, lca, lp }) {
    if (typeof repere !== 'string' || !repere.trim()) {
      throw new Error('Indique un repère instrument, par exemple PT101.');
    }

    const normalize = (text) =>
      text.trim().normalize('NFC').toLocaleLowerCase('fr-FR');

    //On attend le searchRows 
    const instruments = await this.lookup(lca, lca.repereColumn ?? 'Repère', repere);
    const [instrument] = instruments.rows;

    if (!instrument) {
      return { status: 'instrument_not_found', repere };
    }

    //Si les deux mêmes tags sont trouvés 
    if (instruments.rows.length > 1 || instruments.hasMore) {
      return {
        status: 'instrument_ambiguous',
        repere,
        candidates: instruments.rows,
        hasMore: instruments.hasMore,
      };
    }

    //On réucpère les informations du capteurs / actionneurs
    const typeColumn = lca.typeColumn ?? 'Type capteur';
    const typeCells = instrument.cells.filter((cell) =>
      typeof cell.header === 'string' &&
      normalize(cell.header) === normalize(typeColumn)
    );

    if (typeCells.length !== 1) {
      return {
        status: typeCells.length === 0 ? 'type_column_missing' : 'type_column_ambiguous',
        repere,
        column: typeColumn,
        instrument,
      };
    }

    const [typeCell] = typeCells;
    const rawType = typeCell.text ?? typeCell.value;
    const type = typeof rawType === 'number' ? String(rawType) : rawType;

    if (typeof type !== 'string' || !type.trim()) {
      return { status: 'type_missing', repere, instrument };
    }

    const parameters = await this.lookup(lp, lp.typeColumn ?? 'Type capteur', type);
    const [parameterRow] = parameters.rows;
    const result = { repere, type: type.trim(), instrument };

    if (!parameterRow) {
      return { ...result, status: 'parameters_not_found' };
    }

    //On prépare le résultat 
    if (parameters.rows.length > 1 || parameters.hasMore) {
      return {
        ...result,
        status: 'parameters_ambiguous',
        candidates: parameters.rows,
        hasMore: parameters.hasMore,
      };
    }

    return { ...result, status: 'found', parameters: parameterRow };
  }

  /*

  ---------------------------------
    Liste de fonctions 
  ---------------------------------
  //1 workbook 
  get_workbook_info
  list_sheets
  //describe_sheet **
  list_tables
  list_named_ranges
  get_workbook_dependencies

//2 read 
read_cells
read_range
read_rows
read_table
//search_rows **
search_workbooks
//lookup_rows **
query_rows
get_distinct_values
get_cell_details
list_annotations

//croiser et comparer 

profile_table
aggregate_rows
join_tables
find_duplicates
validate_table
validate_references
//compare_tables **
compare_workbooks
audit_formulas
trace_formula

//creation
create_workbook
create_workbook_from_template
copy_workbook
manage_sheets
write_cells
write_range
append_rows
upsert_rows
insert_delete_rows_columns
manage_tables
manage_named_ranges
set_formulas
clear_range
preview_changes
apply_changes

//Mise en forme

format_range
set_conditional_formatting
set_data_validation
configure_sheet_view
configure_print_layout
create_chart
manage_pivot_tables
import_data
export_data
export_pdf
recalculate_workbook
refresh_data_connections

//Ajout métier pour capteurs

//get_instrument **
get_instruments
get_io_mapping
get_scaling_parameters
get_alarm_thresholds
get_device_parameters
validate_io_list
compare_excel_to_tia
prepare_tia_tag_import
build_alarm_matrix
build_io_test_sheet
*/




}

export { ExcelService };