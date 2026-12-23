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
