# Lluna diagnostics catalogue (v0.10)

Stable codes: never renumber or reuse a code; retire it instead. Text is English (Spanish table later, plan Q11).
Severity: **E** error (no output for strict files), **W** warning, **I** info. `{0}` = argument. With `LlunaOptions.EmitWithTypeErrors` (v0.10.1, CLI `--emit-with-type-errors`) a file keeps its output when every error could be suppressed (below), none is LN4016 or LN4017 or lies in a class's `extends`, and the output parses and binds as Lua 5.5: for hosts that must run a file whatever its types say.
Suppress one: `--@lluna-ignore LNxxxx` on the line before (a bare ignore is LN0002). Only LN2000–LN8999 can be suppressed: syntax and compiler errors never are, nor the host's sandbox rules LN4008 and LN5004, nor the v0.10 constructs that cannot be lowered (LN4108, LN4109). Host rules report with their own prefix (1–8 upper-case letters and 4 digits, e.g. `POP0001`) and can always be suppressed the same way (`--@lluna-ignore POP0001`). Plain `.lua` files ignore directives and ignores.

| Range | Area |
| --- | --- |
| LN0xxx | Driver, directives, options |
| LN1xxx | Lexer and parser |
| LN2xxx | Types (assignability, calls, nil, narrowing) |
| LN3xxx | Names, scopes, modules, declarations |
| LN4xxx | Classes, interfaces, enums, generics |
| LN5xxx | Lint rules (generic; hosts add their own with a prefix, e.g. `POP` for the game) |
| LN9xxx | Compiler limits and internal errors |

## LN0xxx — driver
| Code | Sev | Message |
| --- | --- | --- |
| LN0001 | E | Unknown directive '--!{0}'. |
| LN0002 | W | '--@lluna-ignore' needs a diagnostic code. |
| LN0003 | W | '--@lluna-ignore {0}' suppresses nothing. |
| LN0004 | E | Unsupported target '{0}' (supported: 5.5). |
| LN0005 | E | Source is not valid UTF-8 at byte {0}. |

