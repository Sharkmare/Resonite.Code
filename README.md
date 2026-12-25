![Exonite: Resonite.Code](docs/brand/exonite-banner.png)

# Resonite.Code

A text language for Resonite objects: slots, components and their members, dynamic variables, ProtoFlux graphs and reusable graph modules, in one file. This repository holds the language specification, a parser and a checker that holds a file to a catalog of the engine's components and nodes.

## Related repositories

- [Resonite.Objects](https://github.com/Sharkmare/Resonite.Objects) authors complete objects in Resonite Code and saves them as ResonitePackages or BRSON records the engine loads. It uses this repository for the text, the parser and the checker.
- [Resonite.Assets](https://github.com/Sharkmare/Resonite.Assets) reads, writes and converts Resonite asset files (meshes, animations, textures, data trees, packages) from .NET, Python and Rust. Resonite.Objects uses it for every file it reads and writes.

This repository stays at the level of the text: what a file may say and whether it holds against the engine. Building or saving an object is the work of Resonite.Objects.

```rcode
object "Sliding Door" as door {
  space Door
  var Door/IsOpen: bool = false

  slot Panel as panel {
    BoxMesh as panel_mesh { Size = float3(1, 2, 0.05) }
    MeshRenderer { Mesh = @panel_mesh }
  }

  slot "Toggle Button" {
    BoxCollider { Size = float3(0.1, 0.1, 0.05) }
    TouchButton as press
  }

  graph "Door Logic" {
    runs HostUser()
    when ButtonEvents(Button = @press).Pressed {
      $Door/IsOpen := !$Door/IsOpen
    }
  }
}
```

- [spec/LANGUAGE.md](spec/LANGUAGE.md): the language, version 1.
- [spec/CATALOG.md](spec/CATALOG.md): the catalog format the checker reads.
- [spec/TYPESCRIPT.md](spec/TYPESCRIPT.md): writing Resonite Code in TypeScript.
- [spec/PYTHON.md](spec/PYTHON.md): writing Resonite Code in Python.
- [examples/](examples/): checked examples.

## Checking a file

```powershell
dotnet run --project dotnet/src/Resonite.Code.Cli -- check examples/sliding_door.rcode --catalog fixtures/catalog/test-catalog.json
```

`check` prints one line per finding and exits 0 when there is no error, 1 when there is one and 2 on misuse. `--json` prints the findings as JSON, `--modules FILE` lends a file's modules to the checked files, and the `RESONITE_CODE_CATALOG` environment variable names the catalog when `--catalog` is left out. `parse FILE` only parses.

## Writing it in TypeScript

`transpile` turns a file of a strict TypeScript subset into Resonite Code and checks it, so an object and its graphs can be written in a familiar syntax and still go through the one checker:

```powershell
dotnet run --project dotnet/src/Resonite.Code.Cli -- transpile examples/typescript/sliding_door.ts --catalog fixtures/catalog/test-catalog.json
```

It writes `sliding_door.rcode` beside the file (or to `--out`) and prints the checker's findings at the TypeScript lines they come from. What ProtoFlux cannot express (loops with no count, recursion, closures, exceptions, properties named at run time) is refused by name, and a refused file writes nothing. [spec/TYPESCRIPT.md](spec/TYPESCRIPT.md) gives the subset and how each construct maps; every example has a TypeScript twin in [examples/typescript/](examples/typescript/).

## Writing it in Python

`transpile` takes a `.py` file of a Python subset the same way; no Python runtime is involved:

```powershell
dotnet run --project dotnet/src/Resonite.Code.Cli -- transpile examples/python/sliding_door.py --catalog fixtures/catalog/test-catalog.json
```

Where an operator means something else in ProtoFlux than in Python, such as `/` on two whole numbers, the file is refused or warned about at that operator. [spec/PYTHON.md](spec/PYTHON.md) gives the subset; every example has a Python twin in [examples/python/](examples/python/).

## Catalogs

The checker needs a catalog of the engine build the object is for. This repository ships none: a catalog describes the engine, so you generate it from your own Resonite install.

```powershell
dotnet run --project dotnet/src/Resonite.Code.Cli -- catalog --out resonite.catalog.json
```

`catalog` finds the install through `--resonite DIRECTORY`, else the `RESONITE_PATH` environment variable when it is set, else Steam's default folder. It reads the engine assemblies as metadata, the way the engine builds its own member tables, and runs none of their code. Every component, ProtoFlux node and the types they use go into the catalog; what it had to leave out (two types of one name, a type the engine does not encode) is reported on standard error.

[fixtures/catalog/test-catalog.json](fixtures/catalog/test-catalog.json) is a small hand-written catalog for the tests. A test generates the catalog of the installed build and holds the test catalog to it entry by entry.

## Laying out graphs

A graph built from text has no positions, and a graph nobody can follow in the world is unfinished. `Resonite.Code.Layout` places the nodes of a ProtoFlux graph to be read, with a column layout ported from our internal EX0Link mod:

- a statement is a band, the bands follow each other downwards, and the node an impulse fires stands one column right of the node that fires it
- what a node reads stands one column left, stacked in port order; a source read from several places stands behind the plane beside its first reader
- a value read far from the action that makes it comes in front of the plane; a fan of such readers sends the action behind it instead
- a graph taller than wide wraps into blocks of columns side by side, a roughly square page
- every node is sized as the engine draws its panel, and stands flush with its column's right edge

Two options decide what the layout may add to the graph:

- `Relays` (on by default): a wire that would still pass through a node in the reading plane gets a relay in front of the plane, halfway along it, typed from the port it serves (`ValueRelay<T>`, `ObjectRelay<T>`, `CallRelay`, `AsyncCallRelay`, `ContinuationRelay`). A wire no relay fits keeps its wire and is listed.
- `Inputs`: `Split` (the default) copies a constant, a field source or a small tree of function nodes over them once per further reader, so each reader has its own and no wire fans across the graph; `Shared` keeps one source for every reader, for the smaller node count. A copy is never made of a node with state, a node in an impulse chain or a node a drive targets.

```csharp
var result = GraphLayout.LayOut(graph, new LayoutOptions { Relays = true, Inputs = InputSources.Shared });
// result.Positions: node id to (x, y, z) in metres; result.Graph: the graph with its copies and relays
```

The layout takes a graph of nodes and wires (`FluxGraph`). Turning a graph written in Resonite Code into engine nodes is planned (see [ROADMAP.md](ROADMAP.md)).

## Press actions

`Resonite.Code.Ui.PressActions.Write(action, targets, catalog, label)` writes what a UI button does when pressed as the components the engine's UIX builder attaches for it: `ButtonToggle` for `toggleField`, `ButtonValueSet<T>` for `setValue`, `ButtonValueCycle<T>` for `cycleValue`, `ButtonEditColorX` for `editColor` and `ButtonDynamicImpulseTrigger` for `dynamicImpulse`. The action is one object or an array. `targets` resolves the fields and slots the action names to the caller's own references, and what comes back is the component type and its members in order, a member holding either Code text or a reference from `targets`. An action the catalog or the field types refuse throws a `PressActionException` listing every problem with the element and the place in the action.

## UI blocks

A `ui` block writes a UIX interface as text (see [spec/LANGUAGE.md](spec/LANGUAGE.md#ui-blocks)). `resonite-code ui lower FILE` checks it and writes the JSON spec it stands for, `resonite-code ui print SPEC.json` writes a spec as a block, and `Resonite.Code.Ui.UiText.Read(text)` does the first for a host that writes UIX. [fixtures/ui/specs](fixtures/ui/specs) holds each spec beside its text.

## Layout

| Path | Contents |
|---|---|
| `spec/` | the language and catalog specifications |
| `dotnet/` | the .NET reference: library `Resonite.Code`, the catalog generator `Resonite.Code.CatalogGenerator`, the language server `Resonite.Code.LanguageServer`, the scripting back end `Resonite.Code.Scripting` and its front ends `Resonite.Code.TypeScript` and `Resonite.Code.Python`, command line `resonite-code`, tests |
| `fixtures/catalog/` | the test catalog |
| `fixtures/check/` | conformance fixtures: a file and the findings the checker must report for it |
| `examples/` | files that must check clean, and their twins in `examples/typescript/` and `examples/python/` |
| `fixtures/typescript/` | TypeScript twins of the check fixtures (`twins/`) and the transpiler's refusals (`refusals/`), each with the findings it must give |
| `fixtures/python/` | Python twins of the TypeScript twins (`twins/`), the refusals (`refusals/`) and the operators whose meaning differs (`meaning/`) |
| `editors/` | syntax highlighting for VS Code, Visual Studio and Sublime Text, from one grammar, and the language server clients of VS Code and Sublime Text |
| `checks/` | test groups: `python checks/changed_tests.py` runs the tests for what changed; `python checks/changelog.py --write` writes CHANGELOG.md |

See [ARCHITECTURE.md](ARCHITECTURE.md) for how the code is layered, [CONTRIBUTING.md](CONTRIBUTING.md) for how to change the language and [AI_POLICY.md](AI_POLICY.md) for using AI tools.

## Editor support

Syntax highlighting for VS Code, Visual Studio and Sublime Text, from one TextMate grammar. Install with `python editors/install.py vscode` (or `visualstudio`, `sublime`). See [editors/README.md](editors/README.md).

## Language server

`resonite-code lsp` serves the Language Server Protocol on standard input and output: the checker's findings as diagnostics while you type, completion of component types, members, enum values, node types and ports from the catalog, inside a `ui` block the element types, props, style keys, value types, bind targets and press kinds of the UIX vocabulary (given `uiVocabulary` in the initialization options), and hover with each member's kind and type, each node's ports and each type's engine name. Modules declared in one open file are lent to the others.

It also answers, from the text's own structure so it keeps working while a file does not parse:

| Request | What it gives |
|---|---|
| signature help | inside `Node(` or a module use, the ports with their types, and which one the place is writing: the port named before `=`, else the one whose name is being typed, else the first not yet given |
| definition, references, rename | `as` ids (followed through `@id` and `@id.Member`, one object at a time), `let`, node and `in`/`out` names of a graph, modules and their ports in every open file, and dynamic variable paths. A rename to a keyword, to something that is not a name, or to a name already declared where the old one is, is refused |
| document symbols | objects, slots, components, spaces, variables and externals; graphs with `runs`, `in`, `out`, `let`, `drive` and each `when` chain step by step; modules |
| folding | every block, a call or list spread over lines, and runs of `//` comment lines |
| quick fixes | a finding that names close matches (an unknown component, node, type, member, name or slot property) offers each of them; `missing-runner` offers `runs GetActiveUserSelf()` as the graph's first line |
| semantic tokens | keywords, types, node calls, ports, ids and names, members, enum values, strings, numbers, operators and comments, in the standard token types every theme colours |
| `resoniteCode/typeColors` | every type and literal with the colour Resonite draws its type in on a ProtoFlux node (`DatatypeColorHelper.GetTypeColor`: primitives by class and rank, vectors and matrices by their element, quaternions, `Slot`, `User`, a nullable at half alpha, any other type a hue from the CRC-32 of its engine name), lifted toward white or black only as far as a contrast of 4.5 on the given `background` needs. A literal takes the type of the value constructor it is an argument of (`float3(1, 2, 3)` holds floats), else its shape's |

These were ported from our internal tools and their tests. The catalog is the client's `initializationOptions.catalog`, else `--catalog`, else `RESONITE_CODE_CATALOG`, else one the server generates from the Resonite install when it starts; with none at all it reports syntax errors only.

The VS Code and Sublime Text packages start it (`install.py` publishes the server into the package). Any other editor with an LSP client runs `resonite-code lsp` for files ending in `.rcode`.

## Running in a session (ResoniteLink)

`resonite-code link` talks to a running Resonite session over ResoniteLink, the engine's own WebSocket protocol, through a WebSocket, JSON and UDP client of its own, written from the protocol. A request whose connection drops fails at once with the reason, and one the session never answers fails after 30 s. Turn ResoniteLink on in a world's session settings; no port needs to be given, because the engine announces each such session on the local network and the client listens for it, as the Unity SDK does.

```powershell
resonite-code link sessions
resonite-code link push examples/sliding_door.rcode
resonite-code link read RCode_1a2b3c4d_door --prefix RCode_1a2b3c4d
resonite-code link verify examples/sliding_door.rcode
resonite-code link edit RCode_1a2b3c4d_door door.rcode --prefix RCode_1a2b3c4d
```

`push` checks the file and refuses one with errors, then builds each object under `--parent` (the world root by default) in one batch, every slot, component and referenced member under an ID it chooses; references to a member the text leaves alone follow in a second batch once the engine has named that member. A push that fails is removed again. `read` prints a slot as an object in text, every persistent member the catalog knows; given the prefix a push printed, the read text keeps the original ids. A graph under the slot reads back as its graph block: the layout's relay nodes and source copies are folded away, a node with more than one reader or more than one firer gets a name, a dynamic variable read or write is written as `$(path: type)`, and a node that fires by itself gets its runner as an argument. That text checks again and pushes to the same graph. One running session connects alone; with several, `--session NAME` picks one, and `--port` skips listening. A graph is pushed as the engine saves one the editor built: a slot named after the graph under the slot it is declared in, each node a component on its own slot at its laid out position, each port a member holding the node or output it reads (or the node it fires), a global port (`UpdatingUser`, `Source`, `VariableName`) through a `GlobalReference<T>` or `GlobalValue<T>` beside its node, and a drive's target on the proxy beside the drive node. A runner given by an expression is driven into its node's `UpdatingUser` companion, with `SkipIfNull` set so the node does not fall back to the host before the drive first runs. A graph that uses a module, or a constructor of values that are not constants (`float3(x, 0, 0)`), is refused, and the push names it on standard error. A push refuses a delegate, because ResoniteLink writes a delegate as a reference, which sets its target and never its method (`ResoniteLinkTranslator.WriteMemberData`), and an array of keyframes, which ResoniteLink has no array for.

`edit` applies a changed file to the object a push made, in place. The graph in the file is matched against the graph in the session by node type, content and the wires around each node; a node that matches keeps its component and its RefID, and only a changed member is written. A node the file adds is created beside the others (its position follows the kept nodes), and a node the file drops is removed once nothing points at it. A member the file sets on a slot or component already there is written when it differs, except a member a graph drives, which the drive owns. The edit refuses a change to the slots and components themselves (a slot added, a component added or removed, a slot renamed), a slot property that differs, and an array longer than the one in the session, because of the `SyncArray.SetFrom` fault below. It prints the nodes kept, added and removed and the members written.

`verify` pushes the file, reads each object back, compares it with the text (every member the text sets) and each graph with the nodes pushed (every node slot, node component and drive proxy), prints each difference and removes the object unless `--keep`. It exits 1 on any difference.

A push writes an array member only when it is empty. Every component's arrays start empty, and the engine cannot grow one through ResoniteLink: `SyncArray.SetFrom` writes the element at `Count` through `this[Count]` where it should append (it tests `Count < index`), which throws. So a push or verify refuses an array with values before it sends anything for any object in the file, and names the member.

## Requirements

- .NET SDK 11
- a Resonite install, for `catalog` and the tests that compare against the engine. Without one those tests report as skipped, and `RESONITE_CODE_REQUIRE_INSTALL=1` makes them fail instead.
- for the live ResoniteLink test, a world with ResoniteLink on (the test machine must be the one running the session, since ResoniteLink listens on localhost only): set `RESONITE_CODE_LINK_SESSION` to its session name and `RESONITE_CODE_CATALOG` to the catalog of that build. The test builds `fixtures/link/round_trip.rcode` there, reads it back, compares and removes it, and while the variable is unset it reports as skipped. The other link tests run against a stand-in host in the test project.

## Testing

```powershell
dotnet test dotnet/Resonite.Code.slnx
```

## License

MIT, see [LICENSE](LICENSE).
