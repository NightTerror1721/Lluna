# Lluna — optional static types for Lua 5.5: design plan

| Field | Value |
| --- | --- |
| Status | **Approved** (Marc, 2026-12-21) — L0–L10 done; editor tooling v0.11.0 |
| Revision | 17 |
| Last updated | 2027-01-01 |
| Repository | **github.com/NightTerror1721/Lluna** (own repo, Marc 2026-12-21); consumed by Populous: New Beginning as a Unity package (UPM, git URL pinned to a tag) |
| Game roadmap | Before F15.15 (bindings generator emits Lluna declarations) and F19.3 (mods) |
| Depends on | Lua 5.5 runtime (PR #379). Soft: F15.13–F15.17 (host, loader, `require`) |
| Spanish version | https://claude.ai/artifact/6sPrrkmQgXMA2GVQpiPpQG (rev 1) |

## Revision log
| Rev | Date | Change |
| --- | --- | --- |
| 17 | 2027-01-01 | **v0.11.0, editor tooling** for the game's script editor (§6.6): `SemanticModel`, declarations across files, named types in signatures, completion with kinds and declarations, attributes and the contextual words in completion, semantic tokens in `lluna lsp`. Fixed: no hover on `X.f(…)` in a file that uses a module with classes, nor on the left of `=`, options of a call, hooks and type annotations. |
| 16 | 2026-12-23 | **v0.10.1**: a test that shows an optional chain is not nil (`if a?.b then`, `a?.b ~= nil`, `a?.k == "x"`, `a?.b is T`, `type(a?.b) == "table"`, also in parentheses) narrows the target of each optional link to non-nil, so `a.b()` and `a?.b()` are accepted after it (§12.10); 5 review findings fixed. `LlunaOptions.EmitWithTypeErrors` (for L6b: a published level plays despite type errors, API plan Q4): the output is kept when every error could be suppressed, none is LN4016/LN4017 or in an `extends`, and the output parses and binds as Lua 5.5; part of the cache key; CLI `--emit-with-type-errors`. |
| 15 | 2026-12-23 | **L10 merged** (PR #13, v0.10.0; 16 review findings fixed, new LN4109). The second round of types (L8–L10, §12) is complete; of the first plan only L6b (game side) remains. |
| 14 | 2026-12-23 | **L9 merged** (PR #12, v0.9.0; 15 review findings fixed, new LN1035, LN1036, LN4026). **L10 built** (v0.10.0): optional chains `?.`/`?.[k]`/`?:m()`, `??`, short functions `(x) => e`, interpolated strings, destructuring `local { … } = e`, reserved words as field names, `@record` classes, number ranges; as built in §12.10 (new LN1037–LN1040, LN2022, LN2105, LN4027, LN4028, LN4108, LN4109); 16 review findings fixed (reserved names after `?.` and in compound targets and records, `super:` in chains, `;` before statements that start with `(`, narrowing through `?.`, strict range relations for `is`/`as`, calls in helper links, `??` reading early, comments in moved text, templates in call checks, renaming pattern names, completion after `?.`, reserved fields across lines, nested braces in the editor grammar). |
| 13 | 2026-12-23 | **L9 built** (PR #12, v0.9.0): universal `is`, `match`, parameter defaults, `continue`, compound assignment, checked `as`, class methods' inferred results; as built in §12.9 (new LN1030–LN1036, LN3018, LN4026, LN4107); 15 review findings fixed (mutually recursive and lossy `is` tests, tags, classes before their declaration, helpers' classes, method chains and mutual recursion, defaults in method signatures and with `...`, multi-line `match` cases and compound targets, `self.x +=` in `new`, host objects in table tests, `return when`, boolean `match`). |
| 12 | 2026-12-23 | **L8 merged** (PR #11, v0.8.0; 16 review findings fixed: units with floats, `self` through `super`, in type arguments, structural comparisons and written `.d.lluna`, `NonNil<T>`, linked results passed on, LN3017 coverage, nested recursion inferred once). L9 adds class methods' inferred results (§12.8). |
| 11 | 2026-12-23 | **Second round of types approved** (Marc, all recommended answers R1–R10, §12): L8 = 0.8 (results, `void`, `self`, utility types, linked results, the Lua API's needs), L9 = 0.9 (`is` for any type, `match`, parameter defaults, `continue`, compound assignment, checked `as`), L10 = 0.10 (`?.`/`??`, short functions, `@record`, interpolation, destructuring, reserved words as fields, integer ranges). |
| 10 | 2026-12-23 | **L7 merged** (PR #9, v0.7.0; 14 review findings fixed: `lluna lsp --stdio`, Windows `file:` URIs, a bad message no longer stops the server, rename of classes and enums with their type names and refused on collisions or the implicit `self`, completion by scope, open files' unsaved text for `require`). Left: L6b (game repo, after F15.13–F15.16). |
| 9 | 2026-12-23 | **L6a merged** (PR #8, 12 review findings fixed: userdata and nil in checked mode, misspelt hooks in tables built step by step, sandbox rules through `_G`, string keys, `require` and `function mt.__gc()`, not suppressible; cache keys follow every require). **L7** (v0.7.0): language service in the library, `lluna lsp` and the VS Code extension (§6.5). It needs nothing from L6b; built on L6a. |
| 8 | 2026-12-23 | **L5 merged** (PR #7, 20 review findings fixed: modules keyed by full path, classes of other modules reached through the module's value, LN3014, declaration-writer fixes). **L6 split.** The game side needs the Lua runtime of F15.13–F15.16, still pending, so L6 is now L6a (Lluna repo: the hooks a host needs, v0.6.0) and L6b (game repo, after F15.16). L6a: `LlunaOptions`, host lint rules and attributes (attributes on function statements), host diagnostic prefixes, LN5001–LN5004, LN4008 in use, the expected type of a script's `return` (LN2017), checked mode, cache fingerprint and keys (§4.15, §6.3, §6.4). New codes LN2017, LN3015, LN3016, LN5004. |
| 7 | 2026-12-23 | **L4 merged** (PR #6, 27 review findings fixed: constructors lowered to `C.__init` + `C.new`, globals bound to `__lluna_*` locals, LN4021–LN4025, runtime tests in Lua 5.5.1 on CI). L5 (v0.5.0): `require` graph through an `ISourceResolver` (LN3004, LN3005), module type = final `return`, `export` types reached as `mod.T` (LN3006), cross-module class inheritance and `is`, `declare class/enum/extension/module`, `.d.lluna` modules, declaration writer (`lluna build --declarations`, LN3013); see §4.12. |
| 6 | 2026-12-22 | **L3 merged** (PR #5, 24 review findings fixed). L4 (v0.4.0). Classes: the instance type is nominal (a subclass fits its bases; generic classes are invariant), the class value is `typeof C` (`new`, statics, methods). Methods without a return annotation return nothing, or `any...` when their body returns values (annotate them to get results checked). A subclass `new` must start with `super.new(...)` (LN4015); `super.m(self, …)` and `super:m(…)` call the base. A base class must be declared before its subclasses (LN4019) and a class is a local, so code uses it after its declaration (as with `local function`). Lowering: the constructor body becomes `C.__init(self, …)` (defaults first, after `super.new(…)`, which becomes `B.__init(self, …)`), and `C.new(...)` builds the table, sets its metatable once and calls `__init`; a class without `new` inherits its base's `__init`. Field defaults are lowered text placed in `__init` (one line, LN4016; a default may not use a name a `new` parameter hides, LN4021). Globals the lowering needs (`setmetatable`, `type`, `math.type`, `getmetatable`, `rawget`…) are bound to `__lluna_*` locals at line 1 (after a shebang), so a class named like one is safe. LN4005 follows paths (if/else intersect, `error(...)` ends a path, loops assign nothing). Static and instance members share the class table: same name as a base member is LN3003. Metamethods are copied to subclasses (by name when the base is in the file, by a `__*` loop otherwise); properties add `__get`/`__set` tables chained to the base's. `x is T` always uses the per-file helper (the `final` shortcut is not done); a union needs a name or field operand (LN4018); generic classes and structural types cannot be tested (LN4017). Enums: `E:values()`/`E:name(v)` on a known enum inline to table literals; the enum table is emitted only when `E` itself is used as a value. LN4008 (host metamethod rule) stays for L6. |
| 5 | 2026-12-22 | **L2 merged** (PR #4, 30 review findings fixed), tagged v0.2.0. L3 (v0.3.0): type parameters are rigid in bodies (fit only themselves; behave as their constraint, `unknown` without one); generic aliases instantiate lazily (recursive and expanding ones are fine); call inference takes non-function arguments first, then function literals typed with what is known (their results are inferred, not checked against `U`); unbound parameters become their default or `unknown` (LN4202 in strict when a result needs it); constraints LN4201 at use sites and calls. Interfaces are structural aliases (methods take `self: any`, so receivers compare bivariantly); an interface with only call signatures is a function type. `distinct` types are nominal, erased; `as` converts from and to the base. `table` (the any-table escape hatch) now fits every table type. Variance markers `in`/`out` parse but only matter for classes (L4). Review (24 findings) fixed: inference also from the expected result type, callback parameters are contravariant candidates, `any` arguments infer `any`, literals stay literal when the constraint asks for them, type operators on a type parameter (`Partial<T>`, `keyof T`, `T["k"]`) wait for substitution, `extends` conflicts report LN4206. |
| 4 | 2026-12-22 | **L1 merged** (PR #3), tagged v0.1.0. L2 in PR #4 (v0.2.0): binder follows lparser.c 5.5.1 (differential fuzz vs real Lua: 0 mismatches), new codes LN1017–1019, LN1026–1029, LN9005, LN2013–2016, LN2305. Type aliases resolve on demand (forward references; LN3012 for an alias that is its own union member); aliases using `typeof` resolve at their statement; a table field first set to `nil` is `unknown`; `setmetatable({}, C)` with `C.__index = C` gets C's fields; loops join their `break` states. Nonstrict is Luau-like (nil fits all, `{}` is `table`, unannotated = `any`); `@intrinsic` library functions typed by the checker until generics; field-path narrowing (`if u.target then u.target.hp`); expando module locals (`local M = {}` + `function M.f`). Declarations read once per compiler, shared through a frozen type table. §5.8 probe (cloud, Lua test suite, nonstrict): parse 0.8–1 ms, full compile 6–9 ms per 1,000 lines — check-time tuning left for L7. |
| 3 | 2026-12-21 | **L0 merged** (PR #2: repo, package, CI, Grammar.md, Diagnostics.md; review fixes R10, R11, `!` on prefixexp, `declare` lookahead). For L1: `global` is a contextual name, not a reserved word (stock Lua 5.5 defines `LUA_COMPAT_GLOBAL`); erasure = source with type-syntax spans blanked (byte-identical for plain Lua); new code LN9004 for constructs a version does not lower yet. |
| 2 | 2026-12-21 | **Approved by Marc**: Q1–Q12 take the recommended option. From the grammar work of L0 (`docs/Grammar.md`): the variable attribute goes **before** the type (`local x <const>: integer`, because `T <const>` would read as generic arguments); Lua 5.5 named varargs typed as `...args: T`; precedence of `as`/`is` fixed; diagnostics catalogue in `docs/Diagnostics.md`. |
| 1.1 | 2026-12-21 | Lluna lives in its own repository and reaches the game as a Unity package (Marc's choice). §5.1 rewritten (repo layout, package, versioning; MIT licence); game-specific parts (API declarations, game lints, loader adapter) stay in the game repo. |
| 1 | 2026-12-21 | First draft from Marc's brief: own compiler written from scratch in C#, full control of types and structures, optional types that are real syntax (not comments), checked at compile time and **erased** to plain Lua 5.5. Name: *Lluna* ("moon" in Catalan). Teal rejected as base (written in Lua, no control). |

---

## 1. Goal and scope

**Lluna** is a typed superset of Lua 5.5. A `.lluna` file is Lua 5.5 plus type syntax. The Lluna compiler (C#) parses it, checks the types and writes plain Lua 5.5 with **the types removed and every line in the same place**. The game only ever runs plain Lua: types cost nothing at run time.

In scope:
- The language: type syntax, built-in types, how new types are declared (aliases, shapes, interfaces, classes, enums, distinct types), generics, nil safety, narrowing, modules, declaration files.
- The compiler: architecture in C#, emission rules, diagnostics, performance targets, caching.
- Integration: content pipeline (bake), mods (compile at load), `require`, the Lua API declarations generated from C# (`pop.d.lluna`), editor tooling.
- Task plan (L0–L7) and open questions.

Out of scope (explicitly):
- A new VM or bytecode. Lluna emits Lua source for the stock Lua 5.5 interpreter.
- Type-directed optimisation (the output is the same code a person would write).
- Runtime type checks in release builds (only an optional *checked* mode for development, §6.4).
- Coroutines in game scripts (still banned by F15 Q6; the type exists for completeness).

### 1.1 Principles
| # | Principle | Consequence |
| --- | --- | --- |
| P1 | **Every valid Lua 5.5 program is a valid Lluna program** (with `--!nocheck` it is accepted unchanged). | The parser must accept the whole Lua 5.5 grammar, tested on Lua's own test suite. New keywords are *contextual* (§3.1). |
| P2 | **Types are erased.** Type syntax never reaches the output. | Only two constructs produce code: `class` and `enum` (§4.8, §4.9), and both lower to the Lua a person would write by hand. |
| P3 | **Same line numbers.** Output line *n* comes from source line *n*. | Lua error messages and tracebacks point at the `.lluna` line; no source maps needed. |
| P4 | **Optional and gradual.** Unannotated code is inferred; `any` opts out; plain `.lua` files keep working. | Modders can start untyped and add types later. |
| P5 | **Sound where it is cheap, practical where it is not.** | Strict nil, no implicit `any` in strict files, but arrays index to `T` (not `T?`) by default (§4.13). |
| P6 | **One source of truth for the API.** | `pop.d.lluna` is generated from the C# `[LuaApi]` declarations, like the LuaLS stub (F15 plan, Bindings row). |
| P7 | **Fast and allocation-light**, so it can run inside the game for mods. | Span-based lexer, arena AST, interned symbols; targets in §5.8. |
| P8 | **Extensible.** | New built-in types, attributes and lowering rules are data/plug-in points of the compiler (§5.9), not hard-coded switches. |

---

## 2. Current state (verified 2026-12-21)
| Item | State |
| --- | --- |
| Lua runtime | Lua 5.5.1 native, fixed hash seed (PR #379). Integers are 64-bit, `global` declarations exist, `<const>`/`<close>` attributes, `_ENV`. |
| `Populous.Scripting` | 290 lines: `LuaNative`, `LuaState`, `LuaCFunction`, `LuaException`. No host, sandbox, loader or bindings yet (F15.13–F15.17 pending). |
| Lua API | Specified in `Docs/LuaApi/spec/*.yaml` (900 entries, 38 modules, object-oriented: entities, tribes, `ai` groups with properties). Generator F15.15 not built. |
| Typing today | LuaLS annotations planned (`pop.d.lua`), comments only. |
| Research | Teal 0.24.8 evaluated (https://claude.ai/artifact/BZ9oPGLU4FxnwpR4TeAnAt): good model, rejected as base by Marc. Ideas borrowed from Teal, Luau and TypeScript are marked as such. |

---

## 3. Syntax

### 3.1 Contextual keywords
Lua's reserved words stay as they are. Lluna adds **contextual** keywords: they are keywords only in the positions below, and ordinary names everywhere else, so `type(x)`, `local class = 1` or `enum = {}` still work.

| Word | Keyword when | Otherwise |
| --- | --- | --- |
| `type` | statement start, followed by a Name and then `=` or `<` | `type(x)` is still the Lua function |
| `interface`, `class`, `enum`, `declare` | statement start (optionally after `local`/`export`), followed by a Name | names |
| `export` | statement start, followed by `type`/`interface`/`class`/`enum`/`local`/`function` | name |
| `extends`, `implements`, `where` | inside a `class`/`interface` header or a generic parameter list | names |
| `as`, `is` | infix after a complete expression (`e as T`, `e is T`) | names |
| `fun`, `readonly`, `distinct`, `keyof`, `typeof` | inside a type expression | names |
| `private`, `protected`, `public`, `static`, `get`, `set`, `new`, `override`, `abstract` | inside a class body | names |

Why it is unambiguous: in Lua 5.5 two names in a row (`class Squad`) or an expression followed by a name (`x as T`) are syntax errors, so giving them a meaning cannot change any valid Lua program. One exception needs a rule: `x as (T)` would parse in Lua as `x` followed by the call statement `as(T)`. **Rule:** in `.lluna` files `as` and `is` after an expression always start a cast/test; a call to a function named `as` needs parentheses around the callee: `(as)(T)`. `.lua` files are not affected.

### 3.2 Annotations (where types go)
| Place | Syntax | Example |
| --- | --- | --- |
| Local | `local name [<attrib>]: T = e` (attribute before the type) | `local count: integer = 0`, `local k <const>: string = "x"` |
| Multiple locals | each name its own type | `local ok: boolean, why: string? = unit:move(x, z)` |
| Global (5.5 `global`) | `global name: T` | `global pop: Pop` |
| Function parameters | `name: T`, optional `name?: T`, varargs `...: T` or Lua 5.5 named `...args: T` | `function f(a: integer, b?: string, ...: Unit)` |
| Return types | after the parameter list | `function f(): integer`, `function f(): (boolean, string?)` |
| Methods | same, `self` typed implicitly | `function Squad:size(): integer` |
| Anonymous functions | same | `table.sort(us, function(a: Unit, b: Unit): boolean return a.hp < b.hp end)` |
| Generic parameters | `<T, U: Constraint = Default>` after the function or type name | `function first<T>(xs: T[]): T?` |
| Cast (unchecked) | `e as T` | `local u = obj as Unit` |
| Type test (narrows, emits code) | `e is T` | `if thing is Building then … end` |
| Explicit type arguments | `f::<T>(args)` (Lua has no `::` after an expression, so no clash with `<`) | `local m = Map.new::<UnitId, integer>()` |
| Non-nil assertion | `e!` | `local u = byId[id]!` |

The colon after a name is unambiguous: after `local Name`, a parameter name or a closing `)` of a parameter list, Lua never allows `:`. Method calls (`obj:m()`) only follow an expression.

### 3.3 Declarations (statements that declare types)
```lua
type Cell = { x: integer, z: integer }                -- alias / shape
type Handler<T> = fun(event: T): boolean
type UnitId = distinct integer                         -- nominal, erased to integer

interface Damageable
  hp: integer
  readonly maxHp: integer
  takeDamage(self, amount: integer): ()
end

class Squad implements Damageable
  members: Unit[]
  private leader: Unit?
  hp: integer = 0
  readonly maxHp: integer = 0

  new(leader: Unit)
    self.members = { leader }
    self.leader = leader
  end

  takeDamage(amount: integer): ()
    self.hp = math.max(0, self.hp - amount)
  end
end

enum Stance: integer
  Hold = 1, Guard = 2, Aggressive = 3
end

declare function pop.log.info(message: string): ()   -- only in .d.lluna or for host-provided names
```
Block form (`… end`) matches Lua's own style (`function … end`, `do … end`). Fields are `name: Type [= default]`, methods are `name(params): returns … end` (no `function` keyword inside a class or interface body; `self` is implicit and typed).

### 3.4 Directives
File-level comment directives on the first lines (Luau style), so a `.lluna` file is still readable as plain text:

| Directive | Meaning |
| --- | --- |
| `--!strict` | Default for `.lluna`. No implicit `any`; every public function must have parameter types (return types may be inferred). |
| `--!nonstrict` | Unannotated names become `any` instead of an error. |
| `--!nocheck` | Parse and emit only (useful while porting Lua). Default for plain `.lua` files when they are compiled. |
| `--!target 5.5` | Output dialect. Only `5.5` in v1 (extension point). |
| `--@lluna-ignore LN2001` (line comment) | Silences one diagnostic on the next line. Needs a code; a bare ignore is itself a warning. |

---

## 4. The type system

### 4.1 Built-in types
| Type | Values | Notes |
| --- | --- | --- |
| `nil` | `nil` | Only `nil`. |
| `boolean` | `true`, `false` | Literal types `true`/`false` exist. |
| `integer` | Lua 5.5 integer subtype (64-bit) | Literals without `.`/exponent are `integer`. `integer` is a subtype of `number`. |
| `float` | Lua 5.5 float subtype | Literals with `.` or exponent; `/` and `^` always give `float`. |
| `number` | `integer \| float` | `math.type` narrows it. |
| `string` | any string | Literal types: `"Warrior"`. |
| `table` | any table, unknown shape | Escape hatch; fields are `any`. |
| `function` | any function, unknown signature | Escape hatch; calls return `any...`. |
| `thread` | coroutine | Present for completeness (coroutines are banned in game scripts). |
| `userdata` | opaque host object | Usually replaced by a `declare class` (native types, §4.14). |
| `any` | everything, unchecked both ways | Opt-out. Every use is allowed; spreads `any`. |
| `unknown` | everything, checked | Must be narrowed before use (safe `any`). |
| `never` | no value | Result of exhaustive narrowing, functions that always `error()`. |
| `()` | no values | "Returns nothing" for functions. |

**Number rules** (important for our "the API takes integers only" rule):
- `integer op integer` for `+ - * // % & | ~ << >>` → `integer`; `/` and `^` → `float`; mixing with `float` → `float`.
- `integer` is assignable to `number` and `float`? **No to `float`**: `local f: float = 1` is an error (`1.0` is needed) because Lua keeps the subtype and `math.type(f)` would lie.
- The checker knows `math.tointeger(x): integer?`, `math.floor(x: number): integer`, `x // 1` on a float gives `float` (as Lua does).
- Overflow is not checked (Lua wraps, deterministically).

### 4.2 Literal types and unions
- `"attack" | "defend"`, `1 | 2 | 3`, `true`.
- Unions `A | B`, flattened and deduplicated; `T?` is `T | nil`.
- Intersections `A & B` (for shapes and interfaces: has both sets of members).
- `const` locals (`local k <const> = "x"`) keep their literal type; mutable locals widen (`local k = "x"` is `string`), as in TypeScript.

### 4.3 Function types
```lua
type Predicate<T> = fun(value: T): boolean
type Callback = fun(tick: integer, ...: any): ()
type Multi = fun(x: integer): (boolean, string?)     -- several results
type Method = fun(self: Unit, x: integer, z: integer): boolean
```
- Parameters are checked contravariantly, results covariantly (bivariance only under `--!nonstrict`).
- Optional parameters `name?: T`; extra arguments are an error in strict mode; missing trailing optional ones are fine.
- Overloads: a function type can be an intersection of signatures `fun(x: integer): integer & fun(x: string): string`; declarations can repeat `declare function` to overload (resolved in order).
- `self`: methods declared with `:` get `self` of the enclosing type; calling `obj.method()` without `self` is an error (classic Lua bug).

### 4.4 Tables: arrays, maps, tuples, shapes
| Kind | Syntax | Meaning |
| --- | --- | --- |
| Array | `T[]` | Sequence `1..n`; `#a` is `integer`, `a[i]` is `T`, `ipairs` gives `(integer, T)`. |
| Read-only array | `readonly T[]` | Cannot assign elements; **covariant** (`readonly Warrior[]` fits `readonly Unit[]`). Plain arrays are invariant. |
| Map | `{[K]: V}` | `m[k]` is `V?` (missing key is `nil`); `pairs` gives `(K, V)`. |
| Tuple | `[integer, string]` | Fixed-length array with a type per slot. |
| Shape | `{ x: integer, z: integer, label?: string }` | Structural record; extra fields allowed when assigning a variable, rejected for a literal (catches typos, TypeScript rule). |
| Shape with index | `{ name: string, [string]: integer }` | Known fields plus a map part. |
| Mixed | `{ T[] & {n: integer} }` via intersection | e.g. `table.pack` result. |

Table constructors are typed by context (bidirectional): `local c: Cell = { x = 1, z = 2 }` checks the literal against `Cell`; without context the literal gets its own shape type `{ x: integer, z: integer }`.

**Why `T[]` and not Teal's `{T}`:** familiar from C#/Java/TypeScript and clearer next to shapes `{…}` and maps `{[K]: V}`. (Q3.)

### 4.5 Type aliases
`type Name<Params> = TypeExpr`. Structural: an alias is just another name for its type. Recursive aliases are allowed through shapes/functions (`type Tree = { value: integer, children: Tree[] }`).

### 4.6 Distinct (nominal) types
`type UnitId = distinct integer` creates a **new** type with the same runtime values. It solves the main weakness found in Teal: mixing a `BuildingId` where a `UnitId` goes is a compile error.
- Erased to the base type; zero cost.
- A base value becomes distinct only through `as` (`raw as UnitId`) or through API functions that return it.
- A distinct value can be used as its base where the base is expected (read: `id + 1` is an `integer`), **unless** declared `distinct opaque integer`, which hides the base completely (only `==`, `~=` and use as table key).
- Used for every id of the API: `UnitId`, `BuildingId`, `TribeId`, `SpellId`, `Ticks`, `WorldUnits`… (§4.14).

### 4.7 Interfaces
```lua
interface Positioned
  readonly x: integer
  readonly z: integer
end

interface Unit extends Positioned, Damageable
  kind: UnitKind
  move(x: integer, z: integer): (boolean, string?)
end

interface Comparable<T>
  compare(other: T): integer
end
```
- **Structural**: any value with the members fits (shapes, class instances, native types). No `implements` needed to be compatible; `implements` on a class only asks the checker to verify it early (and gives better errors).
- Members: fields (`readonly`, optional `?`), methods (implicit `self`), call signature (`(x: integer): integer` makes the interface callable), index signature (`[string]: integer`).
- Generic, extendable (multiple `extends`), mergeable? **No declaration merging** (TypeScript's merging is confusing); declaration files can use `declare extension Unit … end` for mods that add members (§4.14).

### 4.8 Classes (the first construct that emits code)
A class is a type **and** a value (its constructor table). Syntax in §3.3. Features:
| Feature | Syntax | Notes |
| --- | --- | --- |
| Fields | `name: T [= default]` | Defaults are assigned in the generated constructor before `new`'s body. Every non-optional field must be assigned by the end of `new` (definite assignment check). |
| Constructor | `new(params) … end` | Called as `Squad.new(leader)` (Lua idiom; also `Squad(leader)` if Q8 says so). |
| Methods | `name(params): R … end` | Instance methods, `self` implicit. |
| Static | `static name(...)`, `static name: T = v` | On the class table. |
| Visibility | `private`, `protected`, `public` (default) | Compile time only. Private names are not mangled (erasure). |
| Read-only | `readonly name: T` | Assignable only inside `new`. |
| Inheritance | `class B extends A` | Single inheritance; `super.new(...)`, `super.method(self, ...)`. |
| Abstract | `abstract class`, `abstract name(...): R` | Cannot be instantiated; subclasses must implement. |
| Override | `override name(...)` | Required when shadowing a base method (catches typos). |
| Properties | `get name(): T … end`, `set name(v: T) … end` | See lowering below: costs a metamethod, so only when used. |
| Generic classes | `class Pool<T> … end` | Erased; one runtime table. |
| Metamethods | `__eq(other: Self): boolean`, `__lt`, `__tostring`, `__add`… | Typed operators: `a + b` on a class with `__add` is checked. `__gc`/`__mode`/`__close` are refused in game code (sandbox rule, F15). |
| `is` test | `x is Squad` | Lowers to a metatable chain check (below). |

**Lowering** (what the output looks like; this is exactly the hand-written Lua idiom):
```lua
-- Lluna                                   -- Lua 5.5 output (same lines)
class Squad extends Group                  local Squad = setmetatable({}, { __index = Group }) Squad.__index = Squad
  members: Unit[]                          
  hp: integer = 0                          
  new(leader: Unit)                        function Squad.new(leader) local self = setmetatable({}, Squad) self.hp = 0
    self.members = { leader }                  self.members = { leader }
  end                                      return self end
  size(): integer                          function Squad:size()
    return #self.members                       return #self.members
  end                                      end
end                                        
```
- Instance = plain table with the class as metatable, `__index = Class`. No per-instance closures, no hidden fields.
- With `get`/`set` properties the class's `__index`/`__newindex` become small generated functions (lookup in a property table, then the method table). Classes without properties never pay for it.
- `x is Squad` → a generated local helper `__lluna_is(x, Squad)` that walks the metatable chain (one per file, only if used), or `getmetatable(x) == Squad` when the class is `final`/has no subclasses in the program (optimisation, same result).
- Where the class is declared `local class` (default) it is a local of the chunk; `export class` adds it to the module's returned table (§4.12).

### 4.9 Enums (the second construct that emits code)
```lua
enum Stance: integer            -- integer-backed (default when values are integers)
  Hold = 1, Guard = 2, Aggressive = 3
end

enum Mode: string               -- string-backed
  Attack = "attack", Defend = "defend"
end

@flags
enum Target: integer
  Ground = 1, Air = 2, Water = 4
end
```
- `Stance.Guard` is a **compile-time constant**: the output writes the literal `2` (zero cost, no table lookup). This also fits Marc's "no magic strings" rule: the source says `Stance.Guard`, the runtime sees an integer.
- The enum also exists as a value (a table `{ Hold = 1, … }` plus reverse names) **only if** the program uses it as a value (iteration `Stance:values()`, `Stance:name(v)`, passing `Stance` itself). Otherwise nothing is emitted (P2).
- Values auto-number when omitted (`Hold, Guard` → 1, 2; start configurable `= 0`).
- `@flags` enums allow `|`, `&`, `~` and give the enum type back; plain enums reject arithmetic.
- **Exhaustiveness:** an `if`/`elseif` chain over an enum with a final `else` where the variable narrows to `never` can be asserted with `assertNever(x)` (a built-in that erases to nothing in release and to `error()` in checked mode).
- Enums of the API (`pop.Unit.Warrior`, `pop.AttackMode.Boat`) are declared in `pop.d.lluna` as `declare enum`, so they inline to integers too (the C# values are the single source).

### 4.10 Generics
| Feature | Example | Notes |
| --- | --- | --- |
| Generic functions | `function map<T, U>(xs: T[], f: fun(x: T): U): U[]` | Type arguments inferred from arguments (and from the expected type). |
| Generic types | `type Pair<A, B> = [A, B]`, `interface Queue<T>`, `class Pool<T>` | |
| Constraints | `<T: Damageable>`, `<K: string \| integer>` | `T` must be assignable to the constraint. Several: `<T: A & B>`. |
| Defaults | `<T = integer>` | |
| Explicit arguments | `make::<Unit>()` | When inference has nothing to go on. |
| Variance | Inferred for type aliases and interfaces (from use positions); classes are invariant except `readonly` members. | Same model as TypeScript 4.7+ with explicit `in`/`out` markers available (`<out T>`). |
| Erasure | Generics never emit code. | One function at run time for all `T`. |
| Higher-kinded types | Not in v1. | Rarely needed for scripts. |

### 4.11 Narrowing (flow typing)
The checker follows control flow (per function, a small control-flow graph) and narrows unions:
| Test | Narrows |
| --- | --- |
| `if x then` / `if x ~= nil then` / `if not x then return end` | removes `nil` (and `false`) |
| `type(x) == "string"` (also `"number"`, `"table"`, `"function"`, `"boolean"`, `"nil"`) | to that primitive |
| `math.type(x) == "integer"` | `number` → `integer` (or `float`) |
| `x == Stance.Guard`, `x == "attack"` | literal / enum member |
| `x is Squad` | class (and its subclasses) |
| `x.kind == UnitKind.Warrior` on a union of shapes tagged by `kind` | discriminated union member |
| User type guard `function isUnit(x: unknown): x is Unit` | to `Unit` in the true branch |
| `assert(x)` / `assert(type(x) == "table")` | as `if`, for the rest of the block |
| `error()` / `return` in a branch | the other branch keeps the narrowing |

Assignments inside loops and closures reset narrowing conservatively (as TypeScript does).

### 4.12 Modules
- A file is a module; its type is the type of its final `return` (Lua convention). `require("lib/x")` returns that type.
- `export type` / `export interface` / `export class` / `export enum` make types visible to `require`rs: `local squads = require("lib/squads")` gives the value, and types are reached as `squads.Squad` in type positions (no separate import statement needed). Optional sugar: `local type Squad = require("lib/squads").Squad`.
- Script entry files (level/tribe/element scripts, F15.16) return a table of hooks; the expected type is known from the scope: `return script` is checked against `LevelScript`, `TribeScript` or the element's hook interface, so a misspelt hook (`OnTik`) is an error.
- Cycles in `require` are reported (LN3005).
- Implementation (L5): the compiler takes an `ISourceResolver` (`DirectorySourceResolver` = Lua's `?.lluna;?.d.lluna;?.lua;?/init.*`). Each required module is checked once per compilation, in the same type table (so a class may extend, and `is` may test, a class of another module; at run time it is reached as the field of the module's value that holds it, through the top-level `require` local, LN3014). Classes of `.d.lluna` files are declared classes: they cannot be extended or tested with `is`. `.lua` modules are `any`; a `.d.lluna` module is its declarations (functions and globals are fields of the value); a host `declare module "name"` wins over files. `mod.T` works through a top-level `local mod = require("…")` only. Problems inside a required module are reported when that module is compiled, not in its users (LN3004/LN3005 are). Without a resolver `require` keeps its library type. `LlunaCompiler.WriteDeclarations` / `lluna build --declarations` write a module's `.d.lluna` (non-exported types written structurally, recursive ones cut to `any`; private/protected members left out, no `new` for abstract classes; keys that are not Lua names left out; the value must be a table, LN3013). A `.d.lluna` compiled on its own is checked (unknown types, conflicts).

### 4.13 Nil safety
- `T` never includes `nil`; `T?` does. Default for every `.lluna` in strict mode.
- `m[k]` on a map is `V?`; `a[i]` on an array is `T` by default (practical), `T?` with `--!strictIndex` (Q6).
- Optional chaining is **not** added to the language (it would need code generation); use `if`/`and`: `local hp = u and u.hp` narrows as expected.
- `e!` asserts non-nil (erased; in checked mode becomes `assert(e)`).
- Uninitialised `local x: T` (without value) is an error until definitely assigned on every path.

### 4.14 Declaration files and native types
`.d.lluna` files contain only declarations; they produce no output. Used for:
1. **The game API** — `pop.d.lluna`, generated by the F15.15 bindings generator from the C# `[LuaApi]` declarations, next to the LuaLS `pop.d.lua`.
2. **Mods that publish libraries** — the compiler can write a `.d.lluna` for any `.lluna` module (`lluna --declarations`).
3. **Untyped Lua libraries** — someone writes their types by hand.

Native (host) objects are `declare class`: the runtime value is userdata or a proxy table owned by C#; Lluna only knows its members.
```lua
-- pop.d.lluna (generated; excerpt)
declare type UnitId = distinct opaque integer
declare type TribeId = distinct integer
declare enum UnitKind: integer Brave = 2, Warrior = 3, Preacher = 4, Spy = 5, Firewarrior = 6 end

declare class Unit
  readonly id: UnitId
  readonly kind: UnitKind
  readonly tribe: Tribe
  hp: integer                         -- property implemented in C#
  move(x: integer, z: integer): (boolean, string?)
end

declare class AiPacing
  waveInterval: Ticks
  telegraphTime: Ticks
  reset(): ()
end

declare global pop: Pop
```
- `declare extension Unit … end` lets a mod's declaration file add members that its own C#-free Lua code attaches (e.g. through a metatable the API allows). The checker reports a conflict if two extensions add the same name.

### 4.15 Attributes
`@name(args)` before a declaration. Built-in: `@deprecated("use x")`, `@flags` (enums), `@final` (class), `@inline` (small pure functions may be inlined, opt-in, later), `@hook("OnTick")` (marks a function as a hook implementation, checked against the hook catalogue). The attribute list is a compiler extension point (§5.9): the game can register its own (e.g. `@budget(20000)` read by the loader in a future version).

- Implementation (L6a): attributes go before declarations and before `function`, `local function` and `global function` statements (they are erased). Built in: `@flags` (enums), `@final` (classes), `@intrinsic` (library declarations); `@deprecated` and `@inline` are reserved and have no effect yet. Any other name needs a host `IAttributeHandler` (else LN3015); a built-in on the wrong target is LN3016. A handler gets the attribute, its target, the target's name and (functions) its type.

### 4.16 Type operators (small set)
| Operator | Example | Meaning |
| --- | --- | --- |
| `keyof T` | `keyof Cell` → `"x" \| "z"` | Field names of a shape/interface. |
| `T[K]` | `Cell["x"]` → `integer` | Indexed access. |
| `typeof e` | `typeof defaults` | Type of a value (in type position). |
| `Partial<T>`, `Readonly<T>`, `Required<T>`, `Pick<T, K>`, `Omit<T, K>` | `Partial<AiPacing>` | Built-in generic aliases implemented in the checker. |
Conditional and mapped types are **not** in v1 (too much complexity for scripts; extension point if needed).

### 4.17 Assignability summary
| From → To | Rule |
| --- | --- |
| literal → its base | always |
| `integer` → `number` | yes; `integer` → `float` no |
| `T` → `T?` | yes; `T?` → `T` only after narrowing or `!` |
| shape → shape/interface | structurally (all required members present with assignable types; readonly respected) |
| class instance → interface | structurally; class → class only along `extends` (nominal) |
| `distinct B` → `B` | yes unless `opaque`; `B` → `distinct B` only with `as` |
| anything ↔ `any` | yes both ways |
| anything → `unknown` | yes; `unknown` → T only after narrowing |
| `never` → anything | yes |
| function → function | params contravariant, results covariant, arity rules of §4.3 |

---

## 5. The compiler (C#)

### 5.1 Repository, package and placement
Lluna is a **general-purpose language with its own repository** (github.com/NightTerror1721/Lluna, MIT licence). It knows nothing about Populous: everything game-specific is plugged in from the game through the extension points of §5.9.

| Path (Lluna repo) | What | Build |
| --- | --- | --- |
| `src/Lluna/` | **The compiler library**: lexer, parser, AST, binder, checker, lowerer, emitter, declarations, diagnostics. Namespace `Lluna`. No engine, no reflection, C# 9, netstandard 2.1 API surface. Also the **Unity package**: `package.json` (`com.nightterror.lluna`), `Lluna.asmdef` (`noEngineReferences`, `allowUnsafeCode`) and committed `.meta` files (a git package is immutable: Unity ignores files without `.meta`). | Unity, and `build/Lluna.csproj` (netstandard2.1, compiles `src/Lluna/**/*.cs`; kept outside the package folder so Unity never sees it) |
| `src/Lluna.Cli/` | `lluna check`, `lluna build`, `lluna --declarations`, later `lluna lsp`. | .NET 8 console |
| `tests/Lluna.Tests/` | NUnit tests: unit tests per stage, golden files, Lua 5.5 test-suite round trip (`tests/lua-testes/`, Lua's MIT files), fuzzing, performance probes. | .NET 8 |
| `tests/golden/` | `name.lluna` → `name.expected.lua` + `name.expected.diag`. | data |
| `docs/` | This plan, `Grammar.md` (EBNF), `Diagnostics.md` (catalogue), language guide later. | — |
| `editors/vscode/` | TextMate grammar, then the LSP client (L7). | npm |
| `.github/workflows/` | CI: build + tests on Linux and Windows for every PR. | GitHub Actions |

**Game side** (Populous: New Beginning repo):
| Where | What |
| --- | --- |
| `Packages/manifest.json` | `"com.nightterror.lluna": "https://github.com/NightTerror1721/Lluna.git?path=src/Lluna#v0.x.y"` — pinned to a tag; a version bump is a normal PR in the game. For local work on both at once, Marc can point it to `file:../../Lluna/src/Lluna`. |
| `Populous.Scripting` | `IScriptCompiler` adapter over `Lluna.LlunaCompiler`, used by the loader (F15.16); game `ISourceResolver` (content folders, mods). |
| `Populous.Scripting/Lluna/` | Game lints (`ILintRule`), game attributes (`@hook`, `@budget`), hook-table types. |
| F15.15 generator | Writes `pop.d.lluna` (game repo, generated). |
| `Populous.Editor` | Bake step `.lluna → .lua`, menu *Populous > Lluna > Check all*. |

**Versioning:** semantic versions, tags `vMAJOR.MINOR.PATCH`; `0.x` until L5 is done. The compiler version is part of the cache key (§5.7), so a new version rebuilds cached mod scripts.

### 5.2 Pipeline
```
 source (.lluna / .lua / .d.lluna)
   │ Lexer      UTF-8 bytes → tokens (struct, spans, no strings except interned names)
   │ Parser     recursive descent, full Lua 5.5 + Lluna, error recovery → AST (arena)
   │ Binder     scopes, symbols, declarations, modules, `require` graph
   │ Checker    bidirectional inference, unions, narrowing (CFG per function), generics
   │ Lowerer    class/enum → plain Lua AST nodes (only constructs that emit code)
   │ Emitter    line-preserving writer → Lua 5.5 text
   ▼
 output (.lua) + diagnostics (+ .d.lluna on request)
```
Each stage is a class behind an interface (`ILexer`, `IParser`, `IChecker`, `IEmitter`), so stages are testable alone and replaceable (SOLID, Marc's practices).

### 5.3 Main types (skeletons)
```csharp
public sealed class LlunaCompiler
{
    public LlunaCompiler(LlunaOptions options, ISourceResolver resolver, IDiagnosticSink sink);
    public CompileResult Compile(SourceFile file);                 // one module and what it requires (cached)
    public CheckResult Check(IReadOnlyList<SourceFile> project);   // whole project, no output
}
public readonly struct SourceFile { public readonly string Path; public readonly ReadOnlyMemory<byte> Utf8; public readonly SourceKind Kind; }
public enum SourceKind : byte { Lluna = 0, Lua = 1, Declarations = 2 }
public sealed class LlunaOptions { public Strictness DefaultStrictness; public bool CheckedMode; public bool StrictIndex; public TargetDialect Target; }
public enum Strictness : byte { NoCheck = 0, NonStrict = 1, Strict = 2 }
public interface ISourceResolver { bool TryResolve(string requirePath, string fromFile, out SourceFile file); }   // content folders, mods, declaration roots
public readonly struct Diagnostic { public readonly DiagnosticId Id; public readonly Severity Severity; public readonly TextSpan Span; public readonly string Message; }
public readonly struct TextSpan { public readonly int Start, Length, Line, Column; }
```
Type representation: `TypeId` (int handle) into a `TypeTable` (interned, structural types hashed and shared), so comparing two types is mostly an integer compare and the checker allocates little.

### 5.4 Checker design
- **Bidirectional** inference: `check(expr, expected)` and `infer(expr)`. Literals, table constructors and lambdas use the expected type.
- **Unions/intersections** normalised in `TypeTable` (sorted, flattened, literal-absorbed).
- **Narrowing** with a per-function control-flow graph built by the binder; facts are (symbol → type) maps merged at join points.
- **Generics**: inference by unification over argument types with constraint checking; no higher-kinded types.
- **Relationship cache**: `(source, target) → bool` memoised; recursive types handled with an "assume true while checking" set.
- **Diagnostics**: stable codes, English text, Spanish table later. Ranges: LN1xxx syntax, LN2xxx types, LN3xxx modules, LN4xxx classes/enums, LN9xxx compiler limits.

### 5.5 Emission rules (erasure)
| Source | Output |
| --- | --- |
| `: T` annotations, `<T>` parameters, `::<T>` arguments, `as T`, `!` | removed (spaces kept where needed so tokens do not merge) |
| `type`, `interface`, `declare`, `export type` statements | replaced by empty lines (same count) |
| `local x <const>: T = e` | `local x <const> = e` |
| `global pop: Pop` | `global pop` (Lua 5.5 declaration kept: it is real Lua) |
| `class` | lowered (§4.8); the generated code is packed onto the class's own lines |
| `enum` member use | literal (`2`, `"attack"`) with a trailing `--[[Stance.Guard]]` comment in debug builds |
| `e is T` | helper call or metatable compare |
| checked mode | `assert`s at function entry for parameter types, `e!` → `assert(e)` |
Guarantee **P3**: the emitter writes line by line; if a lowered construct needs more lines than the source has, the extra statements go on the same line separated by spaces (Lua allows it). A test checks `outputLine(n) ⊂ sourceLine(n)` for every golden file.

### 5.6 Errors at run time
Because lines match, a Lua error `lib/squads.lua:42: attempt to index a nil value` points at line 42 of `lib/squads.lluna`. The loader rewrites the chunk name to the `.lluna` path, so the message even names the right file.

### 5.7 Caching and incremental work
- Key = hash(source bytes, compiler version, options, hashes of the `.d.lluna` and modules it requires). Output and diagnostics cached under `Library/LlunaCache/` (editor) or the user data folder (mods).
- In the editor a file watcher rechecks changed files and their dependants only.

### 5.8 Performance targets
| Case | Target |
| --- | --- |
| Lex + parse 1,000 lines | < 1 ms |
| Check + emit a 1,000-line script with `pop.d.lluna` loaded | < 5 ms |
| Load `pop.d.lluna` (900 entries) once | < 20 ms, then shared read-only between compilations |
| Whole base content (est. 200 files) | < 300 ms cold, < 20 ms warm (cache) |
| Allocations | Lexer 0 per token; AST in an arena (one block per file); no LINQ in hot paths |
Measured in the cloud harness (.NET 8) and in the editor (Mono) like the rest of the code.

### 5.9 Extension points
| Point | Interface | Use |
| --- | --- | --- |
| Built-in types and aliases | `IBuiltinTypeProvider` | add `vector`, `Fixed`… later without touching the checker |
| Attributes | `IAttributeHandler` | `@hook`, `@budget`, game-specific checks |
| Lowerings | `ILowering` | `class`, `enum` today; e.g. `match` statement or string interpolation tomorrow |
| Lint rules | `ILintRule` | game rules: no `pairs` on arrays, no float to API, hook names |
| Targets | `IEmitterTarget` | only Lua 5.5 now; keeps the door open |
| Module resolution | `ISourceResolver` | content folders, mods, campaign packs |

---

## 6. Integration with the game

### 6.1 Files and content
- `.lluna` sources live where scripts live (`Assets/Populous/Content/Scripts/...`, mods' `scripts/`). `.d.lluna` next to them or in `Content/Scripts/types/`.
- **Base game**: the bake step (same moment as `.json → .bjson`) compiles every `.lluna` to `.lua` in `StreamingAssets/Content/Scripts/`. A build fails on any error.
- **Mods** (rule "mods load plain files without external tools", Marc 2026-11-22): the game loads `.lluna` directly: it compiles at load time with the Lluna package (cached), shows errors in the mod report, and refuses the script on errors (warnings only log). `.lua` files are always accepted as they are.
- Reader rule (like `.bjson`/`.json`): `<name>.lua` produced by the bake wins; otherwise `<name>.lluna` compiled; otherwise `<name>.lua` source.

### 6.2 API declarations
F15.15's generator writes three files from the same C# declarations: thunks, `pop.d.lua` (LuaLS) and **`pop.d.lluna`**. Ids become `distinct` types, enums `declare enum` (inlined to integers), object-oriented API objects `declare class` with properties and methods, hook tables `interface LevelScript` / `TribeScript` / element hook interfaces.

### 6.3 Determinism and sandbox lints (game rules, on by default in game content)
| Rule | Why |
| --- | --- |
| Passing a `float`/`number` where the API wants `integer` is an error (it already is by type) | API integer rule (F15) |
| `pairs` on an array type → warning, use `ipairs` | clarity; deterministic `pairs` is slower |
| Use of removed globals (`io`, `os`, `debug`, `load`, `coroutine`, `math.sin`, `math.random`…) → error | they are `nil` at run time (sandbox) |
| `__gc`, `__mode`, `__close` metamethods → error | sandbox |
| Unknown hook name in a script table → error | catches `OnTik` |

Implementation (L6a, compiler side): `LlunaOptions.RemovedGlobals` (LN5004 on reads of `io`, `math.random`…, in `.lluna` files checked or not; plain `.lua` files pass through, P1), `ForbiddenMetamethods` (LN4008), `GenericLints` (LN5001–LN5003) and host `ILintRule`s (a `SyntaxWalker`, `LintContext.TypeOf`/`GlobalPath`, reports with the host's own prefix, e.g. `POP0001`, suppressible with `--@lluna-ignore POP0001`). Hook names are checked by type: the loader compiles a script with `Compile(source, kind, "LevelScript")`, so its returned table is checked against the hook interface (a misspelt hook is LN2007, no `return` LN2017). LN4008 and LN5004 cannot be suppressed; they warn early, the run-time sandbox enforces. A returned table that is not a literal (built step by step, a class instance) may not carry fields the expected type lacks (LN2007). Caching (§5.7): `LlunaCompiler.Fingerprint` (version, options, `HostKey`, declaration files) and `CompileResult.CacheKey`/`Dependencies` (every `require` followed: request, requiring file, the file found or none, its hash); `LlunaCompiler.CurrentCacheKey(...)` resolves and hashes them again, so a changed, added or shadowing module invalidates the output.

### 6.4 Checked mode (development)
A dev option compiles with runtime assertions at public function boundaries and on `!`. Used when testing mods and campaign scripts; never in release builds or replays (it would change budgets).

Implementation (L6a): at the start of each function body (on the line of its `)`), every annotated parameter whose type Lua can test (nil, boolean, integer, float, number, string, table types, function types, unions and optionals of these, enums and distinct types by their base) is checked by a `__lluna_arg` helper: `bad argument #2 to 'area' (integer? expected, got number)`. Type parameters, `any`, classes (a host class may be userdata) and intersections are not checked; records and `table` also accept userdata (a host object may fit them), and in `--!nonstrict` files every check also accepts nil (nil fits every type there). `e!` becomes `__lluna_nonnil(e)` and `assertNever(x)` raises an error. The helpers are line-1 locals like the other generated code, so line numbers stay the same (P3).

### 6.5 Editor tooling (later task, L7)
VS Code extension `lluna-vscode`: syntax highlighting (TextMate grammar), and a language server (`lluna lsp`, the same C# compiler in a .NET 8 process) with diagnostics, hover, go to definition, completion of `pop.*` from `pop.d.lluna`, rename. Until then: highlighting + `lluna check` on save.

Implementation (L7): `Lluna.Tooling.LanguageService` (library, no JSON) answers hover (declared type, or the narrowed type where the name is; field types), definition and references within the file (free globals are not renamed; a class or enum also through its type names, `CheckResult.TypeNames`), rename (refused for the implicit `self` and when the renamed file would bind any name differently: it is compiled again and compared), and completion (after `a.b.`/`a:` the fields of the path's type, with class bases, the string library after a string; elsewhere keywords, names in scope at the cursor (`Symbol.ScopeEnd`) and globals), using the last result without syntax errors while the user types (edited offsets are mapped back to it). The server reads open files' unsaved text for `require` and checks again the open files that require a changed one. `lluna lsp` (CLI, System.Text.Json, full-text sync, UTF-16 positions) serves diagnostics, hover, definition, references, rename and completion; `initializationOptions`: `declarations`, `paths` (default the workspace folder), `lints`. `editors/vscode`: TextMate grammar (Lua 5.5 + Lluna declarations, modifiers, attributes, type annotations, directives and `--@lluna-ignore`), language configuration, LSP client (`lluna.server.command/args`, `lluna.declarations`, `lluna.paths`, `lluna.lints`). Later: cross-file definition, workspace-wide rename, signature help, document symbols.

---

### 6.6 Semantic model (v0.11)
| Part | What it does |
| --- | --- |
| `SemanticModel.Of(result)` | One pass over the tree after a compile with `RecordTypes` (50 ms for the game's 38 scripts, 10,300 names). `Tokens`: every name in order, no overlaps; `InfoAt(offset)`: kind, signature, `---` text, deprecation note, `DeclaredAt`. Without types (`.lua`, `--!nocheck`) only what scopes tell |
| `SemanticKind` | local, constant, parameter, self, loop variable, local function, module, declared global, host global, host function, member (`Unit.Brave`, enum items), method, property, table key, hook (a function that fills a declared member), type, built-in type, type parameter, module path, attribute, label; `Unknown` = nothing declares it. The host tells its own kinds apart by `Owner` and `TypeName` |
| `SemanticModifiers` | declaration, readonly, deprecated, unused, reassigned, library |
| `Origins` (internal) | Declarations by type id: layered like the type table (shared for the host's, one layer per compile). Null unless `RecordTypes`, so a game pays nothing. Fields of untyped tables are kept by variable (`FieldNames`) and by module (`ModuleInfo.Members`): equal tables share a type |
| Signatures | Named types by their name (`Place`, `Icon?`), unnamed tables of more than three fields shortened to `{ …, … n more }`; diagnostics keep the full text |
| Left out | Meaning of string literals (`Unit.byId("…")`): the host's |

## 7. Worked example
```lua
--!strict
-- levels/campaign-03/tribe-red.lluna
local Wave = require("lib/waves")

enum Phase: integer
  Grow = 1, Raid = 2, Siege = 3
end

class RedBrain
  private phase: Phase = Phase.Grow
  private nextWave: Ticks
  readonly tribe: Tribe

  new(tribe: Tribe)
    self.tribe = tribe
    self.nextWave = 0 as Ticks
  end

  tick(now: Ticks): ()
    if self.phase == Phase.Grow and self.tribe.population >= 40 then
      self.phase = Phase.Raid
    end
    if self.phase ~= Phase.Grow and now >= self.nextWave then
      local target: Tribe? = Wave.weakestEnemy(self.tribe)
      if target then
        self.tribe.ai:attack(target, pop.AttackMode.Ground)
        self.nextWave = now + self.tribe.ai.pacing.waveInterval
      end
    end
  end
end

local brain: RedBrain? = nil

local script: TribeScript = {}
function script.OnStart(tribe: Tribe): ()
  brain = RedBrain.new(tribe)
end
function script.OnTick(now: Ticks): ()
  brain!:tick(now)
end
return script
```
Errors the checker reports on typical mistakes: `self.phase = 4` (LN2101 integer not assignable to Phase), `self.tribe.ai:attack(target, "ground")` (LN2102 string literal not assignable to AttackMode), `function script.OnTik` (LN3010 unknown hook), `brain:tick(now)` without `!` or a check (LN2201 value may be nil).

---

## 8. Task plan
| # | Task | Content | Size | Depends |
| --- | --- | --- | --- | --- |
| L0 | Repo setup + spec freeze | Repo layout of §5.1, CI, package skeleton imported by the game; this plan approved; `docs/Grammar.md` (EBNF); diagnostic catalogue | S | — |
| L1 | Lexer + parser + identity emitter | Full Lua 5.5 grammar + Lluna syntax, error recovery, round-trip of Lua's official test files (`testes/*.lua`) byte-for-byte through the emitter | L | L0 |
| L2 | Core types | Built-ins, literals, unions, functions, tables (arrays, maps, tuples, shapes), aliases, nil safety, narrowing, strictness directives | XL | L1 |
| L3 | Interfaces, generics, distinct | Structural interfaces, generic functions/types, constraints, variance, distinct/opaque | L | L2 |
| L4 | Classes and enums | Lowering, inheritance, visibility, properties, metamethod typing, `is`, flags, inlined enum constants, exhaustiveness | L | L3 |
| L5 | Modules and declarations | `require` graph, `export`, `.d.lluna`, `declare class/enum/global/extension`, declaration emitter | M | L3 |
| L6a | Host hooks (Lluna repo) | `LlunaOptions` (checked mode, generic lints, removed globals, forbidden metamethods), `ILintRule` + `SyntaxWalker` + `LintContext`, `IAttributeHandler` and attributes on functions, host diagnostic prefixes, the expected type of a script's `return`, cache fingerprint and keys | M | L5 |
| L6b | Game integration (game repo) | Package reference, `IScriptCompiler` in the loader (F15.16), bake step, mod load-time compile + cache, game lints and attributes (`POP` codes, `@hook`, `@budget`) on the L6a hooks, sandbox lists, `pop.d.lluna` from the F15.15 generator | M | L6a, F15.15–16 |
| L7 | Tooling | CLI, VS Code extension (grammar + LSP) | L | L5 |
| L8 | Second round: results and types (0.8) | §12.1–12.3 and §12.5 | M | L7 |
| L9 | Second round: `is` and generated constructs (0.9) | §12.4, §12.6 (D1–D4), checked `as` | L | L8 |
| L10 | Second round: more generated constructs (0.10) | §12.6 (D5–D8), integer ranges | M | L9 |
Sizes as in the F15 plan (S < 1 day of PR work, M 1–2, L 3–5, XL > 5). Tests per task: golden files (`input.lluna` → `expected.lua` + `expected.diag`), the P3 line check, Lua 5.5 test-suite round-trip, fuzzing of the parser (random token streams must not crash), and performance probes (§5.8).

---

## 9. Decisions
| # | Decision | Why | Discarded |
| --- | --- | --- | --- |
| D1 | Own compiler in C#, from scratch | Marc: full control of types and structures; performance; runs in-game for mods | Teal (Lua-written, external), Luau (other VM, no integers), TypeScriptToLua (other language) |
| D2 | Superset of Lua 5.5 with contextual keywords | Every Lua program stays valid; no new reserved words | New reserved words (would break `type(x)`) |
| D3 | Erasure + line preservation | Zero runtime cost; tracebacks map 1:1 | Source maps (extra machinery) |
| D4 | Structural interfaces/shapes, nominal classes and `distinct` | Lua data is structural; ids need nominal safety | Fully nominal (fights Lua tables); fully structural (ids mix) |
| D5 | Only `class` and `enum` emit code, as idiomatic Lua | Marc asked for classes and enums; the output is what a person would write | Types-only classes (then everyone writes metatables by hand) |
| D6 | Enum members inline to literals | No lookups, no strings in hot paths, "no magic strings" holds in source | Enum tables always (cost and globals) |
| D7 | Strict nil by default, arrays index to `T` | Catches the most common Lua bug without drowning loops in `!` | `T?` everywhere (noise) |
| D8 | `pop.d.lluna` generated from C# | One source of truth (F15 Bindings row) | Hand-written declarations (drift) |

## 10. Questions (all answered)
| # | Question | Options | Recommendation | Status |
| --- | --- | --- | --- | --- |
| Q1 | File extensions | a) `.lluna` and `.d.lluna`; b) `.lln` and `.d.lln` | **a** (clear, matches the name) | Accepted (Marc, 2026-12-21) |
| Q2 | Explicit generic arguments | a) `f::<T>(x)`; b) `f<T>(x)` with a disambiguation rule | **a** (no ambiguity with `<`) | Accepted (Marc, 2026-12-21) |
| Q3 | Array syntax | a) `T[]`; b) `{T}` (Teal) | **a** | Accepted (Marc, 2026-12-21) |
| Q4 | Classes emit code (lowering) | a) yes, as in §4.8; b) types only, metatables by hand | **a** | Accepted (Marc, 2026-12-21) |
| Q5 | Enum members inline to literals | a) yes, table only when used as a value; b) always a table | **a** | Accepted (Marc, 2026-12-21) |
| Q6 | Array indexing | a) `a[i]` is `T` (practical); b) `T?` (sound, noisy); c) per file `--!strictIndex` | **a** with **c** available | Accepted (Marc, 2026-12-21) |
| Q7 | Default strictness for `.lluna` | a) strict; b) nonstrict | **a** (`--!nonstrict` per file when porting) | Accepted (Marc, 2026-12-21) |
| Q8 | Constructor call form | a) `Squad.new(x)` only; b) also `Squad(x)` via `__call` | **a** (no metamethod cost, Lua idiom) | Accepted (Marc, 2026-12-21) |
| Q9 | Plain `.lua` in base-game content | a) allowed (`--!nocheck`); b) base game must be `.lluna` | **b** for base game, **a** for mods | Accepted (Marc, 2026-12-21) |
| Q10 | Checked mode | a) dev option only; b) never | **a** | Accepted (Marc, 2026-12-21) |
| Q11 | Spanish diagnostics | a) English codes + texts now, Spanish table later; b) both from L2 | **a** | Accepted (Marc, 2026-12-21) |
| Q12 | Order of work | a) Lluna L0–L5 before F15.13–F15.16 (scripts are typed from day one); b) runtime first, Lluna in parallel | **b** (the runtime does not depend on Lluna; Lluna plugs in at L6) | Accepted (Marc, 2026-12-21) |

## 11. Review checklist
- [ ] Every Lua 5.5 file parses and round-trips unchanged (P1).
- [ ] No construct emits code except `class`/`enum` (P2).
- [ ] Golden tests prove line preservation (P3).
- [ ] Assembly has no engine reference and no reflection; the package imports in Unity 6.3 without warnings.
- [ ] Performance probes meet §5.8.
- [ ] `pop.d.lluna` is generated, never hand-edited.

## 12. Second round of types (approved 2026-12-23)
Proposal (Spanish, for Marc): https://claude.ai/artifact/KkEAY35sd2D7vz1Y9UmAyr. Marc accepted every recommendation. The rules still hold: erasure, same lines, generated code only where used. **D5 is relaxed** (Marc): more constructs may emit code, each one the Lua a person would write.

### 12.1 Function results (L8)
- `void`: a result type, the same type as `()` (which stays valid); displayed `void`. Anywhere but a result: new error. A function that returns values still fits where `void` is expected.
- Using the value of a call to a `void` function: new error (a call statement and `return f()` inside a `void` function are fine).
- Inferred results already work; a recursive function without annotation is inferred from its non-recursive returns (no more silent `any`); when that is impossible, an error asks for the annotation.
- Results may be omitted everywhere; hover and the declaration writer show the inferred type. Optional lint (off by default): exported functions and public methods without a written result.
- `self` as a type in classes, interfaces and declared classes: as a result (chained methods) and as a parameter (hooks declared once in a base); in a subclass it is that subclass.

### 12.2 Utility types and generics (L8)
- Built-in aliases: `Record<K, V>` = `{[K]: V}`, `Set<T>` = `{[T]: true}`, `NonNil<T>`, `Exclude<T, U>`, `Extract<T, U>`, `ReturnType<F>`, `Parameters<F>` (a tuple), `Values<T>` = `T[keyof T]`.
- Inside a generic, `t[k]` with `k: K` and `K: keyof T` is `T[K]`.
- Type arguments inferred through generic classes and their bases; `C<X>` assignable to `Base<any>`.
- No conditional or mapped types.

### 12.3 Linked results (L8)
A function result may be a union of packs, `(true) | (false, Refusal)`; locals assigned from one call stay linked, so narrowing one narrows the others (`if not ok then` gives `why: Refusal`). Erased.

### 12.4 `is` for any testable type (L9)
Tagged shapes in a union test only the literal field; shapes and interfaces test each required field (optional ones when present, methods as functions); arrays each key (a positive integer) and element; maps each pair; tuples `#x` and each slot; host classes through a host function marked `@typetest` (agreed with F15.15), also accepting declared subclasses; enums and primitives as today. Generic class arguments cannot be tested; function signatures test only `type(x) == "function"`. Long tests are prelude helpers on line 1, one per type, only when used. In checked mode, `x as T` with a testable `T` checks at run time.

### 12.5 For the Lua API v2 (L8; game plan F15.B)
1 arithmetic with numeric `distinct` keeps the unit (`Ticks + Ticks`, `Ticks * n`, `Ticks // n` → `Ticks`; `Ticks // Ticks` → `integer`), also unary minus, `math.max`/`math.min` and a numeric `for` over `Ticks`; 2 inference through generic classes; 3 `C<any>`; 4 host class operators in files without classes; 5 optional parameters in overrides; 6 `self` (§12.1); 7 linked results (§12.3); 8 `@deprecated("use x")` warns at each use; 9 hover shows `---` documentation. Acceptance: `Tools/LuaApiSpec/check.sh` of the game's PR 405 compiles with 0.8.

### 12.6 Generated constructs (L9, L10)
| # | Construct | Lowering (same lines) | Task |
| --- | --- | --- | --- |
| D1 | `match e when A, B then … when is C then … else … end`, exhaustive over enums and unions without `else` | `do local __m = e if __m == A or __m == B then … elseif … end end` | L9 |
| D2 | Parameter defaults `n: integer = 1` (optional for callers, non-nil inside) | `if n == nil then n = 1 end` after the header | L9 |
| D3 | `continue` in loops (in `repeat` only if `until` uses no body local) | `goto __continue` and `::__continue::` before the loop's `end` | L9 |
| D4 | `+= -= *= /= //= %= ^= ..=` | `x = x + e`; a target with a call is computed once through a local | L9 |
| D5 | `a?.b`, `a?:m()`, `x ?? y` | `and`/`or` when no value can be `false`, else a prelude helper (no closures) | L10 |
| D6 | `(x) => x * 2` | `function(x) return x * 2 end` | L10 |
| D7 | `@record class` without `new`: `new { fields }` with defaults; a missing required field in the literal is an error | generated `new` | L10 |
| D8 | Interpolation `` `n = {n}` ``; destructuring `local { x, z } = cell`; reserved words as field names `t.end` | `..`/`tostring`; `local x, z = cell.x, cell.z`; `t["end"]` | L10 |
Integer ranges (`type Skill = integer range 0 .. 255`, literals checked, checked mode at run time): L10. New contextual keywords: `void`, `match`, `when`, `continue`, `range`.

### 12.8 L8 as built (v0.8)
| Item | Built | Limits |
| --- | --- | --- |
| `void` | `: void` = `()` in results and function types; LN2018 elsewhere; LN2019 for a used void value; a `void` callback accepts functions that return values | a user type named `void` keeps its meaning |
| Recursion | strict files infer from the returns that do not call the function (local, global, module field, method of a module table); LN2020 when every return does; nested recursive functions are inferred once per outer inference | v0.9: class methods (instance and static) are inferred too, when their class's statement is checked: code checked before it (an earlier class or function using it) still sees `any...` |
| Lint | LN5005 (`WrittenResults`, `--written-results`): functions of the returned table, globals, public methods of exported classes | not in `--lint` |
| `self` | result and parameter of instance members of classes, interfaces, declared classes; resolved per receiver (subclass, `Pool<integer>`, `super:m()` = the current class); in structural comparisons it is the value compared; written `.d.lluna` class values use the class | a class implementing an interface method that returns `self` writes `self` too |
| Utility types | §12.2 list; `ReturnType` = first result (or `nil`); `Parameters` = tuple (`T[]` for `fun(...: T)`); `T[K]` with `K: keyof T` in generic bodies; `x!` on `T` = `NonNil<T>`, which fits `T` and reads as T's constraint without nil | `Parameters` drops a vararg after fixed parameters |
| Linked results | `(A, B) \| (C, D)` in result positions; `local a, b = f()` (strict, unannotated, never reassigned) links, keeping literal slots (`"a" \| "b"`); `not a`, `a == false`, `k == "a"`, `if b` narrow the others; `return a, b` passes the link on; extra trailing `nil`s fit a shorter alternative | only locals declared together from one call |
| Units | unary `-` and `math.*` overloads that map a number type to itself (`abs`, `max`, `min`…) keep a common unit; `for t = a, b` over a unit gives it | an integer unit with a float operand or step is a float |
| `@deprecated` | declarations, function statements, members (only attribute allowed on members); LN3017 at each use, also inherited members, class and enum values, `c["p"]`; a file's own declaration hides the environment's note | a value copied to another local is not followed; not across `require` nor in written `.d.lluna` |
| Hover | `---` lines just above a declaration (attribute lines between are skipped), of this file or a declaration file; `@deprecated: note` | — |

### 12.9 L9 as built (v0.9)
| Item | Built | Limits |
| --- | --- | --- |
| `is` | shapes and interfaces (required fields, optional ones when present, methods as `function`), arrays (`next`: every key a positive integer, every element), maps (every pair), tuples (`#x` between the required and total slots, each slot), recursive and mutually recursive aliases, unions of all of these; a member of a union of shapes (≥ 2, and no other table type) whose required literal field no other member shares tests only that tag; host classes through the function marked `@typetest` (one tag: `f(x) == "Unit"`; with declared subclasses a line-1 set `__lluna_tagsN[f(x)] == true`); helpers `__lluna_isN(v, classes…)` on line 1, each passed only the classes it tests; a class tested before its declaration is LN4026 | `any`/`unknown` members, function signatures, nominal (`distinct`) fields, index signatures and generic class arguments are not tested: a test that loses one of them is LN4017 when another member of the operand may pass it (shapes are told apart by a common required field, a shape with a required field from an array); a host class is kept on the false branch of a table test (it may be userdata); `@typetest` must return the declared class name (`string?`); LN3018 for a second one |
| `match` | `match e when a, b then … when is T then … else … end`; a name subject is used directly, others through `do local __lluna_m = e … end`; value cases `m == (a)`, lowered in place (their lines stay); narrowing like `if`/`elseif` (literals and `is`); without `else`, strict files need every member of a union, enum or boolean covered (LN4107) and an exhaustive `match` ends the flow | the subject is narrowed in the arms only when it is a name or a field path; `when` ends an arm only at that arm's statement start, followed on its line by a case (R13) |
| Defaults | `p: T = e`, `p = e` (type of `e` widened, with `self` and the earlier parameters in scope, also in a method's signature), on functions, methods, constructors and function literals; `if p == nil then p = e end` after the header, before checked-mode argument checks; callers may omit `p`; inside it is `T` without nil unless the default may be nil; LN1032 (one line), LN1033 (no body: abstract, interface, function type, `declare`), LN1034 (`p?: T = e`), LN1035 (`...`) | the default is checked against `T` |
| `continue` | `goto __continueN` and `::__continueN::` before the loop's `end`; in `repeat` the body becomes `do … ::__continueN:: end` so `until` sees no body local (LN1031); a final `return` before the label is wrapped in `do … end`; LN1030 outside a loop (a nested function is outside) | — |
| Compound | `x op= e` → `x = x op (e)`; a target `a.b`/`a[k]` whose table or key has a call goes through `do local __lluna_o, __lluna_k = … end`; checked as `x = x op e` (read-only, nil target, operator rules); `self.x op= e` in `new` does not count as assigning `x` (LN4005) | `.lluna` only; one target per statement, on one line (LN1036) |
| Checked `as` | in checked mode, `x as T` when `x` does not already fit `T` (or is `any`) and `T` is testable: `__lluna_asN(x, classes…)` returns `x` or raises "cast to 'T' failed (got <type>)" | not in normal builds; an untestable `T` is erased as before |
| Class methods | §12.8: inferred results for methods without written results; first passes repeat until no result changes (chains in any order), starting from unknown results so that mutual recursion is inferred from the returns that do not wait on a sibling (LN2020 when all do) | as in §12.8 |

### 12.10 L10 as built (v0.10)
| Item | Built | Limits |
| --- | --- | --- |
| `?.` `?:` | `a?.b`, `a?.[k]`, `a?:m(...)`; the result adds `nil` once at the chain's end, the rest of the chain is skipped (a `( )` ends the chain); a test that shows the chain is not nil (truthy, `~= nil`, `==` a non-nil literal, `is T` without nil or `not (… is T?)`, `type(…)`/`math.type(…)` tests, also in parentheses) makes each optional link's target non-nil, and the same chain then gives a non-nil value (v0.10.1); while every link before an optional one is a name or a field path: `(a and a.b and a.b.c)`, as a statement `if a then a:m() end`; from the first call on, links are line-1 helpers that pass nil on (`__lluna_get`, `__lluna_call`, `__lluna_invoke`), so each part is evaluated once; a non-optional `super:m()` stays the chain's base | `f?.()` is not supported; not an assignment target (LN1039); a helper's key and arguments are evaluated before its nil test, so after the first call they may not call (LN4109) |
| `??` | `a ?? b` (precedence of `or`, LN1038 when mixed with `and`/`or`); `(a or b)` when `a` is never `false`; `__lluna_coalesce(a, b)` when `b` can be read early (a name, literal, `-n`, or a field path through plain tables that are never nil, with no class getter, `!` or cast; without types only names and literals); `((a) == nil and b or (a))` when `a` is simple and `b` is never `false`; otherwise LN4108; the right side is narrowed as if `a` were nil | no closures, by design (D5); LN4108/LN4109 cannot be suppressed |
| `=>` | `(params)[: R] => e` → `function(params) return e end` (checked-mode parameter checks too); parameter types from the expected function type | one expression; `(f):m()` stays a method call (R14) |
| Interpolation | `` `a {e} b` `` → `("a " .. e .. " b")`, `tostring(e)` unless `e` is a string or a number; may span lines (`\` + line break in the output); `\{`, `\}`, `` \` ``; the type is `string` | LN1037 empty `{}` |
| Destructuring | `local { x, y: T } = e` → `local x, y = e.x, e.y` when `e` is a name or field path (in parentheses when it is not a prefix expression), else `__lluna_fields(e, "x", "y")`; each name gets its field's type (LN2005 for a missing one) | one value (LN1040); no renaming, no nesting |
| Reserved fields | `t.end`, `t:end()`, `{ end = 1 }`, `{ end: integer }` in `.lluna` files → `t["end"]`, `t["end"](t)` (or `__lluna_send(e, "end", …)` when `t` cannot be read twice), `{ ["end"] = 1 }` | `.lua` files keep Lua's rule |
| `@record` | `@record class` without `new`: `C.new { fields }` (the table may be omitted when no field is required); a field is optional when it has a default, is `?`, may be nil or is `any`; defaults set when the field is nil; a record may extend only a record (LN4028), whose fields it takes; writing `new` is LN4027; `@record` elsewhere is LN3016 | instance fields only (static fields and properties are not part of `new`) |
| Ranges | `T range lo .. hi` with `T` = `integer` (integer bounds), `float` or `number`, `lo <= hi` (LN2022); behaves as `T`; a literal outside is LN2105, other values of `T` fit unchecked; `is` tests `__lluna_inrange(x, lo, hi, kind)`; checked mode tests a range parameter (`__lluna_bounds`, also when optional) and a checked `as`; narrowing by `is` keeps a value of the base on the false branch | not tracked through arithmetic (`s + 1` is an `integer`); a range inside a wider union is tested only for its base in parameters |

### 12.7 Decisions (Marc, 2026-12-23)
| # | Question | Answer |
| --- | --- | --- |
| R1 | Writing "returns nothing" | `void`, `()` stays a synonym |
| R2 | Using a `void` result | error |
| R3 | Recursion without annotation | infer from the non-recursive returns; ask for the annotation only when impossible |
| R4 | Omitted results in exported code | allowed everywhere, optional lint |
| R5 | `is` on shapes, arrays, maps, tuples | everything in §12.4 |
| R6 | `is` on host classes | a host function marked `@typetest` |
| R7 | Short functions | `(x) => x * 2` |
| R8 | Name of D1 | `match … when` |
| R9 | Versions | 0.8 = §12.1–12.3, §12.5; 0.9 = §12.4, D1–D4; 0.10 = D5–D8 and ranges |
| R10 | Integer ranges | later (0.10) |
