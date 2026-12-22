using System.Collections.Generic;
using System.Linq;
using Lluna.Diagnostics;
using Lluna.Text;
using NUnit.Framework;

namespace Lluna.Tests.Checking
{
    /// <summary>L2 checker: each case lists the error and warning codes it must report, in source order.</summary>
    public sealed class CheckerTests
    {
        public static IEnumerable<TestCaseData> Cases() => new[]
        {
            new TestCaseData(@"local a: integer = 1
local b = a + 2
local f: float = 1.5
local s = ""x"" .. a
local t: integer[] = {1, 2, 3}
local m: {[string]: integer} = { a = 1, b = 2 }
local c: { x: integer, z: integer } = { x = 1, z = 2 }
local n = #t + t[1]
print(b, f, s, n, m.a, c.x)
", System.Array.Empty<int>()).SetName("ok_basic"),
            new TestCaseData(@"local function f(x: integer | string | nil): integer
  if type(x) == ""string"" then
    return #x
  elseif x == nil then
    return 0
  end
  return x + 1
end
local function g(x: number): integer
  if math.type(x) == ""integer"" then return x end
  return math.floor(x)
end
print(f(1), g(2))
", System.Array.Empty<int>()).SetName("narrow_type"),
            new TestCaseData(@"type Shape = { kind: ""circle"", r: number } | { kind: ""rect"", w: number, h: number }
local function area(s: Shape): number
  if s.kind == ""circle"" then
    return 3.14 * s.r * s.r
  end
  return s.w * s.h
end
print(area({ kind = ""circle"", r = 2 }))
", System.Array.Empty<int>()).SetName("discriminated"),
            new TestCaseData(@"local M = {}
function M.greet(name: string): string
  return ""hi "" .. name .. M.suffix()
end
function M.suffix(): string return ""!"" end
M.count = 0
M.count = M.count + 1
return M
", System.Array.Empty<int>()).SetName("module"),
            new TestCaseData(@"type Tree = { value: integer, children: Tree[] }
local t: Tree = { value = 1, children = { { value = 2, children = {} } } }
local function sum(n: Tree): integer
  local s = n.value
  for _, c in ipairs(n.children) do s = s + sum(c) end
  return s
end
print(sum(t))
", System.Array.Empty<int>()).SetName("recursive_alias"),
            new TestCaseData(@"local function f(x: string?): string
  assert(x, ""need x"")
  return x
end
local function g(x: integer?): integer
  local y = assert(x)
  return y
end
", System.Array.Empty<int>()).SetName("assert_narrow"),
            new TestCaseData(@"local function f(u: { hp: integer }?): integer
  local hp = u and u.hp or 0
  return hp
end
local t: integer = nil or 5
", System.Array.Empty<int>()).SetName("and_or"),
            new TestCaseData(@"local function f(x: integer?): integer
  if not x then error(""no"") end
  return x
end
", System.Array.Empty<int>()).SetName("error_never"),
            new TestCaseData(@"--!nonstrict
local function f(x) return x + 1 end
print(undefinedThing)
local u: string? = nil
print(u:upper())
", System.Array.Empty<int>()).SetName("nonstrict"),
            new TestCaseData(@"--!strict
type Cell = { x: integer, z: integer }
type Unit = { id: integer, kind: ""brave"" | ""warrior"" | ""shaman"", hp: integer, cell: Cell, target: Unit? }
type Squad = { name: string, units: Unit[], leader: Unit? }

local M = {}

local squads: {[string]: Squad} = {}
local nextId = 1

function M.newUnit(kind: ""brave"" | ""warrior"" | ""shaman"", x: integer, z: integer): Unit
  local u: Unit = { id = nextId, kind = kind, hp = 100, cell = { x = x, z = z } }
  nextId = nextId + 1
  return u
end

function M.squad(name: string): Squad
  local s = squads[name]
  if s == nil then
    s = { name = name, units = {} }
    squads[name] = s
  end
  return s
end

function M.add(name: string, u: Unit)
  local s = M.squad(name)
  table.insert(s.units, u)
  if not s.leader or u.kind == ""shaman"" then
    s.leader = u
  end
end

local function distance(a: Cell, b: Cell): integer
  local dx, dz = a.x - b.x, a.z - b.z
  return math.abs(dx) + math.abs(dz)
end

function M.closest(s: Squad, to: Cell): Unit?
  local best: Unit? = nil
  local bestD = math.maxinteger
  for _, u in ipairs(s.units) do
    local d = distance(u.cell, to)
    if d < bestD then
      best, bestD = u, d
    end
  end
  return best
end

function M.report(s: Squad): string
  local parts: string[] = {}
  for i, u in ipairs(s.units) do
    parts[#parts + 1] = string.format(""%d:%s(%d)"", i, u.kind, u.hp)
  end
  local leader = s.leader
  local head = leader and (""leader "" .. leader.id) or ""no leader""
  return head .. "" "" .. table.concat(parts, "","")
end

function M.damage(u: Unit, amount: integer): boolean
  u.hp = math.max(0, u.hp - amount)
  if u.target then
    u.target.hp = u.target.hp - 1
  end
  return u.hp == 0
end

local counts: {[string]: integer} = {}
for _, s in pairs(squads) do
  for _, u in ipairs(s.units) do
    counts[u.kind] = (counts[u.kind] or 0) + 1
  end
end

local function onTick(tick: integer, ...: any)
  if tick % 10 ~= 0 then return end
  local s = squads[""main""]
  if not s then return end
  local u = M.closest(s, { x = 0, z = 0 })
  if u then print(u.id, M.report(s)) end
end

M.onTick = onTick
return M
", System.Array.Empty<int>()).SetName("game"),
            new TestCaseData(@"type U = { hp: integer, target: U? }
local function f(u: U)
  if u.target then u.target.hp = u.target.hp - 1 end
  if u.target ~= nil then u.target = nil end
end", System.Array.Empty<int>()).SetName("path_narrowing"),
            new TestCaseData(@"type U = { hp: integer, target: U? }
local function f(u: U, v: U)
  if u.target then
    u = v
    print(u.target.hp)
  end
end", new[] { 2201 }).SetName("path_reset"),
            new TestCaseData(@"local M = {}
function M.a(): integer return M.b() end
function M.b(): integer return 1 end
return M", System.Array.Empty<int>()).SetName("expando_reads_later_fields"),
            new TestCaseData(@"local M = { n = 1 }
M.n = ""x""", new[] { 2001 }).SetName("expando_wrong_type"),
            new TestCaseData(@"local s = ""abc""
local n: integer = s:len()
local u: string = s:upper():lower()
local bad: integer = s:upper()", new[] { 2001 }).SetName("string_methods"),
            new TestCaseData(@"local a: integer = math.abs(-3)
local b: float = math.abs(1.5)
local c = math.abs(""x"")", new[] { 2013 }).SetName("overloads"),
            new TestCaseData(@"local xs: string[] = {}
for i, v in ipairs(xs) do local n: string = i end", new[] { 2001 }).SetName("ipairs_types"),
            new TestCaseData(@"local t = { a = 1, b = 2 }
for k, v in pairs(t) do local s: string = k; local n: integer = v end", System.Array.Empty<int>()).SetName("pairs_shape"),
            new TestCaseData(@"local xs: integer[] = {}
table.insert(xs, 1)
table.insert(xs, ""a"")
local last: integer? = table.remove(xs)", new[] { 2001 }).SetName("table_insert"),
            new TestCaseData(@"print(nope)", new[] { 3001 }).SetName("unknown_name"),
            new TestCaseData(@"local x: Nope = 1", new[] { 3002 }).SetName("unknown_type"),
            new TestCaseData(@"local function f(x: unknown): integer
  if type(x) == ""number"" then return math.floor(x) end
  return x.y
end", new[] { 2303 }).SetName("unknown_must_narrow"),
            new TestCaseData(@"local a: integer = 7 // 2
local b: float = 7 / 2
local c: integer = 7 / 2", new[] { 2103 }).SetName("integer_division"),
            new TestCaseData(@"local a: integer = 1 << 4 | 2
local s: string = ""n="" .. 1
local bad = {} .. ""x""", new[] { 2009 }).SetName("bitwise_and_concat"),
            new TestCaseData(@"local n = 1
n()", new[] { 2004 }).SetName("not_callable"),
            new TestCaseData(@"local t = { f = function(): integer return 1 end }
t:f()", new[] { 2016 }).SetName("method_without_self"),
            new TestCaseData(@"local a: integer = (""x"" as any)", System.Array.Empty<int>()).SetName("cast"),
            new TestCaseData(@"local m: {[string]: integer} = {}
local v: integer = m.a!
local w = (1)!", new[] { 2203 }).SetName("non_nil_assert"),
            new TestCaseData(@"local m: {[string]: integer} = {}
local v: integer = m[""a""]", new[] { 2001 }).SetName("map_index_is_optional"),
            new TestCaseData(@"local x: integer | string = 1
x = ""a""
x = true", new[] { 2001 }).SetName("union_assign"),
            new TestCaseData(@"local mode: ""attack"" | ""defend"" = ""attack""
mode = ""flee""", new[] { 2001 }).SetName("literal_union"),
            new TestCaseData(@"local k <const> = ""attack""
local m: ""attack"" | ""defend"" = k
local j = ""attack""
local n: ""attack"" | ""defend"" = j", new[] { 2001 }).SetName("const_keeps_literal"),
            new TestCaseData(@"local function f(...: integer): integer
  local a, b = ...
  return a + b + select(""#"", ...)
end", System.Array.Empty<int>()).SetName("vararg_types"),
            new TestCaseData(@"local xs: (integer?)[] = {}
for _, x in ipairs(xs) do
  if not x then goto continue end
  print(x + 1)
  ::continue::
end", System.Array.Empty<int>()).SetName("goto_continue_narrowing"),
            new TestCaseData(@"local x: integer? = 1
while x do
  x = nil
end", System.Array.Empty<int>()).SetName("while_narrowing_reset"),
            new TestCaseData(@"local n = 0
repeat n = n + 1 until n > 3", System.Array.Empty<int>()).SetName("repeat_until"),
            new TestCaseData(@"for i = 0.5, 2 do local q: float = i end", System.Array.Empty<int>()).SetName("numeric_for_float"),
            new TestCaseData(@"type F = fun(a: integer, b: integer): boolean
local f: F = function(a, b) return a < b end
local g: F = function(a, b) return a .. b end", new[] { 2001 }).SetName("function_type_contextual"),
            new TestCaseData(@"local defaults = { hp = 100, name = ""x"" }
local copy: typeof defaults = { hp = 1, name = ""y"" }
local bad: typeof defaults = { hp = ""no"", name = ""y"" }", new[] { 2001 }).SetName("typeof"),
            new TestCaseData(@"type C = { x: integer, z: integer }
local k: keyof C = ""x""
local bad: keyof C = ""y""", new[] { 2001 }).SetName("keyof"),
            new TestCaseData(@"type C = { x: integer, z: integer }
local v: C[""x""] = 1
local bad: C[""x""] = ""a""", new[] { 2001 }).SetName("indexed_access"),
            new TestCaseData(@"type A = { id: integer }
local xs: { id: integer, hp: integer }[] = {}
local ro: readonly A[] = xs
local rw: A[] = xs", new[] { 2001 }).SetName("readonly_covariance"),
            new TestCaseData(@"local f: fun(x: integer): () = function(x: number) end
local g: fun(x: number): () = function(x: integer) end", new[] { 2001 }).SetName("function_variance"),
            new TestCaseData(@"--!nocheck
local x: integer = ""not checked""", System.Array.Empty<int>()).SetName("nocheck"),
            new TestCaseData(@"--@lluna-ignore LN2001
local x: integer = ""silenced""", System.Array.Empty<int>()).SetName("ignore"),            new TestCaseData(@"type T = T?
local x: T | string = nil", new[] { 3012 }).SetName("review_self_alias_union"),
            new TestCaseData(@"type A = B | nil
type B = A | string
local x: A = ""s""", new[] { 3012 }).SetName("review_mutual_alias_union"),
            new TestCaseData(@"type Shape = { kind: ""circle"", r: number } | { kind: ""rect"", w: number, h: number }
local s: Shape = { kind = ""rect"", w = 1, h = 2 }", System.Array.Empty<int>()).SetName("review_union_table_target"),
            new TestCaseData(@"type U = { hp: integer, target: U? }
local function f(u: U) if u.target ~= nil then u.target.hp = 1 end end", System.Array.Empty<int>()).SetName("review_path_not_nil"),
            new TestCaseData(@"type U = { hp: integer, target?: U }
local function f(u: U, x: U) if u.target == nil then u.target = x end end", System.Array.Empty<int>()).SetName("review_optional_discriminant"),
            new TestCaseData(@"type U = { speed: float }
local function f(u: U) if u.speed == 0 then u.speed = 1.5 end end
local function g(v: float) if v == 0 then v = 1.5 end return v end", System.Array.Empty<int>()).SetName("review_int_literal_vs_float"),
            new TestCaseData(@"local function f(): integer
  while true do break end
end
local y: integer
while true do y = 1; break end
print(y)
local x: integer? = nil
while not x do break end
local z: integer = x", new[] { 2011, 2001 }).SetName("review_while_break"),
            new TestCaseData(@"local function read(): string? return nil end
local line: string?
repeat line = read() until line
local s: string = line
local function g(): integer
  repeat return 1 until false
end", System.Array.Empty<int>()).SetName("review_repeat_until"),
            new TestCaseData(@"local s = ""abc""
local n = s:byte(1) + 1
local function f(): integer return s:byte(1) end", System.Array.Empty<int>()).SetName("review_tail_single_value"),
            new TestCaseData(@"type A = B | integer
type B = string?
local function f(a: A) print(a + 1) end
local r: readonly Cell = { x = 1 }
r.x = 2
type Cell = { x: integer }
local k: keyof Cell = ""y""
local v: Cell[""x""] = 1", new[] { 2009, 2006, 2001 }).SetName("review_forward_alias"),
            new TestCaseData(@"local M = {}
function M.f(x) return x end
return M", new[] { 2301 }).SetName("review_expando_function_strict"),
            new TestCaseData(@"local M = { current = nil }
M.current = 5", System.Array.Empty<int>()).SetName("review_nil_field_is_unknown"),
            new TestCaseData(@"local defaults = { hp = 1 }
type D = typeof defaults
local d: D = { hp = ""no"" }", new[] { 2001 }).SetName("review_typeof_alias"),
            new TestCaseData(@"type A = { f: fun(self: A): integer, k: ""a"" } | { f: fun(self: any): string, k: ""b"" }
local function g(x: A): integer | string return x:f() end
local function h(x: A): integer return x:f() end", new[] { 2001 }).SetName("review_union_of_functions"),
            new TestCaseData(@"type A = { a: integer }
type B = { b: integer }
local function f(x: A & B) local y: { a: integer, b: integer } = x end
local z: A & B = { a = 1, b = 2 }", System.Array.Empty<int>()).SetName("review_intersection_shapes"),
            new TestCaseData(@"local x = 0x1p99999999999", System.Array.Empty<int>()).SetName("review_huge_hex_exponent"),
            new TestCaseData(@"local xs: integer[] = { [1] = ""a"" }", new[] { 2001 }).SetName("review_keyed_array_value"),
            new TestCaseData(@"local t: { n: integer, [string]: integer } = { n = 1 }
t.k = nil
t[""k""] = nil", System.Array.Empty<int>()).SetName("review_index_signature_delete"),
            new TestCaseData(@"local count = 3
local f: float = count", new[] { 2104 }).SetName("review_integer_to_float_hint"),
            new TestCaseData(@"type X = integer
type X = string", new[] { 3003 }).SetName("review_duplicate_alias"),
            new TestCaseData(@"local a: any = 1
for i = a, 10 do local q: integer = i end", new[] { 2103 }).SetName("review_for_any_start"),
            new TestCaseData(@"local Class = {}
Class.__index = Class
function Class.new()
  local self = setmetatable({}, Class)
  self.x = 1
  self:hello()
  return self
end
function Class:hello(): () print(""hi"") end
return Class", System.Array.Empty<int>()).SetName("review_class_idiom"),
            new TestCaseData(@"type U = { hp: integer, target: U? }
local function f(u: U)
  if u.target then
    u[""target""] = nil
    print(u.target.hp)
  end
end", new[] { 2201 }).SetName("review_path_reset_by_index"),
            new TestCaseData(@"local function f(u: userdata) u.x = 1; print(u.y) end", System.Array.Empty<int>()).SetName("review_userdata_write"),
            new TestCaseData(@"type S = { kind: ""a"", target: S? } | { kind: ""b"" }
local function f(s: S)
  if s.kind == ""a"" and s.target then print(s.target.kind) end
end", System.Array.Empty<int>()).SetName("review_discriminant_and_path"),
            new TestCaseData(@"local function map<T, U>(xs: T[], f: fun(x: T): U): U[]
  local out: U[] = {}
  for i, x in ipairs(xs) do out[i] = f(x) end
  return out
end
local nums: integer[] = { 1, 2, 3 }
local strs: string[] = map(nums, function(n) return tostring(n) end)
local bad: integer[] = map(nums, function(n) return tostring(n) end)
local function first<T>(xs: T[]): T? return xs[1] end
local f: integer? = first(nums)
local g: string? = first(nums)
local function id<T>(x: T): T return x end
local s: string = id(""a"")
local e = id::<integer>(1)
local e2 = id::<integer>(""x"")", new[] { 2001, 2001, 2002 }).SetName("generic_map_infers_from_literal"),
            new TestCaseData(@"type Pair<A, B> = [A, B]
local p: Pair<integer, string> = { 1, ""a"" }
local q: Pair<integer, string> = { ""a"", 1 }
type Tree<T> = { value: T, children: Tree<T>[] }
local t: Tree<integer> = { value = 1, children = { { value = 2, children = {} } } }
local u: Tree<integer> = { value = 1, children = { { value = ""x"", children = {} } } }
type Box<T = integer> = { v: T }
local b: Box = { v = 1 }
local c: Box<string> = { v = 1 }
local d: Pair<integer> = { 1, 2 }
type N<T: number> = { n: T }
local n: N<string> = { n = ""x"" }", new[] { 2001, 2001, 2001, 2001, 4203, 4201 }).SetName("generic_aliases_defaults_constraints"),
            new TestCaseData(@"interface Positioned
  readonly x: integer
  readonly z: integer
end
interface Damageable
  hp: integer
  damage(amount: integer): boolean
end
interface Unit extends Positioned, Damageable
  name: string
end
local function hit(u: Unit): boolean
  u.hp = u.hp - 1
  u.x = 3
  return u:damage(1)
end
local w = { x = 1, z = 2, hp = 10, name = ""w"", damage = function(self, amount: integer): boolean return true end }
hit(w)
hit({ x = 1, z = 2, hp = 1, name = ""n"" })
interface Comparable<T>
  compare(other: T): integer
end
local function max<T: Comparable<T>>(a: T, b: T): T
  if a:compare(b) > 0 then return a end
  return b
end", new[] { 2006, 2301, 2008 }).SetName("interfaces_extends_readonly_methods"),
            new TestCaseData(@"type UnitId = distinct integer
type BuildingId = distinct integer
type Key = distinct opaque string
local function unit(id: UnitId): () end
local u: UnitId = 5 as UnitId
local b: BuildingId = 7 as BuildingId
unit(u)
unit(b)
unit(5)
local n: integer = u + 1
local k: Key = ""a"" as Key
local s: string = k
local l = #k
local m: {[Key]: integer} = {}
m[k] = 1", new[] { 2002, 2002, 2001, 2009 }).SetName("distinct_and_opaque"),
            new TestCaseData(@"type Cfg = { a: integer, b: string, c?: boolean }
local p: Partial<Cfg> = { a = 1 }
local r: Required<Cfg> = { a = 1, b = ""x"" }
local k: Pick<Cfg, ""a""> = { a = 1 }
local o: Omit<Cfg, ""a""> = { b = ""x"" }
local ro: Readonly<Cfg> = { a = 1, b = ""x"" }
ro.a = 2", new[] { 2008, 2006 }).SetName("utility_generics"),
            new TestCaseData(@"local function bad<T>(x: T): integer return x end
local function ok<T: number>(x: T): number return x + 1 end
local function keys<K, V>(m: {[K]: V}): K[]
  local out: K[] = {}
  for k in pairs(m) do out[#out + 1] = k end
  return out
end
local ks: string[] = keys({ a = 1, b = 2 })
local ks2: string[] = keys({ [1] = true })
interface Node
  value: integer
  next: Node?
end
local function len(n: Node?): integer
  local c = 0
  while n do c = c + 1; n = n.next end
  return c
end
interface Stack<T>
  push(v: T): ()
  pop(): T?
end
local function drain<T>(s: Stack<T>): T[]
  local out: T[] = {}
  local v = s:pop()
  while v ~= nil do out[#out + 1] = v; v = s:pop() end
  return out
end
interface Fn
  (x: integer): string
  name: string
end
local function call(f: Fn): string return f(1) .. f.name end
local apply: fun<T>(x: T): T = function(x) return x end
local r: integer = apply(1)", new[] { 2001, 2001 }).SetName("generic_bodies_and_interfaces"),
            new TestCaseData(@"--!nonstrict
local function id<T>(x: T): T return x end
local a = id(1) + 1
local xs = {}
table.insert(xs, 1)", System.Array.Empty<int>()).SetName("generic_nonstrict"),
            new TestCaseData(@"type U = { hp: integer }
local us: U[] = {}
table.sort(us, function(a, b) return a.hp < b.hp end)
table.sort(us, function(a, b) return a.mp < b.mp end)
local m: {[string]: integer} = {}
local v: integer? = rawget(m, ""a"")
local w: string? = rawget(m, ""a"")", new[] { 2005, 2005, 2001 }).SetName("library_generics"),
            new TestCaseData(@"type A<T> = { v: T, next: A<T[]>? }
local a: A<integer> = { v = 1, next = { v = { 2 }, next = nil } }
local b: A<integer> = a
type L<T> = { head: T, tail: L<T>? }
local l: L<string> = { head = ""a"", tail = { head = ""b"" } }
local m: L<integer> = l
type Id<T> = T
type Self = Id<Self>", new[] { 2001 }).SetName("recursive_generic_aliases"),
            new TestCaseData(@"local function id<T>(x: T): T return x end
local a = id::<integer, string>(1)", new[] { 4203 }).SetName("generic_explicit_arity"),
            new TestCaseData(@"local function make<T>(): T[] return {} end
local xs = make()
local ys = make::<integer>()", new[] { 4202 }).SetName("generic_cannot_infer"),
            new TestCaseData(@"local function inc<T: number>(x: T): number return x + 1 end
local a = inc(1)
local b = inc(""x"")", new[] { 4201 }).SetName("generic_constraint_at_call"),
            new TestCaseData(@"local function f<T>(x: T): T return 1 end", new[] { 2001 }).SetName("typeparam_is_rigid"),
            new TestCaseData(@"interface F
  (x: integer): string
end
local f: F = function(x: integer): string return tostring(x) end
local s: string = f(1)", System.Array.Empty<int>()).SetName("interface_call_signature"),
            new TestCaseData(@"interface A extends integer
  x: integer
end
type P = Partial<string>", new[] { 4204, 4205 }).SetName("interface_and_utility_need_tables"),
            new TestCaseData(@"type Id = distinct integer
local a = ""x"" as Id", new[] { 2302 }).SetName("distinct_cast_warning"),
            new TestCaseData(@"type Pred<T> = fun(v: T): boolean
local p: Pred<integer> = function(v) return v > 1 end
local q: Pred<string> = function(v) return v > 1 end", new[] { 2009 }).SetName("generic_function_type_alias"),
            new TestCaseData(@"local function k<T: {a: integer}?>(t: T): () local v = t.a end
type U = distinct ({a: integer} | {a: string})
local function q(u: U) local w = u.a end", new[] { 2201 }).SetName("review3_open_typeparam_members"),
            new TestCaseData(@"local function first<T>(xs: T[]): T? return xs[1] end
local a: any = {}
local x = first(a)
local y = rawget(a, ""k"")
local z = table.move(a, 1, 2, 3)", System.Array.Empty<int>()).SetName("review3_any_argument_infers_any"),
            new TestCaseData(@"local function f<K: string | integer>(k: K): string | integer return k end
type D = distinct (string | integer)
local function g(d: D): string | integer return d end", System.Array.Empty<int>()).SetName("review3_union_constraint_fits_union"),
            new TestCaseData(@"type C = { x: integer, y: string }
local function get<K: keyof C>(k: K): K return k end
local a: ""x"" = get(""x"")
local function m<T: ""n"" | ""s"">(t: T): T return t end
local b = m(""n"")
local c = get(""zz"")", new[] { 4201 }).SetName("review3_literal_constraints_keep_literals"),
            new TestCaseData(@"type Id<T> = distinct T
local a: Id<integer> = 1 as Id<integer>
local n: integer = a + 1
local s: Id<string> = a", new[] { 2001 }).SetName("review3_generic_distinct"),
            new TestCaseData(@"interface Box<T>
  put<U: T>(x: U): U
end
local function f(b: Box<integer>) local r: integer = b:put(1) local q = b:put(""x"") end", new[] { 4201 }).SetName("review3_inner_generic_constraint"),
            new TestCaseData(@"type C = { a: integer, b: string }
type P<T> = Partial<T>
local p: P<C> = { a = 1 }
type RO<T> = Readonly<T>
local r: RO<C> = { a = 1, b = ""x"" }
r.a = 2
type Ks<T> = keyof T
local k: Ks<C> = ""zz""
type Fa<T> = T[""a""]
local f: Fa<C> = 1", new[] { 2006, 2001 }).SetName("review3_deferred_operators"),
            new TestCaseData(@"local function num<T: number>(x: T): T return x end
local f: fun(x: string): string = num
local g: fun<T>(x: T): T = num
local ok: fun(x: integer): integer = num
local function mk<T>(): T[] return {} end
local h: fun(): integer[] = mk", new[] { 2001, 2001 }).SetName("review3_generic_source_constraints"),
            new TestCaseData(@"local ns: integer[] = { 3, 1, 2 }
local function cmp(a: number, b: number): boolean return a < b end
table.sort(ns, cmp)", System.Array.Empty<int>()).SetName("review3_callback_params_contravariant"),
            new TestCaseData(@"local function conv<T, U>(x: T): U return x as any end
local a = conv::<integer>(1)
local function plain(x: integer): integer return x end
local b = plain::<integer>(1)
local both: (fun<T>(x: T): T[]) & (fun(x: string, y: string): string) = nil as any
local c = both::<string>(1)
local d: string[] = both::<string>(""s"")", new[] { 4203, 4203, 2013 }).SetName("review3_explicit_type_args"),
            new TestCaseData(@"local function ap<T>(f: fun(x: T): T): T return nil as any end
local r = ap(function(x) return x end)", new[] { 4202 }).SetName("review3_unbound_does_not_escape"),
            new TestCaseData(@"local function make<T>(): T[] return {} end
local xs: integer[] = make()", System.Array.Empty<int>()).SetName("review3_infer_from_expected"),
            new TestCaseData(@"local function sw<A, B>(p: [A, B]): [B, A] return { p[2], p[1] } end
local r = sw({ 1, ""a"" })
local s: [string, integer] = r", System.Array.Empty<int>()).SetName("review3_tuple_literal_inference"),
            new TestCaseData(@"local t: [integer, string] = { 1, ""a"" }
local x = rawget(t, 1)
local ro: readonly integer[] = { 1 }
local y = rawget(ro, 1)
local z = rawget({}, ""k"")", System.Array.Empty<int>()).SetName("review3_rawget_reads_anything"),
            new TestCaseData(@"type UnitId = distinct integer
local n: integer? = 1
local a = n as UnitId?
local xs: integer[] = { 1 }
local b = xs as UnitId[]", System.Array.Empty<int>()).SetName("review3_nested_distinct_casts"),
            new TestCaseData(@"local cfg = { speed = 1 }
interface I
  c: typeof cfg
end
local i: I = { c = ""x"" }", new[] { 2001 }).SetName("review3_interface_typeof_in_order"),
            new TestCaseData(@"interface A
  x: integer
end
interface B extends A
  x: string
end
interface C
  x: string
end
interface D extends A, C
end
interface E extends A
  x: 1
end", new[] { 4206, 4206 }).SetName("review3_extends_conflicts"),
            new TestCaseData(@"type C = { a: integer, b: string }
type P1 = Pick<C, ""zz"">
type P2 = Omit<C, ""zz"">
type P3 = Pick<C, integer>
type P4 = Pick<C, ""a"">", new[] { 4201, 4201, 4201 }).SetName("review3_pick_omit_keys"),
        };

        [TestCaseSource(nameof(Cases))]
        public void Reports(string source, int[] expected)
        {
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("t.lluna", source), SourceKind.Lluna);
            int[] codes = r.Diagnostics.Items.Where(d => d.Severity != Severity.Info).Select(d => d.Code).ToArray();
            Assert.That(codes, Is.EqualTo(expected), string.Join("\n", r.Diagnostics.Items.Select(d => d.ToString())));
            Assert.That(r.Output == null, Is.EqualTo(r.Diagnostics.HasErrors));
        }

        [Test]
        public void InfersLocalTypes()
        {
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("t.lluna",
                "local a = 1\nlocal b = 1.5\nlocal c = 'x'\nlocal d <const> = 'k'\nlocal e = { 1, 2 }\nlocal f = { x = 1, y = 'a' }\n" +
                "local function g(n: integer) return n * 2, 'ok' end\nlocal h = a / 2\n"), SourceKind.Lluna);
            var types = r.Check!.Symbols.ToDictionary(p => p.Key.Name, p => r.Check.Table.Display(p.Value));
            Assert.That(types["a"], Is.EqualTo("integer"));
            Assert.That(types["b"], Is.EqualTo("float"));
            Assert.That(types["c"], Is.EqualTo("string"));
            Assert.That(types["d"], Is.EqualTo("\"k\""));
            Assert.That(types["e"], Is.EqualTo("integer[]"));
            Assert.That(types["f"], Is.EqualTo("{ x: integer, y: string }"));
            Assert.That(types["g"], Is.EqualTo("fun(n: integer): (integer, string)"));
            Assert.That(types["h"], Is.EqualTo("float"));
        }

        [Test]
        public void HostDeclarations()
        {
            var api = SourceText.FromString("pop.d.lluna",
                "declare type UnitId = integer\ndeclare global pop: { version: string }\ndeclare function pop.unit(id: UnitId): { hp: integer }?\n");
            var compiler = new LlunaCompiler(new[] { api });
            CompileResult ok = compiler.Compile(SourceText.FromString("a.lluna",
                "local id: UnitId = 3\nlocal u = pop.unit(id)\nif u then print(u.hp, pop.version) end"), SourceKind.Lluna);
            Assert.That(ok.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
            CompileResult bad = compiler.Compile(SourceText.FromString("b.lluna", "print(pop.unit('x').hp)"), SourceKind.Lluna);
            Assert.That(bad.Diagnostics.Items.Select(d => d.Code), Is.EqualTo(new[] { 2002, 2201 }));
            Assert.That(compiler.DeclarationDiagnostics.Count, Is.EqualTo(0));
        }

        [Test]
        public void OverloadsAreTriedInDeclarationOrder()
        {
            var api = SourceText.FromString("o.d.lluna", "declare type Big = { n: integer }\ndeclare function f(x: number): string\ndeclare function f(x: integer): integer\n" +
                "declare function g(x: integer): integer\ndeclare function g(x: number): string\n");
            CompileResult r = new LlunaCompiler(new[] { api }).Compile(SourceText.FromString("a.lluna",
                "local a: string = f(1)\nlocal b: integer = g(1)"), SourceKind.Lluna);
            Assert.That(r.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
        }

        [Test]
        public void NestedOverloadedCallsStayLinear()
        {
            string e = "1";
            for (int i = 0; i < 40; i++) e = "math.max(" + e + ", " + i + ")";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("t.lluna", "local m: integer = " + e), SourceKind.Lluna);
            Assert.That(r.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
            Assert.That(sw.ElapsedMilliseconds, Is.LessThan(2000));
        }

        [Test]
        public void NestedGenericCallsStayLinear()
        {
            string e = "1";
            for (int i = 0; i < 40; i++) e = "id(" + e + ")";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("t.lluna",
                "local function id<T>(x: T): T return x end\nlocal m: integer = " + e), SourceKind.Lluna);
            Assert.That(r.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
            Assert.That(sw.ElapsedMilliseconds, Is.LessThan(2000));
        }

        [Test]
        public void ExpandingGenericDeclarationsFreezeQuickly()
        {
            var api = SourceText.FromString("x.d.lluna", "declare type A<T> = { v: T, l: A<T[]>?, r: A<{[string]: T}>? }\ndeclare global a: A<integer>\n");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var compiler = new LlunaCompiler(new[] { api });
            CompileResult r = compiler.Compile(SourceText.FromString("a.lluna",
                "local n: integer = a.v\nlocal m: integer[]? = a.l and a.l.v\nlocal s: string = a.v"), SourceKind.Lluna);
            Assert.That(r.Diagnostics.Items.Select(d => d.Code), Is.EqualTo(new[] { 2001 }));
            Assert.That(sw.ElapsedMilliseconds, Is.LessThan(3000));
        }

        [Test]
        public void PlainLuaIsNeverTypeChecked()
        {
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("t.lua", "local x = 1 + {}"), SourceKind.Lua);
            Assert.That(r.Check, Is.Null);
            Assert.That(r.Diagnostics.Count, Is.EqualTo(0));
        }
    }
}
