# Lluna
Scripting language that extends the capabilities of Lua. Object-oriented, optional static typing, and much more. Designed for use in Unity.

## Design
Lluna is a typed superset of Lua 5.5: optional static types written as real syntax, checked by a compiler
written in C# and erased to plain Lua 5.5 (same line numbers, zero run-time cost).
Design (approved): [docs/plans/Lluna-TypeSystem.md](docs/plans/Lluna-TypeSystem.md). Grammar: [docs/Grammar.md](docs/Grammar.md).
Diagnostics: [docs/Diagnostics.md](docs/Diagnostics.md).

## Status
L2 (core types): binder with Lua 5.5's own scope rules, type checker (built-ins, literals, unions, functions, tables, aliases,
nil safety, flow narrowing, `--!strict`/`--!nonstrict`/`--!nocheck`) and the Lua 5.5 library declarations.
L3: structural interfaces (`extends`, methods, call signatures), generic functions and types (inference, `f::<T>()`,
constraints, defaults, `Partial`/`Required`/`Readonly`/`Pick`/`Omit`) and `distinct`/`distinct opaque` ids.
Modules, classes and enums come in L4–L5 (their names are `any` until then; `class`/`enum` report LN9004).

## CLI
```
dotnet run --project src/Lluna.Cli -c Release -- check file.lluna        # diagnostics only
dotnet run --project src/Lluna.Cli -c Release -- build file.lluna        # writes file.lua
dotnet run --project src/Lluna.Cli -c Release -- build x.lluna -o out.lua
```
`--kind lua|lluna|d` overrides the kind given by the extension (`.lua`, `.lluna`, `.d.lluna`).

## Tests
`dotnet test Lluna.sln -c Release`. Golden files in `tests/golden` (`LLUNA_UPDATE_GOLDEN=1` rewrites them);
Lua 5.5.1's own test suite in `tests/lua-testes` must parse and round-trip byte for byte.
