# Lluna grammar (v0.10, Lua 5.5 base)

EBNF as in the Lua manual: `{A}` = 0+ `A`, `[A]` = optional, `'x'` = terminal, `Name`/`Numeral`/`LiteralString` as in Lua 5.5 §3.1.
**Marked `(L)`** = Lluna extension; everything else is the Lua 5.5.1 grammar unchanged (manual §9).
Contextual words (`type`, `class`…) are `Name` tokens; the parser recognises them only where §4 says.
`global` is also a `Name`: the stock Lua 5.5 build defines `LUA_COMPAT_GLOBAL`, so `global` is a statement keyword only when followed by `<`, a `Name`, `*` or `function` (lparser.c); `global = 1` stays valid.

## 1. Chunks and statements
```ebnf
chunk        ::= block
block        ::= {stat} [retstat]
stat         ::= ';'
               | varlist '=' explist
               | functioncall
               | label
               | 'break'
               | 'goto' Name
               | 'continue'                                                                (L, v0.9; R12)
               | var compoundop exp                                                        (L, v0.9)
               | 'match' exp matcharm {matcharm} ['else' block] 'end'                      (L, v0.9; R13)
               | 'do' block 'end'
               | 'while' exp 'do' block 'end'
               | 'repeat' block 'until' exp
               | 'if' exp 'then' block {'elseif' exp 'then' block} ['else' block] 'end'
               | 'for' Name [':' type] '=' exp ',' exp [',' exp] 'do' block 'end'          (L: annotation)
               | 'for' typednamelist 'in' explist 'do' block 'end'                         (L: annotations)
               | 'function' funcname funcbody
               | 'local' 'function' Name funcbody
               | 'global' 'function' Name funcbody
               | 'local' attnamelist ['=' explist]
               | 'local' '{' patfield {',' patfield} [','] '}' '=' exp                     (L, v0.10) destructuring
               | 'global' attnamelist ['=' explist]
               | 'global' [attrib] '*'
               | [attributes] typedecl                                                     (L)
               | [attributes] [exportmod] classdecl                                        (L)
               | [attributes] [exportmod] enumdecl                                         (L)
               | attributes ('function' funcname | ('local' | 'global') 'function' Name) funcbody   (L: @hook…)
               | [attributes] declaration                                                  (L, .d.lluna and host names)
attnamelist  ::= [attrib] Name [attrib] [':' type] {',' Name [attrib] [':' type]}          (L: ': type' after the attribute)
attrib       ::= '<' Name '>'
retstat      ::= 'return' [explist] [';']
label        ::= '::' Name '::'
funcname     ::= Name {'.' Name} [':' Name]
varlist      ::= var {',' var}
var          ::= Name | prefixexp '[' exp ']' | prefixexp '.' fieldname
fieldname    ::= Name | reserved                                                           (L, v0.10: `t.end`)
typednamelist::= Name [':' type] {',' Name [':' type]}                                     (L)
compoundop   ::= '+=' | '-=' | '*=' | '/=' | '//=' | '%=' | '^=' | '..='                    (L)
patfield     ::= Name [':' type]                                                           (L)
matcharm     ::= 'when' matchcase {',' matchcase} 'then' block                             (L)
matchcase    ::= exp | 'is' casttype                                                        (L)
explist      ::= exp {',' exp}
```
v0.10: `local { x, y: T } = e` is `local x, y = e.x, e.y` (`e` evaluated once: a prelude helper when it is not a name or a field path); `e` is one expression (LN1040).
v0.9: `continue` jumps to the end of the innermost loop's body (`goto` to a label the lowering adds; in `repeat` the body is closed before `until`, so `until` cannot use the body's locals: LN1031). `x op= e` is `x = x op (e)` with `x`'s table and key evaluated once. A `match` arm's case list is tested in order (`subject == value`, or `subject is T`); the subject is evaluated once.

**Attribute before type** (`local x <const>: integer = 1`): a type may end in `<...>` (generic arguments), so `local x: Foo <const>` would be ambiguous. The attribute always precedes `:`. Prefix form `local <const> x: integer` is also valid (Lua 5.5 allows the attribute before the name).

