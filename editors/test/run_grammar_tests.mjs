// Runs the Resonite Code grammar tests with vscode-textmate, the TextMate engine of VS Code.
//
//   npm install && node run_grammar_tests.mjs
//
// Every generated grammar is tested: the VS Code and Visual Studio JSON and the Sublime Text property list.
// 1. Syntax tests: each editors/sublime/ResoniteCode/syntax_test_*.rcode, in Sublime Text's own format, so
//    Sublime's built-in runner reads the same assertions.
// 2. Corpus: every .rcode in examples/ and fixtures/check/ must highlight without an invalid.* scope, except
//    fixtures whose expected findings hold a syntax error.
// Exit 1 on any failure.
import fs from "node:fs";
import path from "node:path";
import { createRequire } from "node:module";
import { fileURLToPath } from "node:url";

const require = createRequire(import.meta.url);
const textmate = require("vscode-textmate");
const oniguruma = require("vscode-oniguruma");

const editorsRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const repositoryRoot = path.resolve(editorsRoot, "..");
const scopeName = "source.rcode";
const grammars = {
  "VS Code": path.join(editorsRoot, "vscode", "syntaxes", "rcode.tmLanguage.json"),
  "Visual Studio": path.join(editorsRoot, "visualstudio", "ResoniteCode", "Syntaxes", "rcode.tmLanguage.json"),
  "Sublime Text": path.join(editorsRoot, "sublime", "ResoniteCode", "ResoniteCode.tmLanguage"),
};
const syntaxTestFolder = path.join(editorsRoot, "sublime", "ResoniteCode");
const corpusFolders = [path.join(repositoryRoot, "examples"), path.join(repositoryRoot, "fixtures", "check")];
const assertionLine = /^\s*\/\/(\s*)(\^+|<-)\s*(.+?)\s*$/;

async function loadGrammar(grammarPath) {
  const registry = new textmate.Registry({
    onigLib: Promise.resolve({
      createOnigScanner: (patterns) => new oniguruma.OnigScanner(patterns),
      createOnigString: (text) => new oniguruma.OnigString(text),
    }),
    loadGrammar: async (requested) =>
      requested === scopeName ? textmate.parseRawGrammar(fs.readFileSync(grammarPath, "utf8"), grammarPath) : null,
  });
  return registry.loadGrammar(scopeName);
}

function tokenizeLines(grammar, text) {
  let state = textmate.INITIAL;
  return text.split(/\r?\n/).map((line) => {
    const result = grammar.tokenizeLine(line, state);
    state = result.ruleStack;
    return { line, tokens: result.tokens };
  });
}

function scopesAt(tokens, column) {
  const token = tokens.find((candidate) => candidate.startIndex <= column && column < candidate.endIndex);
  return token ? token.scopes : [];
}

// A scope selector part matches a scope it is a dot-separated prefix of.
function partMatches(part, scope) {
  return scope === part || scope.startsWith(part + ".");
}

// "a b - c - d": a then b among the scopes, in order, and no scope matching c or d.
export function selectorMatches(selector, scopes) {
  const [positive, ...exclusions] = selector.split(/\s+-\s+/);
  let next = 0;
  for (const part of positive.trim().split(/\s+/)) {
    while (next < scopes.length && !partMatches(part, scopes[next])) next++;
    if (next === scopes.length) return false;
    next++;
  }
  return exclusions.every((exclusion) => !scopes.some((scope) => partMatches(exclusion.trim(), scope)));
}

function runSyntaxTest(grammar, file) {
  const failures = [];
  let assertions = 0;
  let target = null;
  tokenizeLines(grammar, fs.readFileSync(file, "utf8")).forEach(({ line, tokens }, index) => {
    const assertion = index > 0 ? assertionLine.exec(line) : null;
    if (!assertion || !target) {
      target = { line, tokens, number: index + 1 };
      return;
    }
    const [, spacing, marker, selector] = assertion;
    const start = marker === "<-" ? line.indexOf("//") : line.indexOf("//") + 2 + spacing.length;
    const columns = marker === "<-" ? [start] : [...Array(marker.length).keys()].map((offset) => start + offset);
    for (const column of columns) {
      assertions++;
      const scopes = scopesAt(target.tokens, column);
      if (!selectorMatches(selector, scopes)) {
        failures.push(`${path.basename(file)}:${target.number}:${column + 1} '${target.line[column] ?? ""}' wants ${selector}, has ${scopes.join(" ")}`);
      }
    }
  });
  return { assertions, failures };
}

function hasSyntaxFinding(rcodeFile) {
  const expected = rcodeFile.replace(/\.rcode$/, ".expected.json");
  return fs.existsSync(expected) && JSON.parse(fs.readFileSync(expected, "utf8")).findings.some((finding) => finding.code === "syntax");
}

function runCorpus(grammar) {
  const failures = [];
  let checked = 0;
  let skipped = 0;
  for (const folder of corpusFolders) {
    for (const name of fs.readdirSync(folder).filter((entry) => entry.endsWith(".rcode"))) {
      const file = path.join(folder, name);
      if (hasSyntaxFinding(file)) {
        skipped++;
        continue;
      }
      checked++;
      tokenizeLines(grammar, fs.readFileSync(file, "utf8")).forEach(({ tokens }, index) => {
        for (const token of tokens) {
          const invalid = token.scopes.find((scope) => scope.startsWith("invalid."));
          if (invalid) failures.push(`${path.relative(repositoryRoot, file)}:${index + 1}:${token.startIndex + 1} ${invalid}`);
        }
      });
    }
  }
  return { checked, skipped, failures };
}

async function main() {
  await oniguruma.loadWASM(fs.readFileSync(require.resolve("vscode-oniguruma/release/onig.wasm")).buffer);
  const syntaxTests = fs.readdirSync(syntaxTestFolder).filter((name) => /^syntax_test_.*\.rcode$/.test(name));
  let failed = 0;
  for (const [editor, grammarPath] of Object.entries(grammars)) {
    const grammar = await loadGrammar(grammarPath);
    let assertions = 0;
    const failures = [];
    for (const name of syntaxTests) {
      const result = runSyntaxTest(grammar, path.join(syntaxTestFolder, name));
      assertions += result.assertions;
      failures.push(...result.failures);
    }
    const corpus = runCorpus(grammar);
    failures.push(...corpus.failures);
    console.log(`${editor}: ${syntaxTests.length} syntax test file(s), ${assertions} assertions; corpus ${corpus.checked} files, ${corpus.skipped} skipped (syntax error fixtures); ${failures.length} failure(s)`);
    for (const failure of failures) console.log(`  FAIL ${failure}`);
    failed += failures.length;
  }
  process.exit(failed === 0 ? 0 : 1);
}

await main();