## LN1xxx — lexer and parser
| Code | Sev | Message |
| --- | --- | --- |
| LN1001 | E | Unexpected character '{0}'. |
| LN1002 | E | Unfinished string. (v0.10: "Unfinished interpolated string." for a backquoted string.) |
| LN1003 | E | Unfinished long string or comment. |
| LN1004 | E | Malformed number '{0}'. |
| LN1005 | E | Invalid escape sequence '{0}'. |
| LN1010 | E | Expected {0}, found {1}. |
| LN1011 | E | '{0}' expected (to close '{1}' at line {2}). |
| LN1012 | E | Unexpected symbol '{0}'. |
| LN1013 | E | Cannot use '...' outside a vararg function. |
| LN1014 | E | Syntax error near '{0}'. (generic fallback, as Lua) |
| LN1015 | E | Unknown attribute '{0}' (Lua 5.5 has 'const' and 'close'). |
| LN1016 | E | Global variables cannot be to-be-closed. |
| LN1017 | E | 'break' outside a loop. |
| LN1018 | E | No visible label '{0}' for goto at line {1}. |
| LN1019 | E | Label '{0}' already defined on line {1}. |
| LN1020 | E | Type syntax is not allowed in a .lua file. |
| LN1021 | E | Attribute must come before the type: write 'local {0} <{1}>: T'. |
| LN1022 | E | Expected a type, found {0}. |
| LN1023 | E | Declarations ('{0}') are only allowed at the top level of a chunk. |
| LN1024 | E | 'declare' is only allowed in .d.lluna files and for host-provided names. |
| LN1025 | E | A .d.lluna file may only contain declarations. |
| LN1026 | E | 'goto {0}' at line {1} jumps into the scope of local '{2}'. |
| LN1027 | E | Multiple to-be-closed variables in local list. |
| LN1028 | E | Attempt to assign to const variable '{0}'. (const/close locals, for-loop control variables, named varargs, `global<const>`) |
| LN1029 | E | Variable '{0}' is not declared (a 'global' declaration is in scope). |
| LN1030 | E | 'continue' outside a loop. (v0.9; a function inside the loop is outside it.) |
| LN1031 | E | 'until' cannot use '{0}', declared in the loop body, in a loop with 'continue'. (v0.9: `continue` jumps over the rest of the body, so the body's locals may not be set; the lowering closes the body before `until`, which also ends the scope of a `global` declared there.) |
| LN1032 | E | A parameter default must be written on one line. (v0.9: the default is set after the header, on the same line.) |
| LN1033 | E | Parameter '{0}' has a default but its function has no body: write '{0}?' instead. (v0.9: abstract methods, interface members, function types and `declare function`.) |
| LN1034 | E | Parameter '{0}' has a default: write it without '?'. |
| LN1035 | E | A parameter default cannot use '...' (the default is set inside the function). (v0.9: a function inside the default may.) |
| LN1036 | E | The target of a compound assignment must be written on one line (it is read again there). (v0.9) |
| LN1037 | E | Empty '{}' in an interpolated string: write '\{' for a brace. (v0.10) |
| LN1038 | E | Cannot mix '??' with 'and'/'or' without parentheses: write '(a ?? b) or c' or 'a ?? (b or c)'. (v0.10: `??` has the precedence of `or`.) |
| LN1039 | E | An optional chain ('?.') cannot be assigned to. (v0.10: also `?.[k]` and as the target of a compound assignment.) |
| LN1040 | E | A destructuring 'local { … }' needs at least one name. (v0.10. Also: "A destructuring 'local { … } = e' takes exactly one value.") |

LN1017–LN1019 and LN1026–LN1029 are the errors Lua 5.5's compiler reports after parsing (lparser.c). The binder reports them in `.lua` and `.lluna` files alike, so they can never be suppressed (real Lua would reject the output).

## LN2xxx — types
| Code | Sev | Message |
| --- | --- | --- |
| LN2001 | E | Type '{0}' is not assignable to type '{1}'. |
| LN2002 | E | Argument {0}: type '{1}' is not assignable to parameter of type '{2}'. |
| LN2003 | E | Expected {0} arguments, got {1}. |
| LN2004 | E | Value of type '{0}' is not callable. |
| LN2005 | E | Property '{0}' does not exist on type '{1}'. |
| LN2006 | E | Property '{0}' is read-only. |
| LN2007 | E | Object literal may only specify known properties: '{0}' is not in type '{1}'. |
| LN2008 | E | Missing required property '{0}' of type '{1}'. |
| LN2009 | E | Operator '{0}' cannot be applied to '{1}' and '{2}'. |
| LN2010 | E | Function returns '{0}' but is declared to return '{1}'. |
| LN2011 | E | Not all code paths return a value. |
| LN2012 | E | Wrong number of results: expected {0}, got {1}. |
| LN2013 | E | No overload matches this call: ({0}). |
| LN2014 | E | Value of type '{0}' cannot be indexed with '{1}'. |
| LN2015 | E | Value of type '{0}' is not iterable (a for-in loop needs an iterator function). |
| LN2016 | E | '{0}' takes no 'self': write '{1}.{0}(...)'. |
| LN2017 | E | The file must return a value of type '{0}' (its host expects one). (`Compile(source, kind, moduleType)`, CLI `--expect`: a script's hook table. Its returns are checked against the type, so a misspelt hook is LN2007, also in a table built step by step or a class instance: "'{0}' is not in type '{1}' (the host expects one: a misspelt name?)".) |
| LN2018 | E | 'void' is only a result type (after ':' of a function); for a value that may be missing, write T?. (v0.8: `void` = `()`, the empty result list; also in function types `(x: T) -> void`. A user type named `void` keeps its meaning.) |
| LN2019 | E | '{0}' returns nothing (void): its value cannot be used. (A call whose results are `()` used as a value: `local x = f()`, `g(f())` as a lone argument, `f() + 1`, `return f()` in a function with results. `return f()` in a `void` function and statement calls are fine.) |
| LN2020 | E | Cannot infer the results of recursive function '{0}': every return uses its own result. Write them: 'function {0}(...): T'. (Strict files infer the results of a recursive function without written results from its returns that do not call it; LN2020 when each return does. v0.9, class methods: "Cannot infer the results of method 'C:a': every return uses the result of 'b', which uses it. Write them: 'a(...): T'.") |
| LN2021 | E | The type 'self' is only valid in the instance members of a class, interface or declared class. (`self` as a type is the receiver's type, resolved at each access: `Pool<T>:add(x: T): self` returns `Pool<integer>` on a `Pool<integer>`, a subclass on a subclass.) |
| LN2022 | E | Invalid range '{0}': its base must be 'integer', 'float' or 'number' (not '{1}'). (v0.10, `integer range 0 .. 255`. Also: "the bound {1} is not an integer" / "is not a float"; "the low bound is greater than the high bound".) |
| LN2101 | E | Integer literal {0} is not a member of enum '{1}'. |
| LN2102 | E | String literal "{0}" is not assignable to '{1}'. |
| LN2103 | E | 'float' value used where 'integer' is required (use math.tointeger or //). |
| LN2104 | E | 'integer' is not assignable to 'float' (write {0}). |
| LN2105 | E | {0} is outside '{1}' ({2}). (v0.10: a literal assigned or passed to a range type; the part in parentheses is the range when '{1}' is an alias. A value that is not a literal fits unchecked: checked mode tests it at run time.) |
| LN2201 | E | Value may be nil: '{0}' has type '{1}'. |
| LN2202 | E | Variable '{0}' is used before being assigned. |
| LN2203 | W | Non-nil assertion on a value that is never nil. |
| LN2204 | W | Condition is always {0}. |
| LN2301 | E | Implicit 'any' for parameter '{0}' (strict mode). |
| LN2302 | W | Cast from '{0}' to '{1}' is never valid at run time. |
| LN2303 | E | 'unknown' must be narrowed before use. |
| LN2304 | E | Type '{0}' is not a valid 'is' target (only classes and declared types). |
| LN2305 | E | Variable '{0}' needs a type annotation or an initial value (strict mode). |

L2 modes: `--!strict` (default in `.lluna`) reports LN2301, LN2305, LN3001 and nil safety (LN2201). `--!nonstrict` is Luau-like: unannotated locals and results are `any`, untyped parameters optional, `{}` is `table`, nil fits every type, strings allowed in arithmetic. `--!nocheck` and `.lua` files skip checking. `--!strictIndex` makes `a[i]`/`m[k]` reads `T?`. Library functions marked `@intrinsic` (assert, ipairs, pairs, next, select, setmetatable, table.insert/remove/unpack) are typed by the checker (their types depend on the argument's kind).
L10 (v0.10): optional chains `a?.b`, `a?.[k]`, `a?:m()` give `T?` and stop at the first nil (a chain that calls goes through prelude helpers so every part is evaluated once); `a ?? b` (LN1038, LN4108, LN4109 for a chain from a call whose later key or argument calls); short functions `(x: T): R => e`; interpolated strings `` `n = {n}` `` (LN1037) are `string`; destructuring `local { x, y: T } = e` (LN1040; a missing field is LN2005); reserved words as field names (`t.end`, `{ end = 1 }`, `{ end: integer }`); `@record` classes (LN4027, LN4028; `new` takes a table of the fields, required ones are LN2008 when missing); ranges `integer range 0 .. 255` (LN2022, LN2105; a range behaves as its base, `is` and checked `as`/parameters test the bounds).
L9 (v0.9): `continue` (LN1030, LN1031); compound assignment `x op= e` for `+ - * / // % ^ ..` reads `x` once (a call in the target's table or key goes to a local) and is checked like `x = x op e`; parameter defaults `p: T = e` (also untyped: `p = e` gives `p` the default's type; `T` may include nil, inside the function `p` is `T` without nil) set when the argument is nil (LN1032–LN1034); `match subject when … then … else … end` with value cases (`==`, one evaluation of the subject) and `is T` cases, narrowing like `if`; without `else` a `match` must cover every member of its subject's union or enum (LN4107, strict mode only); `x as T` in checked mode tests T when the operand does not already fit and T can be tested (`is` rules), raising "cast to 'T' failed (got <type>)".
L8 (v0.8): `void` results (LN2018, LN2019); results inferred also for recursive functions (LN2020); `self` type (LN2021); linked results `(true) | (false, Refusal)`: a return that fits no alternative is LN2010, and a test of one of the locals declared from such a call narrows the others; a numeric `distinct` keeps its type through unary `-` and `math.*` functions that map a number type to itself (`abs`, `max`, `min`…) when every argument has it, and a numeric `for` over it; an integer unit with a float (`t * 0.5`, a float step) gives a float.
L3: generic calls report LN4201 (constraint; also keys of `Pick`/`Omit` that are not fields), LN4202 (strict only, when a result needs the parameter) and LN4203; type-parameter constraints at use sites are checked after all aliases resolve. `distinct` values mix only through `as` (LN2302 when the base does not fit).

## LN3xxx — names and modules
| Code | Sev | Message |
| --- | --- | --- |
| LN3001 | E | Unknown name '{0}'. |
| LN3002 | E | Unknown type '{0}'. |
| LN3003 | E | '{0}' is already declared in this scope. |
| LN3004 | E | Module '{0}' not found. (Only when the compiler has a source resolver; without one `require` keeps its library type.) |
| LN3005 | E | Circular require: {0}. (`a.lluna -> b.lluna -> a.lluna`; reported at the `require` that closes the cycle, and at the compiled file's own `require` when it is in the cycle.) |
| LN3006 | E | '{0}' is not exported by module '{1}'. (`{1}` is the local bound to `require`; only `export` types are visible.) |
| LN3007 | W | Local '{0}' shadows an outer '{0}'. |
| LN3008 | W | Unused local '{0}'. |
| LN3009 | — | *Retired before use* (became LN1029: a Lua compile error must not be suppressible). |
| LN3010 | E | '{0}' is not a member of the expected table type '{1}' (did you mean '{2}'?). |
| LN3011 | E | Conflicting declarations of '{0}': {1} and {2}. (Declaration files: a type, `declare global` or `declare module` declared twice, an extension member the class or another extension has.) |
| LN3012 | E | Type alias '{0}' circularly references itself. |
| LN3013 | E | Module '{0}' returns '{1}': a declaration file can only describe a table (return one). (Declaration writer.) |
| LN3014 | E | Class '{0}' of another module is not reachable at run time: {1}. (`extends`/`is` reach it as a field of the module's value through the top-level `require` local: "it is not in the table its module returns", "'m' is assigned or shadowed in this file".) |
| LN3015 | W | Unknown attribute '@{0}'. (Built in: `@flags`, `@final`, `@intrinsic`, `@deprecated`, `@typetest` (v0.9, a host `declare function` that returns the class name of a host object, `string?`); reserved: `@inline`; others need a host `IAttributeHandler`.) |
| LN3016 | E | Attribute '@{0}' only applies to {1}. |
| LN3017 | W | '{0}' is deprecated: {1}. (v0.8: each use of a declaration marked `@deprecated("note")`: globals, `declare function` paths, types (aliases, interfaces, classes, enums; a class's or enum's value too), class/interface/declared-class members (also inherited, also as `c["p"]`), module fields and local functions. The note is the attribute's first string argument; without one the message ends after "deprecated". Members take only `@deprecated`. A name the file declares again hides the environment's note. Not followed across `require` nor written by `build --declarations`.) |
| LN3018 | E | Only one function may be marked '@typetest' ('{0}' already is). (v0.9: declaration files.) |

## LN4xxx — classes, interfaces, enums, generics
| Code | Sev | Message |
| --- | --- | --- |
| LN4001 | E | Class '{0}' does not implement '{1}': missing '{2}'. |
| LN4002 | E | Cannot create an instance of abstract class '{0}'. |
| LN4003 | E | Method '{0}' overrides a base method: add 'override'. |
| LN4004 | E | '{0}' is marked 'override' but the base class has no '{0}'. |
| LN4005 | E | Field '{0}' is not assigned in 'new'. (On every path: if/elseif/else intersect, a missing else assigns nothing, a path ending in `error(...)` counts as all, loop bodies count as nothing.) |
| LN4006 | E | '{0}' is private to class '{1}'. |
| LN4007 | E | '{0}' is protected: only '{1}' and its subclasses can use it. |
| LN4008 | E | Metamethod '{0}' is not allowed (host rule). (`LlunaOptions.ForbiddenMetamethods`: a class method or static field, a table constructor key, `t.__gc = …`, `t["__gc"] = …`, `function t.__gc()`, `function t:__gc()`, `rawset(t, "__gc", …)`. Cannot be suppressed.) |
| LN4009 | E | Method called with '.': write '{0}:{1}(...)' or pass self. (Reported when an instance method is called with '.' and no arguments.) |
| LN4010 | E | Class '{0}' can only extend a class, not '{1}'. (Also: "cannot extend itself (circular inheritance)"; a declared class: "cannot extend '{1}': it is a declared class …".) |
| LN4011 | E | Abstract method '{0}' in class '{1}': make the class abstract or give the method a body. |
| LN4012 | E | Method '{0}' of '{1}' is not compatible with '{2}.{0}': '{3}' is not assignable to '{4}'. (Compared without `self`. Properties: "Property '{0}' …"; getter-only is covariant, with a setter the types must be the same.) |
| LN4013 | E | Class '{0}' incorrectly implements '{1}': '{2}' has type '{3}', not '{4}'. (Also: "'{2}' is private/protected/read-only/optional" against a public, writable or required member.) |
| LN4014 | E | 'new' cannot return a value: it returns the instance. |
| LN4015 | E | The constructor of '{0}' must start with 'super.new(...)' (class '{1}' initialises the instance). (Also: "'super.new(...)' can only be the first statement of 'new'.") |
| LN4016 | E | The default of field '{0}' must fit on one line (it is copied into 'new'). |
| LN4017 | E | 'is' cannot test '{0}' at run time: test a class, a primitive type, a literal, a table type or a union of them. (v0.9: table types are shapes, interfaces, arrays, maps and tuples, tested field by field and element by element in prelude helpers `__lluna_isN`; members typed `any`/`unknown`, functions' signatures and generic type arguments are not tested, so a member of the operand that passes such a lossy test without being the target is the error below. Generic classes: "cannot test the type arguments of …"; unchecked files: "'is' needs the type checker for this type"; host classes without a function marked `@typetest`: "cannot test host class '{0}' at run time: the host declarations mark no function '@typetest'";  a member of the operand that passes the same test: "'is' cannot tell '{0}' from '{1}' at run time: both pass the same test.") |
| LN4018 | E | 'is' with a union type tests its operand several times: use a local variable or a field. |
| LN4019 | E | Class '{0}' must be declared before '{1}', which extends it (the base table is used when '{1}' is built). |
| LN4020 | E | '{0}' is managed by the class (methods and properties): use 'get'/'set' properties instead. (`__index`, `__newindex`, `__get`, `__set`, `__init`.) |
| LN4021 | E | The default of field '{0}' uses '{1}', which a parameter of 'new' hides (defaults are set inside 'new'). |
| LN4022 | E | Cannot call abstract method '{0}' of '{1}' through 'super'. |
| LN4023 | E | 'super:{0}(...)' needs an instance: a static method has no 'self'. |
| LN4024 | E | Modifier '{0}' is not allowed on {1}. (`static`/`abstract`/`override`/`readonly` on 'new'; `static`/`abstract`/`readonly` on a property; `abstract`/`override` on a field; `readonly` on a method.) |
| LN4025 | E | Property '{0}' has no getter: it can only be assigned. |
| LN4026 | E | 'is' uses class '{0}' before its declaration (line {1}): its table does not exist there. (v0.9: also inside a table type's test and a checked `as`; a class of another module before its `require` local is LN3014, "'m' is declared after this use".) |
| LN4027 | E | A '@record' class gets its 'new' from its fields: it cannot write one. (v0.10) |
| LN4028 | E | A '@record' class can only extend another '@record' class ('{0}' is not one). (v0.10) |
| LN4101 | E | Duplicate enum value {0} in '{1}'. |
| LN4102 | E | Enum '{0}' mixes integer and string values. |
| LN4103 | E | Operator '{0}' on enum '{1}' requires '@flags'. |
| LN4104 | E | assertNever: '{0}' is not exhaustive, missing {1}. |
| LN4105 | E | '{0}' cannot name an enum member: it is the enum's own method ('{1}:{0}(...)'). (Reserved: `values`, `name`.) |
| LN4106 | E | The value of enum member '{0}' must be an integer or a string. (Also: "A '@flags' enum must have integer values.") |
| LN4107 | E | 'match' does not cover {0}: add 'when' cases for it or an 'else'. (v0.9, strict mode: a `match` without `else` on a union, an enum or a boolean.) |
| LN4108 | E | '??' cannot be written without a closure here: its left side may be 'false' and its right side would run before the test (a call, or a field of a value that may be nil). Put one side in a local first. (v0.10: `a ?? b` is `(a or b)` when `a` is never false, `__lluna_coalesce(a, b)` when `b` can be read early, `((a) == nil and b or (a))` when `a` is simple and `b` is never false. Read early: a name, a literal, `-n`, `not`/parentheses of those, and field paths whose tables are plain table types that are never nil (no class: a field may be a getter; no `!` or cast on the way) or `?.` links; without types only names and literals. Cannot be suppressed.) |
| LN4109 | E | This optional chain starts from a call, so this part would run even when the chain stops: put the call's result in a local first. (v0.10: from the first call on, a chain's links are helpers whose key and arguments are evaluated before the helper tests for nil, so a key or argument that calls is refused. Cannot be suppressed.) |
| LN4201 | E | Type argument '{0}' does not satisfy the constraint '{1}'. |
| LN4202 | E | Cannot infer type argument '{0}': give it with '::<...>'. |
| LN4203 | E | Generic type '{0}' expects {1} type arguments, got {2}. (Calls: "Generic function '{0}' …"; a non-generic function given `::<...>`: "Function '{0}' is not generic: …".) |
| LN4204 | E | An interface can only extend table types, not '{0}'. |
| LN4205 | E | '{0}' needs a table type, got '{1}'. (Partial, Required, Readonly, Pick, Omit, Values; v0.8 `ReturnType`/`Parameters`: "'{0}' needs a function type, got '{1}'." `Parameters` of `fun(...: T)` is `T[]`; with fixed parameters too, only the fixed ones.) |
| LN4206 | E | Interface '{0}' incorrectly extends '{1}': property '{2}' has type '{3}', not '{4}'. (Two bases: "cannot extend both '{1}' and '{2}' …".) |

## LN5xxx — generic lints (off unless enabled: `LlunaOptions.GenericLints`, CLI `--lint`; LN5004 with `RemovedGlobals`, CLI `--remove`)
| Code | Sev | Message |
| --- | --- | --- |
| LN5001 | W | 'pairs' over an array type: use 'ipairs'. (Arrays and tuples, checked files.) |
| LN5002 | W | Comparison of a value with itself. (The same variable or field path on both sides of `==`, `~=`, `<`…; not for floats, numbers or unknown types: `x ~= x` is the NaN test.) |
| LN5003 | W | Unreachable code. (After `break`, `goto`, `error(...)` or an `if` whose every branch ends so, until a label.) |
| LN5004 | E | '{0}' is not available here (the host removes it). (A read of a global or field the host's sandbox removes, e.g. `io`, `math.random`, also as `_G.io`, `_ENV["io"]`, `math["random"]` or `require("io")`; `.lluna` files, checked or not. Cannot be suppressed. A value copied to a local is not followed: the run-time sandbox enforces.) |
| LN5005 | W | '{0}' is exported without written results: write them (': void' when it returns nothing). (Option `WrittenResults`, CLI `--written-results`, not part of `--lint`: a function of the table the chunk returns, a global function or a public method of an exported class whose results are inferred. For API files read by others.) |

## LN9xxx — limits and internal
| Code | Sev | Message |
| --- | --- | --- |
| LN9001 | E | File too large ({0} bytes; limit {1}). |
| LN9002 | E | Nesting too deep (limit {0}). |
| LN9003 | E | Type too complex to check (instantiation depth {0}). |
| LN9004 | E | '{0}' is not supported yet by this compiler version. (Unused since v0.5: `export class`/`export enum` work.) |
| LN9005 | E | Too many local variables (limit is {0}) in function. (Lua MAXVARS; compile-time constants take no slot) |
| LN9999 | E | Internal compiler error: {0}. Please report it. |
