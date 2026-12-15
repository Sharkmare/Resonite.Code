// Drives the VS Code extension's protocol layer (editors/vscode/lsp-connection.js) against the real
// `resonite-code lsp`, built from this repository: initialize, a fixture's diagnostics, completion, hover and a
// clean shutdown. Exit 0 when every check holds, 1 otherwise.
import { createRequire } from "module";
import { execFileSync } from "child_process";
import { readFileSync } from "fs";
import path from "path";
import { fileURLToPath, pathToFileURL } from "url";

const require = createRequire(import.meta.url);
const repository = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
const cliProject = path.join(repository, "dotnet", "src", "Resonite.Code.Cli");
const serverDll = path.join(cliProject, "bin", "Debug", "net11.0", "resonite-code.dll");
const testCatalog = path.join(repository, "fixtures", "catalog", "test-catalog.json");
const fixture = path.join(repository, "fixtures", "check", "unknown_member.rcode");
const PATIENCE_MS = 30000;

const { LspConnection, serverCommand } = require(path.join(repository, "editors", "vscode", "lsp-connection.js"));

let failures = 0;
let checks = 0;
function check(label, holds, detail) {
  checks++;
  if (!holds) failures++;
  console.log(`${holds ? "ok  " : "FAIL"} ${label}${holds ? "" : `: ${detail}`}`);
}

function within(promise, label) {
  return Promise.race([promise, new Promise((_, reject) => setTimeout(() => reject(new Error(`${label} took over ${PATIENCE_MS} ms`)), PATIENCE_MS))]);
}

execFileSync("dotnet", ["build", cliProject, "--nologo", "-v", "q"], { stdio: "ignore" });

const published = new Map();
const waiting = new Map();
const { command, args } = serverCommand(serverDll, repository);
const connection = new LspConnection(command, args, (method, params) => {
  if (method !== "textDocument/publishDiagnostics") return;
  published.set(params.uri, params.diagnostics);
  const resolve = waiting.get(params.uri);
  if (resolve) resolve(params.diagnostics);
});
const diagnosticsFor = (uri) => published.has(uri) ? Promise.resolve(published.get(uri)) : new Promise((resolve) => waiting.set(uri, resolve));

try {
  const initialized = await within(connection.request("initialize", { processId: process.pid, rootUri: null, capabilities: {}, initializationOptions: { catalog: testCatalog } }), "initialize");
  check("initialize answers with hover and completion", initialized.capabilities.hoverProvider === true && !!initialized.capabilities.completionProvider, JSON.stringify(initialized));
  connection.notify("initialized", {});

  const fixtureUri = pathToFileURL(fixture).href;
  const expected = JSON.parse(readFileSync(fixture.replace(/\.rcode$/, ".expected.json"), "utf8")).findings.map((finding) => `${finding.code}@${finding.line}`).sort();
  connection.notify("textDocument/didOpen", { textDocument: { uri: fixtureUri, languageId: "rcode", version: 1, text: readFileSync(fixture, "utf8") } });
  const diagnostics = await within(diagnosticsFor(fixtureUri), "diagnostics");
  const got = diagnostics.map((item) => `${item.code}@${item.range.start.line + 1}`).sort();
  check("a fixture's diagnostics are its expected findings", JSON.stringify(got) === JSON.stringify(expected), `expected ${expected}, got ${got}`);

  const draftUri = "file:///draft.rcode";
  connection.notify("textDocument/didOpen", { textDocument: { uri: draftUri, languageId: "rcode", version: 1, text: "object X {\n  BoxCollider {\n    \n  }\n}\n" } });
  const completion = await within(connection.request("textDocument/completion", { textDocument: { uri: draftUri }, position: { line: 2, character: 4 } }), "completion");
  const labels = completion.items.map((item) => item.label);
  check("completion in a component block lists its members", labels.includes("Size") && labels.includes("Enabled"), labels.join(", "));

  const hover = await within(connection.request("textDocument/hover", { textDocument: { uri: draftUri }, position: { line: 1, character: 4 } }), "hover");
  check("hover on a component names its engine type", !!hover && hover.contents.value.includes("[FrooxEngine]FrooxEngine.BoxCollider"), JSON.stringify(hover));

  let refused = false;
  try {
    await within(connection.request("textDocument/definition", { textDocument: { uri: draftUri }, position: { line: 0, character: 0 } }), "definition");
  } catch (error) {
    refused = true;
  }
  check("an unsupported request is refused, not left hanging", refused, "it was answered");

  const exitCode = await within(connection.stop(), "shutdown");
  check("shutdown then exit ends the server with 0", exitCode === 0, `exit code ${exitCode}`);
} catch (error) {
  check("the session ran to the end", false, error.message);
  connection.process.kill();
}

console.log(`${checks - failures} of ${checks} checks hold`);
process.exit(failures === 0 ? 0 : 1);
