import { execFile } from "node:child_process";
import { promisify } from "node:util";
import { fileURLToPath } from "node:url";

const execFileAsync = promisify(execFile);
const python = process.platform === "win32" ? "py" : "python3";

const extractPath = fileURLToPath(
    new URL("./extract.py",import.meta.url)
);

const scriptPath = fileURLToPath(
  new URL("./graph.py", import.meta.url)
);

export async function extractData({ source, output }) {
  const args = [extractPath, source, output];

  const { stdout } = await execFileAsync(python, args, {
    encoding: "utf8",
    timeout: 30_000,
    maxBuffer: 8 * 1024 * 1024,
  });

  return JSON.parse(stdout);
}

export async function createGraph({ config, output }) {
  const args = [scriptPath, "build", config, output];

  const { stdout } = await execFileAsync(python, args, {
    encoding: "utf8",
    timeout: 30_000,
    maxBuffer: 8 * 1024 * 1024,
  });

  return JSON.parse(stdout);
}

export async function getNeighbors({ tag, port, network, graphPath }) {
  const args = [scriptPath, "neighbors", graphPath, tag];

  if (port) args.push("--port", port);
  if (network) args.push("--network", network);

  const { stdout } = await execFileAsync(python, args, {
    encoding: "utf8",
    timeout: 30_000,
    maxBuffer: 8 * 1024 * 1024,
  });

  return JSON.parse(stdout);
}


export async function getPath({ tag, port, network, graphPath }) {
  const args = [scriptPath, "path", graphPath, tag];

  if (port) args.push("--port", port);
  if (network) args.push("--network", network);

  const { stdout } = await execFileAsync(python, args, {
    encoding: "utf8",
    timeout: 30_000,
    maxBuffer: 8 * 1024 * 1024,
  });

  return JSON.parse(stdout);
}

export async function getConnections({ tag, port, network, graphPath}) {
  const args = [scriptPath, "connections", graphPath, tag];

  if (port) args.push("--port", port);
  if (network) args.push("--network", network);

  const { stdout } = await execFileAsync(python, args, {
    encoding: "utf8",
    timeout: 30_000,
    maxBuffer: 8 * 1024 * 1024,
  });

  return JSON.parse(stdout);
}