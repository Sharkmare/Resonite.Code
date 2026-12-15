"use strict";

const vscode = require("vscode");
const { LspConnection, serverCommand } = require("./lsp-connection");

const LANGUAGE = "rcode";
const TRIGGER_CHARACTERS = [".", "(", ",", "<", ":"];
const SOURCE = "resonite-code";
const COLOR_DELAY_MS = 300;
// The background the server lifts a dark colour against, by vscode.ColorThemeKind.
const BACKGROUND_OF_THEME = { 1: "#ffffff", 2: "#1e1e1e", 3: "#000000", 4: "#ffffff" };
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

function toLocation(location) {
  return new vscode.Location(vscode.Uri.parse(location.uri), toRange(location.range));
}

function toWorkspaceEdit(changes) {
  const edit = new vscode.WorkspaceEdit();
  for (const [uri, edits] of Object.entries(changes || {}))
    for (const item of edits) edit.replace(vscode.Uri.parse(uri), toRange(item.range), item.newText);
  return edit;
}

function toSymbol(symbol) {
  const item = new vscode.DocumentSymbol(symbol.name, symbol.detail || "", symbol.kind - 1, toRange(symbol.range), toRange(symbol.selectionRange));
  item.children = (symbol.children || []).map(toSymbol);
  return item;
}