## 2. Expressions
```ebnf
exp          ::= 'nil' | 'false' | 'true' | Numeral | LiteralString | '...'
               | functiondef | prefixexp | tableconstructor
               | exp binop exp | unop exp
               | exp 'as' casttype                                                         (L) cast, erased
               | exp 'is' casttype                                                         (L) type test, emits code
               | exp '??' exp                                                              (L, v0.10) nil-coalescing
               | arrowfunc                                                                 (L, v0.10)
               | template                                                                  (L, v0.10)
prefixexp    ::= var | functioncall | '(' exp ')'
               | prefixexp '!'                                                             (L) non-nil assertion, erased
               | prefixexp '?.' fieldname | prefixexp '?.' '[' exp ']'                     (L, v0.10) optional chain
arrowfunc    ::= '(' [parlist] ')' [':' rettype] '=>' exp                                  (L, v0.10; R14)
template     ::= '`' {templatechar | '{' exp '}'} '`'                                      (L, v0.10; §6)
casttype     ::= postfixtype                                                               (L) unions/intersections need '(' ')'
functioncall ::= prefixexp [typeargs] args                                                 (L: typeargs)
               | prefixexp ':' fieldname [typeargs] args                                   (L: typeargs, fieldname)
               | prefixexp '?:' fieldname [typeargs] args                                  (L, v0.10) optional method call
typeargs     ::= '::' '<' type {',' type} '>'                                              (L)
args         ::= '(' [explist] ')' | tableconstructor | LiteralString
functiondef  ::= 'function' funcbody
funcbody     ::= [typeparams] '(' [parlist] ')' [':' rettype] block 'end'                  (L: typeparams, rettype)
parlist      ::= param {',' param} [',' varargparam] | varargparam
param        ::= Name ['?'] [':' type] ['=' exp]                                          (L: '?', type, default v0.9)
varargparam  ::= '...' [Name] [':' type]                                                   (L: type; Lua 5.5 named varargs)
tableconstructor ::= '{' [fieldlist] '}'
fieldlist    ::= field {fieldsep field} [fieldsep]
field        ::= '[' exp ']' '=' exp | fieldname '=' exp | exp                             (L: fieldname)
fieldsep     ::= ',' | ';'
binop        ::= '+' | '-' | '*' | '/' | '//' | '^' | '%' | '&' | '~' | '|' | '>>' | '<<' | '..'
               | '<' | '<=' | '>' | '>=' | '==' | '~=' | 'and' | 'or'
unop         ::= '-' | 'not' | '#' | '~'
```
### Precedence (low → high)
| Level | Operators | Assoc. |
| --- | --- | --- |
| 1 | `or`; (L) `??` | left; `??` cannot be mixed with `and`/`or` without parentheses (LN1038) |
| 2 | `and` | left |
| 3 | `<` `>` `<=` `>=` `~=` `==` | left |
| 4 | `\|` | left |
| 5 | `~` | left |
| 6 | `&` | left |
| 7 | `<<` `>>` | left |
| 8 | `..` | right |
| 9 | `+` `-` | left |
| 10 | `*` `/` `//` `%` | left |
| 11 | unary `not` `#` `-` `~` | — |
| 12 | `^` | right |
| 13 (L) | `as`, `is` | left; bind tighter than every binary operator, looser than postfix |
| 14 (L) | postfix `!`, call, index, field | left |
`a + b as integer` = `a + (b as integer)`; `x is Unit and y` = `(x is Unit) and y`; `-x!` = `-(x!)`.
`!` is a prefix-expression suffix, so `x!.foo`, `x!:m()`, `x![1]` and `x!()` are valid; `x!` alone is not an assignment target nor a statement.
`x as integer | mask` = `(x as integer) | mask` (bitwise or); a union cast is `x as (integer | string)`.
v0.10: `a?.b`, `a?.[k]` and `a?:m(...)` give nil when `a` is nil and skip the rest of the chain (up to a `)` or the end of the prefix expression); a chain is not an assignment target (LN1039). `a ?? b` is `b` only when `a` is nil (`false ?? b` is `false`); `b` is evaluated only then (the output may read `b` first only where that cannot be seen; otherwise LN4108, and a chain from a call whose later key or argument calls is LN4109). `(x) => e` is `function(x) return e end`; its body is one expression (a table constructor or a call too). `` `a {e} b` `` is `"a " .. tostring(e) .. " b"` (no `tostring` for strings and numbers); `\{`, `\}` and `` \` `` are the characters, the other escapes are Lua's; an empty `{}` is LN1037.

## 3. Type expressions (L)
```ebnf
type         ::= uniontype
uniontype    ::= ['|'] intertype {'|' intertype}
intertype    ::= postfixtype {'&' postfixtype}
postfixtype  ::= primarytype {'[' ']' | '?' | '[' type ']'}      -- T[]  T?  T[K] (indexed access)
primarytype  ::= 'nil' | 'true' | 'false' | Numeral | ['-'] Numeral | LiteralString
               | typeref
               | 'readonly' postfixtype
               | 'distinct' ['opaque'] type
               | 'keyof' postfixtype
               | 'typeof' Name {'.' Name}                        -- type of a value: a name or field path only
               | functype
               | shapetype
               | tupletype
               | '(' type ')'
               | '(' ')'                                         -- "no values"
               | typeref 'range' bound '..' bound                -- v0.10: integer range 0 .. 255 (R15)
