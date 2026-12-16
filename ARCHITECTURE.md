# Architecture

## Layout

| Path | Contents |
|---|---|
| `spec/LANGUAGE.md` | The language: what a file may say and what each construct means in the engine. |
| `spec/CATALOG.md` | The catalog format: the engine's types, components and nodes, as the checker reads them. |
| `dotnet/src/Resonite.Code` | The .NET reference library: syntax, catalogs, checking, graph layout. |
| `dotnet/src/Resonite.Code.CatalogGenerator` | Writes a catalog from the engine assemblies of a Resonite install. |
| `dotnet/src/Resonite.Code.LanguageServer` | The Language Server Protocol server `resonite-code lsp` runs. |
| `dotnet/src/Resonite.Code.TypeScript` | The TypeScript subset: its own lexer and parser, and the transpiler to Resonite Code. |
| `dotnet/src/Resonite.Code.Cli` | The `resonite-code` command line. |
| `dotnet/tests/Resonite.Code.Tests` | Unit tests, the conformance fixture runner and the command line tests. |
| `dotnet/tests/Resonite.Code.TypeScript.Tests` | The transpiler's tests: example twins, fixture twins, refusals, the `transpile` command. |
| `fixtures/typescript/` | `twins/`: a TypeScript twin of a check fixture and its findings at TypeScript lines. `refusals/`: a file the transpiler refuses and the refusals (`code`, `line`, `column`) it must give. |
| `fixtures/check/` | One `.rcode` file per case and the findings (`code`, `line`) the checker must give for it. Every language implementation runs these. |
| `fixtures/catalog/` | The test catalog the fixtures are checked against. |
| `examples/` | Files that must give no finding. |
| `editors/` | One TextMate grammar and language configuration in `editors/grammar/`, the VS Code, Visual Studio and Sublime Text packages generated from them by `build_editors.py`, the language server clients (`vscode/extension.js` over `vscode/lsp-connection.js`, `sublime/ResoniteCode/LSP.sublime-settings`), and the grammar and client tests in `editors/test/`. |
| `checks/` | Test groups for the Hive change-aware runner, and the changelog generator. |

## Layers

Code in one layer only calls the layers below it.

