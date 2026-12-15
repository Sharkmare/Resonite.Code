# Resonite.Code

A text language for Resonite objects: slots, components and their members, dynamic variables, ProtoFlux graphs and reusable graph modules, in one file. This repository holds the language specification, a parser and a checker that holds a file to a catalog of the engine's components and nodes.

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
- [examples/](examples/): checked examples.

Building or saving an object is not done here. [Resonite.Objects](https://github.com/Sharkmare/Resonite.Objects) saves a checked object as a ResonitePackage or a BRSON record.

## Checking a file

```powershell
dotnet run --project dotnet/src/Resonite.Code.Cli -- check examples/sliding_door.rcode --catalog fixtures/catalog/test-catalog.json
```

`check` prints one line per finding and exits 0 when there is no error, 1 when there is one and 2 on misuse. `--json` prints the findings as JSON, `--modules FILE` lends a file's modules to the checked files, and the `RESONITE_CODE_CATALOG` environment variable names the catalog when `--catalog` is left out. `parse FILE` only parses.

## Catalogs

The checker needs a catalog of the engine build the object is for. This repository ships none: a catalog describes the engine, and is generated from a Resonite install (planned, see [ROADMAP.md](ROADMAP.md)). [fixtures/catalog/test-catalog.json](fixtures/catalog/test-catalog.json) is a small hand-written catalog for the tests, read from the decompiled engine of the build it names.

## Layout

| Path | Contents |
|---|---|
| `spec/` | the language and catalog specifications |
| `dotnet/` | the .NET reference: library `Resonite.Code`, command line `resonite-code`, tests |
| `fixtures/catalog/` | the test catalog |
| `fixtures/check/` | conformance fixtures: a file and the findings the checker must report for it |
| `examples/` | files that must check clean |
| `editors/` | syntax highlighting for VS Code, Visual Studio and Sublime Text, from one grammar |
| `checks/` | test groups: `python checks/changed_tests.py` runs the tests for what changed |

See [ARCHITECTURE.md](ARCHITECTURE.md) for how the code is layered, [CONTRIBUTING.md](CONTRIBUTING.md) for how to change the language and [AI_POLICY.md](AI_POLICY.md) for using AI tools.

## Editor support

Syntax highlighting for VS Code, Visual Studio and Sublime Text, from one TextMate grammar. Install with `python editors/install.py vscode` (or `visualstudio`, `sublime`). See [editors/README.md](editors/README.md).

## Requirements

- .NET SDK 11

## Testing

```powershell
dotnet test dotnet/Resonite.Code.slnx
```

## License

MIT, see [LICENSE](LICENSE).
