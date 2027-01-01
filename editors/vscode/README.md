# Lluna for VS Code

Highlighting for `.lluna` and `.d.lluna` files (semantic too: locals, parameters, constants, functions, types, hooks and
fields each have their colour in any theme), and the Lluna language server (`lluna lsp`): diagnostics as you type,
hover (types, narrowed where the cursor is), go to definition (also in other files), find references, rename (locals, parameters, classes and enums
with their type names, and globals declared in the file; refused when the new name would change what a name refers to) and completion (fields after `a.b.` and `a:`, names in scope, globals of the library and host
declarations).

## Use it from the repository
1. Build the compiler: `dotnet build src/Lluna.Cli -c Release`.
2. In `editors/vscode`: `npm install`, then open the folder in VS Code and press F5 (or package it with
   `npx @vscode/vsce package` and install the `.vsix`).
3. Settings:
   - `lluna.server.command`: `dotnet`, with `lluna.server.args`: `["<repo>/src/Lluna.Cli/bin/Release/net8.0/Lluna.Cli.dll"]`
     (or `lluna` when it is on the path).
   - `lluna.declarations`: host declaration files, e.g. the game's `pop.d.lluna`.
   - `lluna.paths`: where `require` looks (default: the workspace folder).
   - `lluna.lints`: the generic lints LN5001–LN5003.

Settings are read when the server starts: reload the window after changing them.