1. **Syntax** (`Syntax/`): the lexer, the syntax tree and the parser. It knows nothing of the engine. A file that does not parse stops here with one `syntax` finding.
2. **Catalogs** (`Catalogs/`): reads a catalog file and binds a component's type parameters to a text's type arguments. It knows nothing of the syntax beyond type names.
3. **Checking** (`Checking/`): holds a parsed file to a catalog. `ObjectChecker` collects each object's slots, components and ids, then checks members and references once every id is known; `GraphChecker` checks a graph or module against the nodes and the object around it, gives every expression its type and resolves each operator to its node the way the engine's overload search does (`GraphChecker.Types.cs`). The result is the findings, the resolved operators and, for each object, an `ObjectModel`: the slot tree with every component bound to its catalog entry and every member value checked, which is what a writer such as Resonite.Objects consumes.
4. **Graph layout** (`Layout/`): places the nodes of a ProtoFlux graph to be read. It takes a `FluxGraph` of nodes, panel sizes and wires. Each node carries a `NodeContent` (member values, global ports, drive target) for whoever writes the graph; the layout never reads it. `SourceCopies` splits a source read by several ports, `ColumnLayout` places the nodes, and `GraphLayout` puts relays on the wires that still pass through a node and lays the graph out again with them. It is ported from our internal EX0Link mod.
5. **Lowering** (`Lowering/`): `GraphLowering` turns a checked graph into the `FluxGraph` the engine builds for it. Constants become `ValueInput<T>`, `$Path` reads and writes the dynamic variable nodes, `@id.Member` a source node over a global port, a write `ValueWrite<T>` through that source, a drive the field drive node of the field's kind, an operator the node the checker resolved, and a runner given by an expression a drive into the node's runner companion.
6. **Catalog generator** (`Resonite.Code.CatalogGenerator`): loads an install's data model assemblies into a `MetadataLoadContext`, so no engine code runs, and reads them the way the engine does: `ComponentReader` follows `WorkerInitializer` for a component's members, names and version, `MemberWriter` writes each member with the sync objects, keys and delegate signatures it names, `NodeReader` follows `NodeMetadataHelper` for a node's ports and reads its overload group and type constraints, `CoderCapabilities` decodes the `Coder<T>` static constructor through `IlReader` for the types each operator node allows, and `EngineTypeNames` gives each type the name a text writes and the name `TypeManager.EncodeType` saves. It depends on nothing above the catalog format; `CatalogComparison` in the library holds a partial catalog to a generated one.
7. **Language server** (`Resonite.Code.LanguageServer`): `MessageStream` frames JSON-RPC messages, `Server` keeps the open documents and answers the protocol, `CursorContexts` reads what a place in a file is from the tokens before it (so it works on a file that does not parse yet), `CatalogAnswers` turns a place into completions and hover text from the catalog, `SourceText` lexes a document so that a refused line costs only that line, `DocumentIndex` reads the structure from keywords and braces (outline, folding, names and what they refer to, semantic tokens, the types and literals to colour), `SignatureHelp` reads the call a place is in, `QuickFixes` turns findings into edits, and `TypeColors` is the engine's `GetTypeColor` with the contrast lift. `Server.Navigation.cs` answers the requests those serve.
8. **ResoniteLink** (`Resonite.Code.Link`): a running session as a target beside saved records. `SessionFinder` hears the engine's UDP announcements on port 12512; `ObjectPush` turns an `ObjectModel` into ResoniteLink operations as plain JSON (its graphs lowered and laid out, `ObjectPush.Graphs.cs`), with client chosen IDs (`ResoniteLinkService` registers them as given and resolves references at the end of a batch); `LinkClient` sends them through `LinkConnection` (a WebSocket that fails every waiting request when it drops), writes the references to members the text leaves alone in a second batch, and removes a failed push; `ObjectReader` writes a slot read back as text; `PushVerification` compares an object as written with the same object read back, graph slots set aside, and each graph slot with the nodes pushed into it (`PushPlan.Graphs`).
9. **TypeScript** (`Resonite.Code.TypeScript`): a front end over the text. `TsLexer` and `TsParser` read TypeScript into a syntax tree that holds more than the subset, so a loop or a class is refused by name at its place instead of stopping the parse. `Transpiler` collects the flat object statements into each object's slot tree (`Transpiler.cs`, written out by `Transpiler.Objects.cs`), writes graph bodies, steps and modules (`Transpiler.Graphs.cs`) and expressions with Resonite Code's precedence (`Transpiler.Expressions.cs`), and refuses a module that reaches itself (`Transpiler.Recursion.cs`). `RcodeWriter` keeps the TypeScript position of every line it writes; `TypeScriptCheck` runs the checker on the result and gives its findings back at those positions. It produces text only, so a TypeScript file is checked, lowered and pushed by the same code as any `.rcode` file.
10. **Press actions** (`Ui/`): `PressActions.Write` turns a button action (`dynamicImpulse`, `toggleField`, `cycleValue`, `setValue`, `editColor`, one or an array) into the `Button*` components the engine's UIX builder attaches, each held to the catalog: the component, its type argument, its members. A host that writes a UI (Resonite.Objects) passes an `IPressTargets` that resolves the fields and slots a spec names to its own references, and attaches what comes back to the button's slot; a value Code does not write itself (a named colour, a vector) comes from the host through `IPressTargets.Literal`. Every refused action is reported with its element and place, all together.
11. **Command line** (`Resonite.Code.Cli`).

## Sources

What a construct means comes from the engine: the decompiled `FrooxEngine`, `Elements.Core`, `ProtoFlux.Core` and `ProtoFlux.Nodes.FrooxEngine` of the installed build. The specification and code comments name the engine type a rule comes from (`DynamicVariableHelper.IsValidName` for variable paths, `UserUpdateBase` for the host fallback of a per-frame node).

The catalog is generated from an install, so the engine is never copied into this repository. The test catalog is a small hand-written subset; its entries were read from the decompile of the build it names, and a test holds them to the catalog generated from the installed build.

## Conformance

`fixtures/check/` is the contract between implementations. A new language implementation passes when, for every fixture, it reports exactly the findings of its `.expected.json` (as a multiset of code and line), and every example checks clean. A finding code that no fixture expects fails the .NET tests, so each code has a fixture that produces it.
