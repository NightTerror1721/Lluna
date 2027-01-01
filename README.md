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
L4: classes (fields, `new`, methods, statics, single inheritance with `super`, `private`/`protected`, `readonly`,
`abstract`, `override`, `implements`, `get`/`set` properties, generic classes, typed metamethod operators) lowered to the
plain Lua metatable idiom on the same lines; enums (inlined constants, auto-numbering, `@flags`, `E:values()`/`E:name(v)`,
`assertNever`) and `x is T` (class, primitive or literal tests, with narrowing).
L5: modules: `require("x")` gives the type of the module's final `return`; `export type/interface/class/enum` are
reached as `mod.T` through a top-level `local mod = require("x")` (classes may extend classes of other modules);
declaration files (`declare global/function/type/class/enum/extension/module`); `lluna build --declarations` writes a
module's `.d.lluna`. The compiler takes host declarations and an `ISourceResolver` (`DirectorySourceResolver` follows
Lua's `?.lluna;?.d.lluna;?.lua;?/init.*` paths).
L6a: host hooks: `LlunaOptions` (checked mode with run-time parameter checks, generic lints LN5001–LN5003, removed globals
LN5004, forbidden metamethods LN4008), host lint rules (`ILintRule`, `SyntaxWalker`, own prefixes such as `POP0001`),
attributes on functions with host handlers (`@hook`), the expected type of a script's `return` (LN2017) and cache keys
(`Fingerprint`, `CacheKey`, `Dependencies`). Since v0.10.1 `EmitWithTypeErrors` keeps the output of a file whose errors
types erase (a published level that must still play). The game side (L6b) waits for the game's Lua runtime (F15.13–F15.16).
L7: tooling: a language service in the library (`Lluna.Tooling.LanguageService`: hover, definition, references,
completion), the language server `lluna lsp` and the VS Code extension in `editors/vscode` (TextMate grammar, language
configuration, LSP client).
L8 (v0.8, second round of types): `void` (= `()`, LN2018/LN2019), results inferred also for recursive functions
(LN2020), `self` as a type in instance members (LN2021), `Record`/`Set`/`NonNil`/`Exclude`/`Extract`/`ReturnType`/
`Parameters`/`Values`, `T[K]` on type parameters, linked results (`(true) | (false, Refusal)`) that narrow together,
numeric `distinct` units through arithmetic, `math.*` and numeric `for`, `@deprecated("note")` (LN3017, also on
members), `---` documentation in hovers and the opt-in lint LN5005 (`--written-results`) for exported functions.
L9 (v0.9): `is` for shapes, interfaces, arrays, maps, tuples and host classes (`@typetest`), `match … when … else … end`
(exhaustive over unions and enums, LN4107), parameter defaults (`n: integer = 1`), `continue`, compound assignment
(`+= -= *= /= //= %= ^= ..=`), `x as T` checked at run time in checked mode, and inferred results for class methods.
L10 (v0.10): optional chains (`a?.b`, `a?.[k]`, `a?:m()`) and `a ?? b` without closures, short functions
(`(x) => x * 2`), interpolated strings (`` `n = {n}` ``), destructuring (`local { x, y } = pos`), reserved words as
field names (`t.end`), `@record` classes (`P.new { x = 1 }`) and number ranges (`type Skill = integer range 0 .. 255`,
literals checked at compile time, parameters and casts at run time in checked mode).
v0.11 (editors): `Lluna.Tooling.SemanticModel` says what every name of a file is (`SemanticKind`, modifiers, signature,
documentation and declaration in whichever file); `LanguageService.DeclarationOf`; completion items carry the same; semantic
tokens and definitions in other files in `lluna lsp`.

## CLI
```
dotnet run --project src/Lluna.Cli -c Release -- check file.lluna        # diagnostics only
dotnet run --project src/Lluna.Cli -c Release -- build file.lluna        # writes file.lua
dotnet run --project src/Lluna.Cli -c Release -- build x.lluna -o out.lua
```
`--kind lua|lluna|d` overrides the kind given by the extension (`.lua`, `.lluna`, `.d.lluna`).
`--path dir` (repeatable) is where `require` looks; `--decl api.d.lluna` (repeatable) adds host declarations;
`lluna lsp` is the language server (stdin/stdout) used by the VS Code extension in `editors/vscode`.
`build --declarations` also writes the module's `.d.lluna`.
`--checked` adds run-time checks, `--lint` the generic lints, `--remove io,math.random` and `--forbid __gc,__mode` act as a
host sandbox, `--expect LevelScript` checks what each file returns against a host type, `--written-results` reports
exported functions whose results are inferred (LN5005).

## Tests
`dotnet test Lluna.sln -c Release`. Golden files in `tests/golden` (`LLUNA_UPDATE_GOLDEN=1` rewrites them);
Lua 5.5.1's own test suite in `tests/lua-testes` must parse and round-trip byte for byte.