/** Draws each type and literal in its engine colour, one decoration type per colour. */
function startTypeColors(context) {
  const decorations = new Map();
  const timers = new Map();
  const decorationFor = (hex) => {
    if (!decorations.has(hex)) decorations.set(hex, vscode.window.createTextEditorDecorationType({ color: hex }));
    return decorations.get(hex);
  };
  const paint = async (editor) => {
    if (!editor || editor.document.languageId !== LANGUAGE) return;
    const background = BACKGROUND_OF_THEME[vscode.window.activeColorTheme.kind] || BACKGROUND_OF_THEME[2];
    const result = await connection.request("resoniteCode/typeColors", { textDocument: { uri: editor.document.uri.toString() }, background });
    const byColor = new Map();
    for (const span of result.colors) {
      if (!byColor.has(span.color)) byColor.set(span.color, []);
      byColor.get(span.color).push(toRange(span.range));
    }
    for (const [hex, decoration] of decorations) if (!byColor.has(hex)) editor.setDecorations(decoration, []);
    for (const [hex, ranges] of byColor) editor.setDecorations(decorationFor(hex), ranges);
  };
  const paintSoon = (document) => {
    clearTimeout(timers.get(document.uri.toString()));
    timers.set(document.uri.toString(), setTimeout(() => {
      for (const editor of vscode.window.visibleTextEditors) if (editor.document === document) paint(editor).catch(() => {});
    }, COLOR_DELAY_MS));
  };
  vscode.window.visibleTextEditors.forEach((editor) => paint(editor).catch(() => {}));
  context.subscriptions.push(
    vscode.window.onDidChangeActiveTextEditor((editor) => paint(editor).catch(() => {})),
    vscode.window.onDidChangeActiveColorTheme(() => vscode.window.visibleTextEditors.forEach((editor) => paint(editor).catch(() => {}))),
    vscode.workspace.onDidChangeTextDocument((event) => paintSoon(event.document)),
    { dispose: () => decorations.forEach((decoration) => decoration.dispose()) },
  );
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
  let semanticLegend;
  try {
    const initialized = await connection.request("initialize", {
      processId: process.pid,
      rootUri: null,
      capabilities: {},
      initializationOptions: catalog ? { catalog } : {},
    });
    semanticLegend = initialized.capabilities.semanticTokensProvider.legend;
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
    vscode.languages.registerSignatureHelpProvider(LANGUAGE, {
      async provideSignatureHelp(document, position) {
        const result = await connection.request("textDocument/signatureHelp", documentParams(document, position));
        if (!result) return undefined;
        const help = new vscode.SignatureHelp();
        help.signatures = result.signatures.map((signature) => {
          const information = new vscode.SignatureInformation(signature.label);
          information.parameters = signature.parameters.map((parameter) => new vscode.ParameterInformation(parameter.label));
          return information;
        });
        help.activeSignature = result.activeSignature;
        help.activeParameter = result.activeParameter;
        return help;
      },
    }, { triggerCharacters: ["(", ","], retriggerCharacters: [","] }),
    vscode.languages.registerDefinitionProvider(LANGUAGE, {
      async provideDefinition(document, position) {
        const result = await connection.request("textDocument/definition", documentParams(document, position));
        return (result || []).map(toLocation);
      },
    }),
    vscode.languages.registerReferenceProvider(LANGUAGE, {
      async provideReferences(document, position, context) {
        const params = { ...documentParams(document, position), context: { includeDeclaration: context.includeDeclaration } };
        return ((await connection.request("textDocument/references", params)) || []).map(toLocation);
      },
    }),
    vscode.languages.registerRenameProvider(LANGUAGE, {
      async prepareRename(document, position) {
        const result = await connection.request("textDocument/prepareRename", documentParams(document, position));
        if (!result) throw new Error("Only an id, a let, node or port name, a module or a dynamic variable can be renamed");
        return { range: toRange(result.range), placeholder: result.placeholder };
      },
      async provideRenameEdits(document, position, newName) {
        const result = await connection.request("textDocument/rename", { ...documentParams(document, position), newName });
        return toWorkspaceEdit(result.changes);
      },
    }),
    vscode.languages.registerDocumentSymbolProvider(LANGUAGE, {
      async provideDocumentSymbols(document) {
        const result = await connection.request("textDocument/documentSymbol", { textDocument: { uri: document.uri.toString() } });
        return (result || []).map(toSymbol);
      },
    }),
    vscode.languages.registerFoldingRangeProvider(LANGUAGE, {
      async provideFoldingRanges(document) {
        const result = await connection.request("textDocument/foldingRange", { textDocument: { uri: document.uri.toString() } });
        return (result || []).map((range) => new vscode.FoldingRange(range.startLine, range.endLine,
          range.kind === "comment" ? vscode.FoldingRangeKind.Comment : undefined));
      },
    }),
    vscode.languages.registerCodeActionsProvider(LANGUAGE, {
      async provideCodeActions(document, range, context) {
        const diagnostics = context.diagnostics.filter((item) => item.source === SOURCE).map((item) => ({
          range: { start: toPosition(item.range.start), end: toPosition(item.range.end) },
          code: item.code, source: item.source, message: item.message,
        }));
        const result = await connection.request("textDocument/codeAction", {
          textDocument: { uri: document.uri.toString() },
          range: { start: toPosition(range.start), end: toPosition(range.end) },
          context: { diagnostics },
        });
        return (result || []).map((item) => {
          const action = new vscode.CodeAction(item.title, vscode.CodeActionKind.QuickFix);
          action.edit = toWorkspaceEdit(item.edit.changes);
          action.isPreferred = item.isPreferred;
          action.diagnostics = context.diagnostics.filter((diagnostic) => (item.diagnostics || []).some((sent) =>
            sent.message === diagnostic.message && sent.range.start.line === diagnostic.range.start.line));
          return action;
        });
      },
    }, { providedCodeActionKinds: [vscode.CodeActionKind.QuickFix] }),
    vscode.languages.registerDocumentSemanticTokensProvider(LANGUAGE, {
      async provideDocumentSemanticTokens(document) {
        const result = await connection.request("textDocument/semanticTokens/full", { textDocument: { uri: document.uri.toString() } });
        return new vscode.SemanticTokens(new Uint32Array(result ? result.data : []));
      },
    }, new vscode.SemanticTokensLegend(semanticLegend.tokenTypes, semanticLegend.tokenModifiers)),
  );
  if (settings.get("typeColors")) startTypeColors(context);
}

async function deactivate() {
  if (connection) await connection.stop();
}

module.exports = { activate, deactivate };
