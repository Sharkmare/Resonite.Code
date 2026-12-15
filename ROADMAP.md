# Roadmap

Work that is planned but not done. Each section says what is finished when it lands.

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