bound        ::= ['-'] Numeral
typeref      ::= Name {'.' Name} [typeargsT]
typeargsT    ::= '<' type {',' type} '>'
functype     ::= 'fun' [typeparams] '(' [ftparams] ')' [':' rettype]
ftparams     ::= ftparam {',' ftparam}
ftparam      ::= [Name ['?'] ':'] type | '...' [':' type]
rettype      ::= type | 'void' | pack {'|' (pack | intertype)}     -- 'void' = '()'; '(A, B) | (C)': linked results (v0.8)
pack         ::= '(' [rtlist] ')'
rtlist       ::= rtitem {',' rtitem}
rtitem       ::= type | '...' [':' type]
shapetype    ::= '{' [shapefield {(',' | ';') shapefield} [',' | ';']] '}'
shapefield   ::= ['readonly'] fieldname ['?'] ':' type            -- v0.10: reserved words too
               | '[' type ']' ':' type                           -- index signature (map part)
tupletype    ::= '[' type {',' type} ']'
typeparams   ::= '<' typeparam {',' typeparam} '>'
typeparam    ::= ['in' | 'out'] Name [':' type] ['=' type]
```
`{[K]: V}` is a shape with only an index signature (a map).
v0.8: `void` (a contextual name) is `()` after `:` of a function or method and in a function type's results; elsewhere LN2018. `self` (a contextual name) is the receiver's type in the instance members of classes, interfaces and declared classes; elsewhere LN2021. In `rettype`, alternatives that are each one value (`(A) | (B)`, `(A) | B`) are the union `A | B`; with any pack of another length they are linked results, one alternative per return. `(A)[]`, `(A)?` and `(A) & B` are types, not packs. Inside a type, `>>` is split into two `>` (nested generics).
v0.10: `T range lo .. hi` needs a base of `integer` (integer bounds), `float` (float bounds) or `number`, and `lo <= hi` (LN2022). Write `0 .. 255` with spaces: `0..255` is a malformed number in Lua. A literal outside the bounds is LN2105; other values of the base fit (checked mode tests them in parameters and `as`; `is` tests the bounds).
A postfix `[` (`T[]`, `T[K]`) must be on the same line as the end of `primarytype`; on a new line `[` is not part of the type (rule R10).

## 4. Declarations (L)
```ebnf
exportmod    ::= 'export' | 'local'
typedecl     ::= [exportmod] 'type' Name [typeparams] '=' type
               | [exportmod] 'interface' Name [typeparams] ['extends' typeref {',' typeref}] {member} 'end'
member       ::= [attributes] memberbody                                    -- v0.8: only '@deprecated(...)'
memberbody   ::= ['readonly'] Name ['?'] ':' type                           -- field
               | Name [typeparams] '(' [ftparams] ')' [':' rettype]          -- method (self implicit)
               | '(' [ftparams] ')' [':' rettype]                           -- call signature
               | '[' type ']' ':' type                                      -- index signature
classdecl    ::= ['abstract'] 'class' Name [typeparams] ['extends' typeref] ['implements' typeref {',' typeref}]
                 {classmember} 'end'
classmember  ::= [attributes] classbody                                     -- v0.8: only '@deprecated(...)'
classbody    ::= {modifier} Name ['?'] ':' type ['=' exp]                  -- field (default)
               | {modifier} 'new' '(' [parlist] ')' block 'end'             -- constructor
               | {modifier} Name [typeparams] '(' [parlist] ')' [':' rettype] block 'end'   -- method
               | {modifier} 'get' Name '(' ')' ':' type block 'end'         -- property getter
               | {modifier} 'set' Name '(' param ')' block 'end'            -- property setter
               | {modifier} Name [typeparams] '(' [parlist] ')' [':' rettype]              -- abstract method (with 'abstract')
modifier     ::= 'private' | 'protected' | 'public' | 'static' | 'readonly' | 'override' | 'abstract'
enumdecl     ::= 'enum' Name [':' ('integer' | 'string')] enumitem {[','] enumitem} [','] 'end'
enumitem     ::= Name ['=' (['-'] Numeral | LiteralString)]
attributes   ::= attribute {attribute}
attribute    ::= '@' Name ['(' [explist] ')']                                 -- v0.9: '@typetest' on one 'declare function'
declaration  ::= 'declare' ( 'global' Name ':' type
                           | 'function' funcname [typeparams] '(' [ftparams] ')' [':' rettype]
                           | 'type' Name [typeparams] '=' type
                           | 'class' Name [typeparams] ['extends' typeref] {member} 'end'
                           | 'enum' Name [':' ('integer' | 'string')] enumitem {[','] enumitem} [','] 'end'
                           | 'extension' typeref {member} 'end'
                           | 'module' LiteralString {declaration} 'end' )
```
Global declarations with a type use the Lua 5.5 statement: `global pop: Pop` (attnamelist with a type).

## 5. Disambiguation rules
| # | Rule |
| --- | --- |
| R1 | `type`, `interface`, `class`, `enum`, `abstract`, `export` start a declaration only at statement start **and** when the next token is a `Name` on the same line (for `export`/`abstract`: one of the declaration words). `declare` starts one when the next token, on the same line, is `function` (reserved word) or one of the names `global`, `type`, `class`, `enum`, `extension`, `module`. Otherwise they are ordinary names (`type(x)`, `class = 1`, `declare(x)`). |
| R2 | `local type`/`local class`/`local enum`/`local interface` followed by `Name` on the same line is a declaration; `local type = 1` is a local named `type`, and so is `local type` + new line + `x = 1`. |
| R3 | `as` / `is` after a complete expression, **on the same line** where it ends, start a cast/test (so `x = y` + new line + `as = 2` stays Lua). A call to a function named `as`/`is` in a `.lluna` file needs `(as)(x)`. `.lua` files never get this rule. |
| R4 | `!` is not a Lua token; postfix `!` always means non-nil assertion. `~=` stays one token. |
| R5 | `::<` after a prefix expression is explicit type arguments; `::` followed by `Name` at statement start is a label. |
| R6 | In a parameter list, `Name ':'` starts a type; method syntax `obj:m()` never occurs there. After `)` of a function's parameter list, `':'` starts the return type. |
| R7 | Inside a type, `<` after a type name always opens generic arguments (types have no comparison operator). |
| R8 | A `class`/`interface`/`enum` body ends at its matching `end`, counted with the usual Lua block keywords inside method bodies. |
| R9 | `fun`, `readonly`, `distinct`, `opaque`, `keyof`, `typeof` are keywords only inside type expressions; `in`/`out` only at the start of a type parameter. |
| R10 | In a type, `[` continues a postfix type (`T[]`, `T[K]`) only on the same line. So in an interface/class body `foo: T` + new line `[string]: V` is a field and then an index signature. |
| R11 | After `as`/`is` the type is a `postfixtype`: a following `\|`, `&`, `<`… is an expression operator. `<` right after a type name still opens generic arguments (R7): `x as Foo<A>`. `typeof` takes only a name path. |
| R12 | `continue` is a statement at statement start unless the next token continues an expression (`=`, `,`, `(`, `.`, `[`, `:`, a string, `{`, `!`, `?`, `::<` or a compound operator): `continue = 1` and `continue(x)` stay Lua. |
| R13 | `match` at statement start starts a statement when the next token can start an expression (not `=`, `,`, `.`, `[`, `:`, `!`, `?`, a compound operator, or `::` without `<`) and the subject expression is followed by the name `when`; otherwise it is an ordinary name (`match(x)` is a call). Inside an arm, `when` at statement start of the arm's own block ends the arm when it is followed, on the same line, by a token that can start a case (a name, a literal, `(`, `{`, `-`, `not`, `#`, `~`, `function`, `...`); so `when = 1`, `t.when` and `return when` + new line keep the name. A default (`p = e`) ends at the first token after the expression; it must be on one line (LN1032) and cannot use `...` (LN1035). A compound assignment's target must be on one line (LN1036). |
| R14 | (v0.10) In an expression, `(` starts a short function when its matching `)` is followed by `=>`, or by `:` + a return type + `=>` (tried, then parsed again as a parenthesised expression when no `=>` follows: `(f):m()` stays a method call). `?.` and `?:` are optional links only when `?` touches the `.`/`:` (no space). |
| R15 | (v0.10) `range` after a type name is a keyword only on the same line and when followed by a number or `-`; elsewhere it is an ordinary name. In a `.lluna` file a reserved word on the same line after `.`, `:`, `?.`, `?:` (so a half-written `t.` does not take the next line's `end`), as a table-constructor key before `=`, or as a shape field name is a field name; `.lua` files keep Lua's rule. |

## 6. Lexical additions
| Token | Where | Note |
| --- | --- | --- |
| `!` | postfix | new token (Lua has none) |
| `?` | after a name or type | new token |
| `@` | before a declaration or a function statement | new token |
| `+=` `-=` `*=` `/=` `//=` `%=` `^=` `..=` | after a target | v0.9, `.lluna` only (`a+=1` in `.lua` is a syntax error as in Lua); `==` after the operator keeps Lua's tokens |
| `??` `=>` | between expressions | v0.10, `.lluna` only |
| `` ` `` | string start | v0.10, `.lluna` only: an interpolated string; `{` … `}` inside holds an expression (nested braces and strings allowed); may span lines; unfinished is LN1002 |
| `--!word` | first comment lines | file directive (`strict`, `nonstrict`, `nocheck`, `strictIndex`, `target 5.5`) |
| `--@lluna-ignore LNxxxx` | line comment | suppresses one diagnostic on the next line |
No new reserved words: every Lluna keyword is contextual.
