import assert from "node:assert/strict";
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";
import ExcelJS from "exceljs";
import { ExcelService } from "../ExcelService/ExcelService.js";
import manifest from "../package.json" with { type: "json" };

const excel = new ExcelService();
const serverPath = fileURLToPath(new URL("../server.mjs", import.meta.url));

async function workbook(test, write) {
  const folder = await mkdtemp(join(tmpdir(), "automationcompanion-excel-"));
  test.after(() => rm(folder, { recursive: true, force: true }));
  const path = join(folder, "commentaires.xlsx");
  const book = new ExcelJS.Workbook();
  write(book);
  await book.xlsx.writeFile(path);
  return path;
}

function card(book, name) {
  const sheet = book.addWorksheet(name);
  sheet.getRow(2).values = ["N° P&ID", "Description", " Adresse API "];
  return sheet;
}

const selection = {
  headerRow: 2, addressColumn: "ADRESSE API", commentColumn: "DESCRIPTION",
};

test("reads only selected tabs, uses API addresses and preserves exact description text", async t => {
  const path = await workbook(t, book => {
    const di = card(book, "DI01-01");
    di.getRow(3).values = ["FV01-01", "Défaut vanne FV01-01", "%i500.4"];
    di.getRow(4).values = ["FV01-01", "Défaut limite 1  ", "I 500.7"];
    di.getRow(5).values = [null, "Légende", null];
    card(book, "AQ01-01").getRow(3).values = ["FV01-01", "Pilotage soufflage", "%QW506"];
    card(book, "FLN01-01").getRow(3).values = ["FLN", null, "%I500.4"];
  });
  assert.deepEqual(await excel.readPlcTagComments({
    ...selection, workbook: path, sheets: ["DI01-01", "AQ01-01"],
  }), [
    { address: "I500.4", text: "Défaut vanne FV01-01", location: "DI01-01!C3" },
    { address: "I500.7", text: "Défaut limite 1  ", location: "DI01-01!C4" },
    { address: "QW506", text: "Pilotage soufflage", location: "AQ01-01!C3" },
  ]);
});

test("rejects normalized duplicate addresses across tabs before writing", async t => {
  const path = await workbook(t, book => {
    card(book, "Carte 1").getRow(3).values = [null, "Premier", "%IW504"];
    card(book, "Carte 2").getRow(3).values = [null, "Second", "i w504"];
  });
  await assert.rejects(excel.readPlcTagComments({
    ...selection, workbook: path, sheets: ["Carte 1", "Carte 2"],
  }), /en double.+Carte 2!C3.+Carte 1!C3/);
});

test("rejects an addressed row without a comment and an ambiguous header", async t => {
  const path = await workbook(t, book => {
    card(book, "Carte 1").getRow(3).values = ["Tag1", "  ", "%I500.0"];
    card(book, "Carte 2").getCell("D2").value = "DESCRIPTION";
  });
  for (const [sheet, error] of [["Carte 1", /description.+Carte 1!B3/i], ["Carte 2", /en-tête.+en double/i]]) {
    await assert.rejects(excel.readPlcTagComments({ ...selection, workbook: path, sheets: [sheet] }), error);
  }
});

test("publishes the Excel importer in write mode and checks workbook errors before starting the bridge", async t => {
  const path = await workbook(t, book => {
    card(book, "Carte 1").getRow(3).values = ["Tag1", null, "%I500.0"];
  });
  for (const write of ["0", "1"]) {
    const client = new Client({ name: "test-excel-plc-comments", version: "1.0.0" });
    const transport = new StdioClientTransport({
      command: process.execPath, args: [serverPath, ...(write === "1" ? ["--write"] : [])],
      env: { ...process.env, TIA_BRIDGE_EXE: "bridge-absent-for-test" },
    });
    try {
      await client.connect(transport);
      assert.equal(client.getServerVersion().version, manifest.version);
      const name = "tia_import_plc_tag_comments_from_excel";
      const { tools } = await client.listTools();
      assert.equal(tools.some(tool => tool.name === name), write === "1");
      if (write === "0") continue;
      const result = await client.callTool({ name, arguments: {
        pid: 1, plc: "plc-id", filePath: "C:\\copie.ap21", tableId: "table-id", workbook: path, sheets: ["Carte 1"],
      } });
      assert.equal(result.isError, true);
      assert.match(result.content[0].text, /description.+Carte 1!B3/i);
    } finally {
      await client.close();
    }
  }
});
