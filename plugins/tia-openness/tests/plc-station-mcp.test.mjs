import assert from "node:assert/strict";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

const serverPath = fileURLToPath(new URL("../server.mjs", import.meta.url));

test("publishes AML inspection and station previews in read-only mode", async () => {
  const client = new Client({ name: "test-station-tools", version: "1.0.0" });
  try {
    await client.connect(new StdioClientTransport({
      command: process.execPath,
      args: [serverPath],
      env: { ...process.env },
    }));
    const names = new Set((await client.listTools()).tools.map(tool => tool.name));
    for (const name of ["tia_inspect_aml", "tia_export_aml", "tia_search_hardware_catalog", "tia_preview_plc_station"]) {
      assert.ok(names.has(name), name);
    }
    for (const name of ["tia_import_aml", "tia_create_project_headless", "tia_create_plc_station", "tia_compile_plc_station",
      "tia_connect_profinet_device", "tia_create_plc_tag_table", "tia_update_plc_tag_comments", "tia_repair_disconnected_et200sp"]) {
      assert.ok(!names.has(name), name);
    }
    const configuration = {
      stationName: "Test", cpuName: "CPU", cpuTypeIdentifier: "OrderNumber:Test/V1.0",
    };
    const preview = async details => client.callTool({
      name: "tia_preview_plc_station",
      arguments: { pid: 1, configuration: { ...configuration, ...details } },
    });
    const duplicate = await preview({
      modules: [
        { name: "DI", typeIdentifier: "OrderNumber:Test/V1.0", slot: 2 },
        { name: "DO", typeIdentifier: "OrderNumber:Test/V1.0", slot: 2 },
      ],
    });
    assert.equal(duplicate.isError, true);
    assert.match(duplicate.content[0].text, /Doublon.+emplacement/);
    const networkAddress = await preview({
      network: { subnet: "PN Test", address: "192.0.2.0", mask: "255.255.255.0" },
    });
    assert.equal(networkAddress.isError, true);
    assert.match(networkAddress.content[0].text, /adresse d’hôte/);
  } finally {
    await client.close();
  }
});

test("publishes existing-station writes only in write mode and rejects invalid tag plans", async () => {
  const client = new Client({ name: "test-existing-station-tools", version: "1.0.0" });
  try {
    await client.connect(new StdioClientTransport({
      command: process.execPath,
      args: [serverPath, "--write"],
      env: { ...process.env },
    }));
    const names = new Set((await client.listTools()).tools.map(tool => tool.name));
    assert.ok(names.has("tia_connect_profinet_device"));
    assert.ok(names.has("tia_create_plc_tag_table"));
    assert.ok(names.has("tia_repair_disconnected_et200sp"));
    assert.ok(names.has("tia_update_plc_tag_comments"));
    const tagComment = { name: "ZS01_01", dataType: "Bool", address: "%I52.0", expectedText: "", text: "Porte fermée" };
    const updateComments = async tags => client.callTool({
      name: "tia_update_plc_tag_comments",
      arguments: { pid: 1, plc: "plc-id", filePath: "C:\\copie.ap21", tableId: "table-id", plcTagComments: tags },
    });
    const duplicateComment = await updateComments([tagComment, { ...tagComment, name: "zs01_01" }]);
    assert.equal(duplicateComment.isError, true);
    assert.match(duplicateComment.content[0].text, /Doublon.+nom de tag PLC/);
    const staleGuardMissing = await updateComments([{ ...tagComment, expectedText: undefined }]);
    assert.equal(staleGuardMissing.isError, true);
    assert.match(staleGuardMissing.content[0].text, /expectedText/);

    const createTable = async tags => client.callTool({
      name: "tia_create_plc_tag_table",
      arguments: { pid: 1, plc: "plc-id", filePath: "C:\\copie.ap21", plcTagTable: { name: "IO_CH01", tags } },
    });
    const tag = { name: "ZS01_01", dataType: "Bool", address: "%I52.0" };
    const duplicate = await createTable([tag, { ...tag, name: "ZS01_02", address: "%i52.0" }]);
    assert.equal(duplicate.isError, true);
    assert.match(duplicate.content[0].text, /Doublon.+adresse de tag PLC/);
    const invalidAddress = await createTable([{ ...tag, address: "%M52.0" }]);
    assert.equal(invalidAddress.isError, true);
    assert.match(invalidAddress.content[0].text, /adresse E\/S explicite/);
    const missingInterface = await client.callTool({
      name: "tia_connect_profinet_device",
      arguments: { pid: 1, plc: "plc-id", filePath: "C:\\copie.ap21", objectId: "device-id",
        controllerInterface: "X1", ioSystem: "PROFINET IO-System" },
    });
    assert.equal(missingInterface.isError, true);
    assert.match(missingInterface.content[0].text, /deviceInterface/);
    const invalidRemap = await client.callTool({
      name: "tia_repair_disconnected_et200sp",
      arguments: { pid: 1, plc: "plc-id", filePath: "C:\\copie.ap21", objectId: "device-id",
        controllerInterface: "X1", deviceInterface: "IE1", ioSystem: "PROFINET IO-System",
        moduleAddresses: [{ name: "DI01-01", inputStartByte: 52, outputStartByte: 44 }],
        plcTagTable: { name: "IO_CH01", tags: [tag] } },
    });
    assert.equal(invalidRemap.isError, true);
    assert.match(invalidRemap.content[0].text, /exactement une adresse/);
  } finally {
    await client.close();
  }
});
