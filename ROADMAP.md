# Roadmap

Work that is planned but not done. Each section says what is finished when it lands.

## Graphs read back as text

A pushed graph read back from the session (`link read`) as the graph block it came from: node components grouped by their slot, wires followed from the port members, companions and drive proxies folded back into their nodes. Finished when a graph pushed to a live session reads back equal to its text. Module uses lowered as copies of the module's nodes, and constructors of computed values lowered to their Pack nodes, land with it.

## Editor packages

A Visual Studio VSIX that registers the language configuration (comment toggling, brackets, auto closing) beside the grammar, and the VS Code extension published to the Marketplace and Open VSX. Finished when each installs from its store and the grammar tests still run on the packaged grammar.

## Python port

A Python implementation of the parser and checker with the same command line and exit codes, passing every fixture in `fixtures/check/`, with a conformance driver that runs each implementation's command line on the fixtures.

## Rust port

The same for Rust.
