# Editor support

Syntax highlighting for Resonite Code (`.rcode`) in VS Code, Visual Studio and Sublime Text. All three read one TextMate grammar, [grammar/rcode.tmLanguage.json](grammar/rcode.tmLanguage.json); the packages below are generated from it.

| Editor | Package | What it gives |
|---|---|---|
| VS Code | [vscode/](vscode/) | highlighting, `//` comment toggling, bracket matching and auto closing, indentation |
| Visual Studio 2022 | [visualstudio/ResoniteCode/](visualstudio/ResoniteCode/) | highlighting |
| Sublime Text 4 | [sublime/ResoniteCode/](sublime/ResoniteCode/) | highlighting, `//` comment toggling |

## Installing

```powershell
python editors/install.py vscode
```

```powershell
python editors/install.py visualstudio
```

```powershell
python editors/install.py sublime
```

Each copies the package into the editor's user folder (`--dry-run` prints where, `--target` picks another folder):

- **VS Code**: `~/.vscode/extensions/sharkmare.resonite-code-1.0.0`. Restart VS Code.
- **Visual Studio**: `%USERPROFILE%\.vs\Extensions\ResoniteCode`, the folder Visual Studio reads TextMate grammars from ([Add editor support for other languages](https://learn.microsoft.com/en-us/visualstudio/ide/adding-visual-studio-editor-support-for-other-languages)). Close and reopen any open `.rcode` file. Comment toggling and bracket settings in Visual Studio need a VSIX with a language configuration, which is planned (see [../ROADMAP.md](../ROADMAP.md)).
- **Sublime Text**: `Packages/ResoniteCode` in Sublime's data folder. Sublime picks it up without a restart.

## What is highlighted

Declarations (`object`, `slot`, `graph`, `module`, `external`, `space`, `var`) and the names they declare, ids after `as`, component types, members being set, calls and node types, type arguments and annotations, `@id.Member` references, `$Path` and `$(Path: Type)` dynamic variables, impulse outputs inside a graph, keywords, strings with their escapes, numbers, operators and comments. An unknown string escape is marked invalid.

A TextMate grammar reads one line at a time and has no catalog, so it highlights by shape: a component is a type at the start of a statement followed by its block, `as` or the end of the statement. A graph is read as a graph when its `{` is on the line of its name. The checker (`resonite-code check`) remains the judge of what a file means.

## Changing the grammar

1. Edit [grammar/rcode.tmLanguage.json](grammar/rcode.tmLanguage.json) or [grammar/language-configuration.json](grammar/language-configuration.json), never a generated copy.
2. Run `python editors/build_editors.py` to write the packages. `--check` exits 1 when a generated file is out of date.
3. Add assertions to [sublime/ResoniteCode/syntax_test_rcode.rcode](sublime/ResoniteCode/syntax_test_rcode.rcode), in Sublime Text's syntax test format.
4. Run the tests:

```powershell
cd editors/test; npm install; node run_grammar_tests.mjs
```

The runner tokenizes with `vscode-textmate`, the engine of VS Code. It runs the syntax tests on each of the three generated grammars and checks that every example and conformance fixture highlights without an `invalid` scope. The fixture whose expected findings hold a syntax error is skipped. Sublime Text runs the same syntax test file itself: open it and press Ctrl+B. Sublime counts each assertion line once (120), the runner counts each marked character (574). A .NET test (`EditorGrammarTests`) holds the grammar's keywords to the lexer's.
