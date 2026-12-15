# Resonite Code for VS Code

Syntax highlighting for Resonite Code (`.rcode`) files: Resonite objects, their slots, components and members, dynamic variables and ProtoFlux graphs as text. It also gives `//` comment toggling, bracket matching and indentation, and through the `resonite-code lsp` language server the checker's findings while you type, completion, hover, signature help with the port being written, go to definition, references and rename of ids and names, the outline, folding, quick fixes and semantic tokens. Types and literals are drawn in the colour Resonite gives their type on a ProtoFlux node, lifted to be readable on the theme's background.

The language is specified at [github.com/Sharkmare/Resonite.Code](https://github.com/Sharkmare/Resonite.Code).

Install it with `python editors/install.py vscode`, which also publishes the language server into the extension's `server/` folder (it runs on the .NET 11 runtime). Settings:

- `resoniteCode.serverPath`: the `resonite-code` command or `resonite-code.dll` to run instead.
- `resoniteCode.catalog`: the catalog to check against. Empty: `RESONITE_CODE_CATALOG`, else a catalog the server generates from your Resonite install.
- `resoniteCode.typeColors`: draw types and literals in Resonite's type colours (on by default).

The grammar files are generated from `editors/grammar/` in that repository; `extension.js` and `lsp-connection.js` are written by hand.
