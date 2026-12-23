using System.Collections.Generic;
using System.Linq;
using Lluna.Diagnostics;
using Lluna.Text;
using NUnit.Framework;

namespace Lluna.Tests.Checking
{
    /// <summary>L8 (plan §12): each case lists the error and warning codes it must report, in source order.</summary>
    public sealed class SecondRoundTests
    {
        public static IEnumerable<TestCaseData> Cases() => new[]
        {
            // §12.1 void
            new TestCaseData(@"local function a(x: integer): void print(x) end
local function b(x: integer) print(x) end
local function c(): void return a(1) end
local cb: fun(): void = function() return 5 end
local d: fun(n: integer): () = a
a(1); b(2); c(); cb(); d(3)
", System.Array.Empty<int>()).SetName("void_ok"),
            new TestCaseData(@"local function a(x: integer): void print(x) end
local function b(x: integer) print(x) end
local r = a(1)
local u = b(1) or 3
print(a(2))
local t = { a(5) }
local v: void = nil
local function w(): void return 1 end
print(r, u, t, v, w)
", new[] { 2019, 2019, 2019, 2019, 2018, 2012 }).SetName("void_misuse"),
            new TestCaseData(@"type void = integer
local x: void = 1
local function f(): void return 2 end
print(x, f())
", System.Array.Empty<int>()).SetName("void_user_alias"),
            // §12.1 recursion
            new TestCaseData(@"local function fact(n: integer)
  if n <= 1 then return 1 end
  return n * fact(n - 1)
end
local function sum(t: number[], i: integer)
  if i > #t then return 0 end
  return t[i] + sum(t, i + 1)
end
local function pair(n: integer)
  if n == 0 then return ""a"", 0 end
  local s, k = pair(n - 1)
  return s .. ""b"", k + 1
end
local function walk(n: integer)
  if n > 0 then walk(n - 1) end
end
local M = {}
function M.depth(n: integer)
  if n == 0 then return 0 end
  return 1 + M.depth(n - 1)
end
function M:name(n: integer)
  if n == 0 then return """" end
  return ""-"" .. self:name(n - 1)
end
local a: integer = fact(3)
local b: number = sum({ 1.5 }, 1)
local c: string, d: integer = pair(2)
walk(1)
local e: integer = M.depth(2)
local f: string = M:name(2)
print(a, b, c, d, e, f)
return M
", System.Array.Empty<int>()).SetName("recursion_ok"),
            new TestCaseData(@"local function fact(n: integer)
  if n <= 1 then return 1 end
  return n * fact(n - 1)
end
local M = {}
function M.depth(n: integer)
  if n == 0 then return 0 end
  return 1 + M.depth(n - 1)
end
local function loop(n: integer)
  return loop(n)
end
local a: string = fact(3)
local b: string = M.depth(1)
print(a, b, loop(1))
return M
", new[] { 2020, 2001, 2001 }).SetName("recursion_errors"),
            new TestCaseData(@"local function find(x: any, n: integer)
  if n == 0 then return x end
  return find(x, n - 1)
end
print(find(1, 2))
", System.Array.Empty<int>()).SetName("recursion_any"),
            // §12.1 self
            new TestCaseData(@"class Node
  value: integer = 0
  next: self? = nil
  setValue(v: integer): self
    self.value = v
    return self
  end
  same(other: self): boolean return other.value == self.value end
end
class Named extends Node
  name: string = """"
  setName(n: string): self
    self.name = n
    return self
  end
end
interface Chain
  with(x: integer): self
end
class Impl implements Chain
  x: integer = 0
  with(x: integer): self
    self.x = x
    return self
  end
end
class Pool<T>
  items: T[] = {}
  add(x: T): self
    table.insert(self.items, x)
    return self
  end
end
local n = Named.new()
local a: Named = n:setValue(1):setName(""a"")
local b: string = n:setValue(2).name
local c: boolean = n:same(Named.new())
local e: Named? = n.next
n.next = Named.new()
local i = Impl.new()
local j: Impl = i:with(1):with(2)
local ch: Chain = i
local k: Chain = ch:with(3)
local pp: Pool<integer> = Pool.new()
local p: Pool<integer> = pp:add(1):add(2)
local function first<N: Node>(x: N): N return x:setValue(0) end
print(a, b, c, e, j, k, p, first(n))
", System.Array.Empty<int>()).SetName("self_ok"),
            new TestCaseData(@"class Node
  value: integer = 0
  next: self? = nil
  same(other: self): boolean return other.value == self.value end
  static make(): self return Node.new() end
end
class Named extends Node
  name: string = """"
end
type F = fun(x: self): integer
local n = Named.new()
print(n:same(Node.new()))
n.next = Node.new()
", new[] { 2021, 2021, 2002, 2001 }).SetName("self_errors"),
            // §12.2 utility types
            new TestCaseData(@"type Cfg = { name: string, size: integer, tag?: string }
local r: Record<string, integer> = { a = 1 }
local s: Set<string> = { a = true }
local nn: NonNil<string?> = ""x""
type P = ""a"" | ""b"" | 1 | nil
local ex: Exclude<P, string | nil> = 1
local ey: Extract<P, string> = ""a""
local function f(a: integer, b?: string): boolean return true end
local rt: ReturnType<typeof f> = true
local pt: Parameters<typeof f> = { 1, nil }
local v: Values<Cfg> = ""x""
local function get<T, K: keyof T>(t: T, k: K): T[K] return t[k] end
local function put<T, K: keyof T>(t: T, k: K, x: T[K]) t[k] = x end
local function strip<T>(x: T): NonNil<T> return x! end
local cfg: Cfg = { name = ""a"", size = 1 }
local n: string = get(cfg, ""name"")
local z: integer = get(cfg, ""size"")
put(cfg, ""size"", 2)
local w: string = strip(cfg.tag)
print(r, s, nn, ex, ey, rt, pt, v, n, z, w)
", System.Array.Empty<int>()).SetName("utility_ok"),
            new TestCaseData(@"type P = ""a"" | ""b"" | 1
local a: Exclude<P, string> = ""a""
local function f(a: integer): boolean return true end
local b: ReturnType<typeof f> = 1
local c: Values<integer> = 1
local d: ReturnType<integer> = 1
local e: Record<string> = {}
print(a, b, c, d, e)
", new[] { 2001, 2001, 4205, 4205, 4203 }).SetName("utility_errors"),
            // §12.3 linked results
            new TestCaseData(@"type Refusal = { reason: string }
local function move(x: integer): (true) | (false, Refusal)
  if x > 0 then return true end
  return false, { reason = ""far"" }
end
local function fwd(x: integer): (true) | (false, Refusal) return move(x) end
local ok, why = fwd(1)
if not ok then
  local r: Refusal = why
  print(r.reason)
else
  local t: true = ok
  local n: nil = why
end
if why then local f: false = ok end
if ok == false then print(why.reason) end
local function find(n: integer): (true, integer) | (false, string)
  if n > 0 then return true, n end
  return false, ""none""
end
local found, v = find(2)
if found then local i: integer = v else local s: string = v end
local wide: fun(x: integer): (boolean, Refusal?) = move
print(wide)
", System.Array.Empty<int>()).SetName("linked_ok"),
            new TestCaseData(@"type Refusal = { reason: string }
local function move(x: integer): (true) | (false, Refusal)
  if x > 0 then return true, { reason = ""x"" } end
  return false
end
local ok, why = move(1)
print(why.reason)
local function plain(): (boolean, Refusal?) return true end
local strict: fun(): (true) | (false, Refusal) = plain
print(ok, strict)
", new[] { 2010, 2010, 2201, 2001 }).SetName("linked_errors"),
            // §12.5 distinct measures
            new TestCaseData(@"type Ticks = distinct integer
local a: Ticks = 5 as Ticks
local b: Ticks = 9 as Ticks
local c: Ticks = -a
local d: Ticks = math.max(a, b)
local e: Ticks = math.min(a, b, a)
local f: Ticks = math.abs(a)
for t = a, b do local u: Ticks = t end
for t = a, b, 2 do local u: Ticks = t end
local g: Ticks = math.max(a, 3)
local h: Ticks = math.floor(a)
print(c, d, e, f, g, h)
", new[] { 2001, 2001 }).SetName("measure_extras"),
            // §12.5 @deprecated in the file
            // review of v0.8 (PR 11)
            new TestCaseData(@"type Ticks = distinct integer
local a: Ticks = 30 as Ticks
local x: Ticks = a * 0.5
local y: Ticks = a // 0.5
local w: Ticks = a * 2
for t = a, a, 0.5 do local tt: Ticks = t end
for t = a, a, 2 do local tt: Ticks = t end
print(x, y, w)
", new[] { 2103, 2103, 2103 }).SetName("review_units_with_floats"),
            new TestCaseData(@"class Node
  v: integer = 0
  setV(v: integer): self
    self.v = v
    return self
  end
end
class Named extends Node
  name: string = """"
  override setV(v: integer): self
    return super:setV(v)
  end
  again(): self
    local s = super.setV(self, 1)
    return s
  end
end
local n: Named = Named.new():setV(2):again()
print(n.name)
", System.Array.Empty<int>()).SetName("review_self_through_super"),
            new TestCaseData(@"local function f<T>(x: T): T return x! end
local function g<T: { a: integer }?>(x: T): integer return x!.a end
local function h<T: string | integer>(x: T): string | integer return x! end
print(f(1), g({ a = 1 }), h(1))
", System.Array.Empty<int>()).SetName("review_nonnil_of_type_parameter"),
            new TestCaseData(@"class Pool<T>
  items: T[] = {}
end
type Box<T> = { v: T }
class Named
  kids: Pool<self>? = nil
  box: Box<self>? = nil
end
local n: Named = Named.new()
local p: Pool<Named>? = n.kids
local b: Box<Named>? = n.box
print(p, b)
", System.Array.Empty<int>()).SetName("review_self_in_type_arguments"),
            new TestCaseData(@"class Node
  v: integer = 0
  setV(v: integer): self
    self.v = v
    return self
  end
end
interface Chain
  setV(v: integer): self
end
interface Chain2
  setV(v: integer): self
end
local n: Node = Node.new()
local a: { setV: fun(self: any, v: integer): Node } = n
local c: Chain = n
local c2: Chain2 = c
local bad: { setV: fun(self: any, v: integer): string } = n
print(a, c, c2, bad)
", new[] { 2001 }).SetName("review_self_in_structural_types"),
            new TestCaseData(@"class C
  f: F? = nil
end
type F = fun(x: self): integer
print(C.new())
", new[] { 2021 }).SetName("review_self_in_later_alias"),
            new TestCaseData(@"type Refusal = ""busy"" | ""far""
local function move(n: integer): (true) | (false, Refusal)
  if n > 2 then return false, ""far"" end
  return true, nil
end
local function relay(n: integer): (true) | (false, Refusal)
  local ok, why = move(n)
  return ok, why
end
local function swapped(n: integer): (true) | (false, Refusal)
  local ok, why = move(n)
  return why, ok
end
local function tagged(n: integer): (""a"", integer) | (""b"", string)
  if n > 0 then return ""a"", 1 end
  return ""b"", ""x""
end
local k, v = tagged(1)
if k == ""a"" then
  local i: integer = v
else
  local s: string = v
end
print(relay(1), swapped(1))
", new[] { 2010 }).SetName("review_linked_pass_on_and_tags"),
            new TestCaseData(@"local function log(m: string): void print(m) end
local function g(): integer return log(""a"") end
print(g())
", new[] { 2019 }).SetName("review_void_returned_for_a_value"),
            new TestCaseData(@"type F = fun(...: integer): integer
type G = fun(a: string, ...: integer)
local p: Parameters<F> = { 1, 2 }
local q: Parameters<G> = { ""x"" }
print(p, q)
", System.Array.Empty<int>()).SetName("review_parameters_of_varargs"),
            new TestCaseData(@"@deprecated(""use Y"")
type X = { n: integer }
@deprecated(""use J"")
interface I
  n: integer
end
interface K
  @deprecated(""use m"")
  n: integer
  m: integer
end
@deprecated(""use F"")
enum E
  A
end
@deprecated(""use D"")
class C
  @deprecated(""use q"")
  get p(): integer return 1 end
  q: integer = 2
end
local x: X = { n = 1 }
local i: I = { n = 1 }
local k: K = { n = 1, m = 2 }
local e = E.A
local c = C.new()
print(x, i, k.n, e, c[""p""])
", new[] { 3017, 3017, 3017, 3017, 3017, 3017 }).SetName("review_deprecated_in_file"),
            new TestCaseData(@"@deprecated(""use newer"")
local function older() return 1 end
local d = older()
local M = {}
@deprecated
function M.f() return 1 end
local e = M.f()
@deprecated(""use Crate"")
class Box
  @deprecated(""use size"")
  count: integer = 0
  size: integer = 0
  @final
  m() end
end
local bx: Box = Box.new()
bx.count = 2
print(d, e, bx.count, bx.size)
return M
", new[] { 3017, 3017, 3016, 3017, 3017, 3017, 3017 }).SetName("deprecated_here"),
        };

        [Test]
        public void SelfInDeclaredClasses()
        {
            var api = SourceText.FromString("h.d.lluna", "declare class Builder\n  size: integer\n  grow(n: integer): self\n  copyFrom(other: self): void\nend\n" +
                "declare class Big extends Builder\n  extra: string\nend\ndeclare function make(): Big\n");
            var compiler = new LlunaCompiler(new[] { api });
            CompileResult r = compiler.Compile(SourceText.FromString("a.lluna",
                "local b = make()\nlocal c: Big = b:grow(1):grow(2)\nb:copyFrom(c)\nlocal s: string = b:grow(1).extra\nlocal d: integer = b:grow(1)\nprint(c, s, d)"), SourceKind.Lluna);
            Assert.That(compiler.DeclarationDiagnostics.Count, Is.EqualTo(0));
            Assert.That(r.Diagnostics.Items.Select(d => d.Code), Is.EqualTo(new[] { 2001 }));
        }

        [Test]
        public void LocalDeclarationsHideDeprecatedHostOnes()
        {
            var api = SourceText.FromString("d.d.lluna", @"@deprecated(""host one"")
declare class Unit
  @deprecated(""use hp"")
  health: integer
end
@deprecated(""use Spot"")
declare enum Old
  A = 1
end
");
            var compiler = new LlunaCompiler(new[] { api });
            CompileResult r = compiler.Compile(SourceText.FromString("a.lluna", @"class Unit
  health: integer = 1
end
local u: Unit = Unit.new()
print(u.health, Old.A)
"), SourceKind.Lluna);
            Assert.That(r.Diagnostics.Items.Select(d => d.ToString()),
                Is.EqualTo(new[] { "LN3017 [80..83) 'Old' is deprecated: use Spot." }));
        }

        [Test]
        public void DeprecatedDeclarations()
        {
            var api = SourceText.FromString("d.d.lluna", @"@deprecated(""use Map.marker"")
declare function oldMarker(n: integer): integer
declare global Map: { size: integer }
@deprecated(""use Map.marker"")
declare function Map.mark(n: integer): integer
declare function Map.marker(n: integer): integer
@deprecated(""use Spot"")
declare type Place = { x: integer }
declare class Unit
  hp: integer
  @deprecated(""use hp"")
  health: integer
  @deprecated(""use moveTo"")
  go(x: integer): void
  moveTo(x: integer): void
end
declare class Brave extends Unit
end
declare function brave(): Brave
");
            var compiler = new LlunaCompiler(new[] { api });
            Assert.That(compiler.DeclarationDiagnostics.Count, Is.EqualTo(0));
            CompileResult r = compiler.Compile(SourceText.FromString("a.lluna", @"local a = oldMarker(1)
local b = Map.mark(2)
local c = Map.marker(3)
local p: Place = { x = 1 }
local u = brave()
print(a, b, c, p, u.health, u.hp)
u:go(1)
u:moveTo(2)
"), SourceKind.Lluna);
            Assert.That(r.Diagnostics.Items.Select(d => d.ToString()), Is.EqualTo(new[]
            {
                "LN3017 [10..19) 'oldMarker' is deprecated: use Map.marker.",
                "LN3017 [37..41) 'Map.mark' is deprecated: use Map.marker.",
                "LN3017 [78..83) 'Place' is deprecated: use Spot.",
                "LN3017 [134..140) 'Unit.health' is deprecated: use hp.",
                "LN3017 [150..152) 'Unit.go' is deprecated: use moveTo.",
            }));
        }

        [TestCaseSource(nameof(Cases))]
        public void Reports(string source, int[] expected)
        {
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("t.lluna", source), SourceKind.Lluna);
            int[] codes = r.Diagnostics.Items.Where(d => d.Severity != Severity.Info).Select(d => d.Code).ToArray();
            Assert.That(codes, Is.EqualTo(expected), string.Join("\n", r.Diagnostics.Items.Select(d => d.ToString())));
            Assert.That(r.Output == null, Is.EqualTo(r.Diagnostics.HasErrors));
        }

        [Test]
        public void WrittenResultsLint()
        {
            const string src = @"local M = {}
function M.a(x: integer) return x end
function M.b(x: integer): integer return x end
function M:c() end
local function priv() return 1 end
export class Box
  value: integer = 0
  get(): integer return self.value end
  peek() return self.value end
  private hidden() return 1 end
end
print(priv())
return M
";
            CompileResult off = new LlunaCompiler().Compile(SourceText.FromString("t.lluna", src), SourceKind.Lluna);
            Assert.That(off.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
            var options = new LlunaOptions { WrittenResults = true };
            CompileResult on = new LlunaCompiler(System.Array.Empty<SourceText>(), null, options).Compile(SourceText.FromString("t.lluna", src), SourceKind.Lluna);
            Assert.That(on.Diagnostics.Items.Select(d => d.Code + "@" + d.Span.Start), Is.EqualTo(new[] { "5005@" + src.IndexOf("a(x"), "5005@" + src.IndexOf("c()"), "5005@" + src.IndexOf("peek") }));
        }
    }
}
