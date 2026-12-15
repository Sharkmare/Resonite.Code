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


  const door = readFileSync(path.join(repository, "examples", "sliding_door.rcode"), "utf8").replace(/\r\n/g, "\n");
  const doorUri = "file:///door.rcode";
  const doorLines = door.split("\n");
  const place = (word, offset = 1) => {
    const line = doorLines.findIndex((text) => text.includes(word));
    return { line, character: doorLines[line].indexOf(word) + offset };
  };
  connection.notify("textDocument/didOpen", { textDocument: { uri: doorUri, languageId: "rcode", version: 1, text: door } });
  await within(diagnosticsFor(doorUri), "door diagnostics");
  const at = (word, offset) => ({ textDocument: { uri: doorUri }, position: place(word, offset) });

  check("initialize announces the navigation features", ["signatureHelpProvider", "definitionProvider", "referencesProvider", "renameProvider",
    "documentSymbolProvider", "foldingRangeProvider", "codeActionProvider", "semanticTokensProvider"].every((name) => initialized.capabilities[name]),
    JSON.stringify(initialized.capabilities));

  const definition = await within(connection.request("textDocument/definition", at("@press", 2)), "definition");
  check("definition of @press is its `as press`", definition.length === 1 && definition[0].range.start.line === place("as press").line, JSON.stringify(definition));

  const rename = await within(connection.request("textDocument/rename", { ...at("@press", 2), newName: "pressed" }), "rename");
  check("rename of press edits its declaration and its use", rename.changes[doorUri].length === 2, JSON.stringify(rename));

  const symbols = await within(connection.request("textDocument/documentSymbol", { textDocument: { uri: doorUri } }), "documentSymbol");
  check("the outline starts at the object", symbols.length === 1 && symbols[0].name === "Sliding Door" && symbols[0].children.length > 0, JSON.stringify(symbols).slice(0, 300));

  const folds = await within(connection.request("textDocument/foldingRange", { textDocument: { uri: doorUri } }), "foldingRange");
  check("the object block folds", folds.some((fold) => fold.startLine === place("object").line), JSON.stringify(folds));

  const signatureUri = "file:///signature.rcode";
  const signatureText = "graph G {\n  let s = ValueSmoothLerp<float3>(Input = float3(0, 0, 0), ";
  connection.notify("textDocument/didOpen", { textDocument: { uri: signatureUri, languageId: "rcode", version: 1, text: signatureText } });
  const signature = await within(connection.request("textDocument/signatureHelp", { textDocument: { uri: signatureUri }, position: { line: 1, character: signatureText.split("\n")[1].length } }), "signatureHelp");
  check("signature help names the next port", signature && signature.activeParameter === 1 && signature.signatures[0].label.includes("Speed: float"), JSON.stringify(signature));

  const fixUri = pathToFileURL(path.join(repository, "fixtures", "check", "unknown_component.rcode")).href;
  connection.notify("textDocument/didOpen", { textDocument: { uri: fixUri, languageId: "rcode", version: 1, text: readFileSync(new URL(fixUri), "utf8") } });
  const fixDiagnostics = await within(diagnosticsFor(fixUri), "fix diagnostics");
  const actions = await within(connection.request("textDocument/codeAction", { textDocument: { uri: fixUri }, range: fixDiagnostics[0].range, context: { diagnostics: fixDiagnostics } }), "codeAction");
  check("a misspelled component offers its close name", actions.some((action) => action.title === "Replace BoxColider with BoxCollider"), JSON.stringify(actions.map((action) => action.title)));

  const tokens = await within(connection.request("textDocument/semanticTokens/full", { textDocument: { uri: doorUri } }), "semanticTokens");
  check("semantic tokens come in fives", tokens.data.length > 0 && tokens.data.length % 5 === 0, `${tokens.data.length} numbers`);

  const colors = await within(connection.request("resoniteCode/typeColors", { textDocument: { uri: doorUri }, background: "#1e1e1e" }), "typeColors");
  const boolColor = colors.colors.find((span) => span.type === "bool" && span.range.start.line === place(": bool").line);
  check("bool takes the engine's grey, lifted on a dark page", !!boolColor && boolColor.engineColor === "#4d4d4d" && boolColor.color !== "#4d4d4d", JSON.stringify(boolColor));

  let refused = false;
  try {
    await within(connection.request("resoniteCode/noSuchRequest", { textDocument: { uri: draftUri }, options: { tabSize: 2, insertSpaces: true } }), "noSuchRequest");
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
