# Roadmap

Work that is planned but not done. Each section says what is finished when it lands.

## Catalog generator

Generate a catalog from a Resonite install, so the checker can be used on any build. Finished when:

- A .NET tool loads the installed engine assemblies and writes every component (its saved members by their saved names, kinds, types, reference targets, version and implemented interfaces), every type a member or port uses (with its encoded name, and the values of an enum) and every ProtoFlux node (inputs, references, outputs, operations, impulse outputs, whether and how it fires by itself).
- A test compares the generated catalog with the hand-written test catalog, entry by entry, so the generator and the test catalog hold each other to the engine.

## Expression types

Give every expression in a graph its type, and resolve each operator to the engine node for its operands (`ValueAdd<float>`, `Mul_Float3_Float`, `ConcatenateString`). Finished when the checker refuses a port given a value of another type, a write of the wrong type, and an operator with no node for its operands, each with a fixture.

With every node known, a graph's statements become a `FluxGraph` (each node's panel size from its catalog ports, each wire's kind from the port it serves), which `GraphLayout` lays out.

## Remaining member kinds

Write delegates, dictionaries, structured list items, `SyncArray` members and type members, which version 1 refuses as `unsupported-member`.

## Editor packages

A Visual Studio VSIX that registers the language configuration (comment toggling, brackets, auto closing) beside the grammar, and the VS Code extension published to the Marketplace and Open VSX. Finished when each installs from its store and the grammar tests still run on the packaged grammar.

## Python port

A Python implementation of the parser and checker with the same command line and exit codes, passing every fixture in `fixtures/check/`, with a conformance driver that runs each implementation's command line on the fixtures.

## Rust port

The same for Rust.
