# Roadmap

Work that is planned but not done. Each section says what is finished when it lands.

## Graphs from saved records and with modules

A graph read from a saved record as the graph block it came from, as one in a live session already reads. Module uses lowered as copies of the module's nodes, and constructors of computed values lowered to their Pack nodes, land with it, so a graph that uses either can be pushed, read back and edited. Finished when a saved record's graph reads back equal to its text.

## Editor packages

A Visual Studio VSIX that registers the language configuration (comment toggling, brackets, auto closing) beside the grammar, and the VS Code extension published to the Marketplace and Open VSX. Finished when each installs from its store and the grammar tests still run on the packaged grammar.

## Python port

A Python implementation of the parser and checker with the same command line and exit codes, passing every fixture in `fixtures/check/`, with a conformance driver that runs each implementation's command line on the fixtures.

## Rust port

The same for Rust.
