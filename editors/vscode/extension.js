// Connects .rcode documents to `resonite-code lsp`: diagnostics, completion and hover. The protocol layer is
// lsp-connection.js; this file only maps it onto VS Code's API.
"use strict";

const vscode = require("vscode");
const { LspConnection, serverCommand } = require("./lsp-connection");

const LANGUAGE = "rcode";
const TRIGGER_CHARACTERS = [".", "(", ",", "<", ":"];
let connection;

function toPosition(position) {
  return { line: position.line, character: position.character };
}

function toRange(range) {
  return new vscode.Range(range.start.line, range.start.character, range.end.line, range.end.character);
}

function documentParams(document, position) {
  return { textDocument: { uri: document.uri.toString() }, position: toPosition(position) };
}

async function activate(context) {
  const settings = vscode.workspace.getConfiguration("resoniteCode");
  const output = vscode.window.createOutputChannel("Resonite Code");
  const diagnostics = vscode.languages.createDiagnosticCollection(LANGUAGE);
  const { command, args } = serverCommand(settings.get("serverPath"), context.extensionPath);

  connection = new LspConnection(command, args, (method, params) => {
    if (method !== "textDocument/publishDiagnostics") return;
    diagnostics.set(vscode.Uri.parse(params.uri), params.diagnostics.map((item) => {
      const diagnostic = new vscode.Diagnostic(toRange(item.range), item.message,
        item.severity === 1 ? vscode.DiagnosticSeverity.Error : vscode.DiagnosticSeverity.Warning);
      diagnostic.code = item.code;
      diagnostic.source = item.source;
      return diagnostic;
    }));
  }, (text) => output.append(text));

  const catalog = settings.get("catalog");
  try {
    await connection.request("initialize", {
      processId: process.pid,
      rootUri: null,
      capabilities: {},
      initializationOptions: catalog ? { catalog } : {},
    });
  } catch (error) {
    vscode.window.showErrorMessage(`Resonite Code: the language server did not start (${error.message}). Set resoniteCode.serverPath.`);
    return;
  }
  connection.notify("initialized", {});

  const open = (document) => {
    if (document.languageId !== LANGUAGE) return;
    connection.notify("textDocument/didOpen", {
      textDocument: { uri: document.uri.toString(), languageId: LANGUAGE, version: document.version, text: document.getText() },
    });
  };
  vscode.workspace.textDocuments.forEach(open);
  context.subscriptions.push(
    output,
    diagnostics,
    vscode.workspace.onDidOpenTextDocument(open),
    vscode.workspace.onDidChangeTextDocument((event) => {
      if (event.document.languageId !== LANGUAGE) return;
      connection.notify("textDocument/didChange", {
        textDocument: { uri: event.document.uri.toString(), version: event.document.version },
        contentChanges: [{ text: event.document.getText() }],
      });
    }),
    vscode.workspace.onDidCloseTextDocument((document) => {
      if (document.languageId !== LANGUAGE) return;
      connection.notify("textDocument/didClose", { textDocument: { uri: document.uri.toString() } });
      diagnostics.delete(document.uri);
    }),
    vscode.languages.registerCompletionItemProvider(LANGUAGE, {
      async provideCompletionItems(document, position) {
        const result = await connection.request("textDocument/completion", documentParams(document, position));
        return (result ? result.items : []).map((item) => {
          const completion = new vscode.CompletionItem(item.label, item.kind - 1);
          completion.detail = item.detail;
          return completion;
        });
      },
    }, ...TRIGGER_CHARACTERS),
    vscode.languages.registerHoverProvider(LANGUAGE, {
      async provideHover(document, position) {
        const result = await connection.request("textDocument/hover", documentParams(document, position));
        if (!result) return undefined;
        return new vscode.Hover(new vscode.MarkdownString(result.contents.value), result.range ? toRange(result.range) : undefined);
      },
    }),
  );
}

async function deactivate() {
  if (connection) await connection.stop();
}

module.exports = { activate, deactivate };
