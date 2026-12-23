using System.Collections.Generic;
using System.Linq;
using Lluna.Diagnostics;
using Lluna.Text;
using NUnit.Framework;

namespace Lluna.Tests.Checking
{
    /// <summary>L9 (plan §12.4–§12.6): each case lists the error and warning codes it must report, in source order.</summary>
    public sealed class ThirdRoundTests
    {
        public static IEnumerable<TestCaseData> Cases() => new[]
        {
            new TestCaseData(@"local out: string[] = {}
for i = 1, 5 do
  if i % 2 == 0 then continue end
  local x = i * 10
  out[#out + 1] = tostring(x)
end
local k = 0
while k < 4 do
  k = k + 1
  if k == 2 then continue end
  out[#out + 1] = ""w"" .. k
end
local r = 0
repeat
  r = r + 1
  if r == 1 then continue end
  local y = r
  out[#out + 1] = ""r"" .. y
until r >= 3
for _, v in ipairs({1, 2, 3}) do
  for j = 1, 2 do
    if j == 1 then continue end
    out[#out + 1] = v .. "":"" .. j
  end
  if v == 2 then continue end
  local function f(): integer
    for q = 1, 2 do
      if q == 1 then continue end
      return q
    end
    return 0
  end
  out[#out + 1] = ""f"" .. f()
end
local continue = 3
continue = continue + 1
print(continue)
print(table.concat(out, "" ""))
", System.Array.Empty<int>()).SetName("continue_ok"),
            new TestCaseData(@"continue
local function f()
  for i = 1, 2 do
    local g = function() continue end
  end
end
local n = 0
repeat
  local done = n > 3
  n = n + 1
  if n == 2 then continue end
until done
repeat
  local ok = true
until ok
", new[] { 1030, 1030, 1031 }).SetName("continue_errors"),
            new TestCaseData(@"local n = 1
n += 2
n *= 3
n -= 1
n //= 2
n %= 3
local f = 2.0
f /= 4
f ^= 2
local s = ""a""
s ..= ""b"" .. 1
s ..= n
local t = { x = 1, list = { 10, 20 } }
t.x += 5
t.list[2] += 1
local calls = 0
local function get(): { x: integer }
  calls += 1
  return t
end
get().x += 100
local function idx(): integer
  calls += 1
  return 1
end
t.list[idx()] -= 3
print(n, f, s, t.x, t.list[1], t.list[2], calls)
", System.Array.Empty<int>()).SetName("compound_ok"),
            new TestCaseData(@"local n: integer = 1
n += 0.5
local s: string = ""x""
s += 1
local m: integer? = nil
m += 1
local b = true
b ..= ""x""
local t: { readonly x: integer } = { x = 1 }
t.x += 1
local u = { y = 1 }
u.z += 1
if m then m += 1 end
local function f(): integer return 1 end
", new[] { 2103, 2009, 2009, 2009, 2006 }).SetName("compound_errors"),
            new TestCaseData(@"local t: {x: integer}? = nil
t.x += 1
undefinedThing += 1
", new[] { 2201, 3001 }).SetName("compound_nil_target"),
            new TestCaseData(@"local function greet(name: string, times: integer = 2, sep = "", ""): string
  local parts: string[] = {}
  for i = 1, times do parts[#parts + 1] = name end
  return table.concat(parts, sep)
end
print(greet(""a""), greet(""b"", 3), greet(""c"", nil, ""-""))
local function span(a: integer, b = a + 1): integer
  return b - a
end
print(span(1), span(1, 5))
class Counter
  count: integer
  new(start: integer = 10)
    self.count = start
  end
  bump(by: integer = 1): integer
    self.count += by
    return self.count
  end
end
local c = Counter.new()
print(c:bump(), c:bump(5))
local f = function(x: boolean = false) return x end
print(f(), f(true))
", System.Array.Empty<int>()).SetName("defaults_ok"),
            new TestCaseData(@"local function a(n: integer = ""x"") end
local function d(n: integer = 1): integer
  return n
end
d(nil)
d()
d(""s"")
local g: fun(x?: integer): integer = d
", new[] { 2001, 2002 }).SetName("defaults_types"),
            new TestCaseData(@"interface I
  f(self, x: integer = 1): integer
end
local function g(x?: integer = 1) return x end
local function h(x: integer = 1 +
  2) return x end
print(g(), h())
local fn: fun(n: integer = 2): integer = function(n: integer) return n end
class Z
  abstract k(n: integer = 3): integer
end
", new[] { 1033, 1034, 1032, 1033, 1033 }).SetName("defaults_syntax"),
            new TestCaseData(@"enum Phase
  Grow = 1
  Rest = 2
  Fight = 3
end
class Unit
  hp: integer
  new(hp: integer) self.hp = hp end
end
class Building
  size: integer
  new(size: integer) self.size = size end
end
local function describe(p: Phase): string
  match p
  when Phase.Grow, Phase.Rest then
    return ""calm""
  when Phase.Fight then
    return ""war""
  end
end
local function what(x: Unit | Building | string): string
  match x
    when is Unit then return ""unit "" .. x.hp
    when is Building then return ""building "" .. x.size
    when is string then return ""text "" .. x
  end
end
local function pick(n: integer): string
  local r: string
  match n % 3
    when 0 then r = ""zero""
    when 1 then r = ""one""
    else r = ""other""
  end
  return r
end
local function flag(b: boolean?): string
  match b when true then return ""yes"" when false then return ""no"" when nil then return ""unset"" end
end
local match = function(x: integer) return x end
print(match(5))
print(describe(Phase.Grow), describe(Phase.Fight), what(Unit.new(3)), what(Building.new(9)), what(""t""))
print(pick(3), pick(4), pick(5), flag(true), flag(false), flag(nil))
", System.Array.Empty<int>()).SetName("match_ok"),
            new TestCaseData(@"type Shape = { kind: ""circle"", radius: number } | { kind: ""square"", side: number }
local function area(s: Shape): number
  match s.kind
    when ""circle"" then return s.radius * s.radius * 3
    when ""square"" then return s.side * s.side
  end
end
local function h(t: { v: integer | string }): string
  match t.v
    when is integer, is string then return ""x""
  end
end
print(area({ kind = ""square"", side = 2 }), area({ kind = ""circle"", radius = 1 }), h({ v = 1 }))
", System.Array.Empty<int>()).SetName("match_fields"),
            new TestCaseData(@"enum Phase
  Grow = 1
  Rest = 2
  Fight = 3
end
local function a(p: Phase): string
  match p
    when Phase.Grow then return ""g""
    when Phase.Rest then return ""r""
  end
  return ""?""
end
local function b(x: integer | string): string
  match x
    when is integer then return ""i""
  end
  return ""?""
end
local function c(x: integer | string): string
  match x
    when is integer then return ""i""
    else return ""s""
  end
end
local function d(x: any): string
  match x
    when 1 then return ""one""
  end
  return ""?""
end
local function e(p: Phase): string
  match p
    when Phase.Grow, Phase.Rest, Phase.Fight then return ""x""
  end
end
print(a(Phase.Grow), b(1), c(1), d(1), e(Phase.Grow))
", new[] { 4107, 4107 }).SetName("match_exhaustive"),
            new TestCaseData(@"class Unit
  hp: integer
  new(hp: integer) self.hp = hp end
end
type Point = { x: number, y: number, label?: string }
type Circle = { kind: ""circle"", r: number }
type Square = { kind: ""square"", side: number }
type Shape = Circle | Square
type Tree = { value: integer, children: Tree[] }
interface Named
  name: string
  greet(self): string
end
local function check(v: any): string
  local out: string[] = {}
  if v is Point then out[#out + 1] = ""point"" end
  if v is integer[] then out[#out + 1] = ""ints"" end
  if v is { [string]: boolean } then out[#out + 1] = ""flags"" end
  if v is [string, integer] then out[#out + 1] = ""pair"" end
  if v is Unit[] then out[#out + 1] = ""units"" end
  if v is Tree then out[#out + 1] = ""tree"" end
  if v is Named then out[#out + 1] = ""named"" end
  if v is { owner: Unit } then out[#out + 1] = ""owned"" end
  return table.concat(out, "","")
end
local function area(s: Shape): number
  if s is Circle then return s.r * s.r * 3 end
  return s.side * s.side
end
print(check({ x = 1, y = 2 }), check({ x = 1, y = 2, label = 3 }), check({ 1, 2, 3 }), check({ a = true }))
print(check({ ""a"", 1 }), check({ Unit.new(1) }), check({ value = 1, children = { { value = 2, children = {} } } }))
print(check({ name = ""n"", greet = function() return """" end }), check({ owner = Unit.new(2) }), check(5))
print(area({ kind = ""circle"", r = 1 }), area({ kind = ""square"", side = 2 }))
", System.Array.Empty<int>()).SetName("is_tables"),
            new TestCaseData(@"class A
  n: integer = 1
  get() return self.n end
  name() return ""a"" end
  twice() return self:get() * 2 end
  none() end
end
local a = A.new()
local s: string = a:get()
local k: integer = a:twice()
local t: integer = a:name()
local v = a:none()
print(s, k, t, v)
", new[] { 2001, 2001, 2019 }).SetName("class_inference"),
            new TestCaseData(@"class C
  step: integer = 2
  n: integer = 0
  bump(by: integer = self.step): integer
    self.n += by
    return self.n
  end
end
local function j(sep: string? = nil, k = 1): string
  local n: integer = k
  local s: string = sep
  return s .. n
end
print(C.new():bump(), j())
", new[] { 2001 }).SetName("defaults_self_and_nil"),
            new TestCaseData(@"local function f(n: integer): string
  local out = """"
  for i = 1, n do
    match i % 3
      when 0 then continue
      when 1 then out ..= ""a""
      else
        if i > 4 then break end
        out ..= ""b""
    end
  end
  return out
end
print(f(6))
", System.Array.Empty<int>()).SetName("match_in_loops"),
        };

        [TestCaseSource(nameof(Cases))]
        public void Reports(string source, int[] expected)
        {
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("t.lluna", source), SourceKind.Lluna);
            int[] codes = r.Diagnostics.Items.Where(d => d.Severity != Severity.Info).Select(d => d.Code).ToArray();
            Assert.That(codes, Is.EqualTo(expected), string.Join("\n", r.Diagnostics.Items.Select(d => d.ToString())));
            Assert.That(r.Output == null, Is.EqualTo(r.Diagnostics.HasErrors));
        }

        [TestCase("continue", SourceKind.Lua, 1014)]
        [TestCase("local a = 1\na += 1", SourceKind.Lua, 1014)]
        [TestCase("local function f(a = 1) return a end", SourceKind.Lua, 1010)]
        public void LuaFilesKeepLuaSyntax(string source, SourceKind kind, int code)
        {
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("t.lua", source), kind);
            Assert.That(r.Diagnostics.Items.Select(d => d.Code).First(), Is.EqualTo(code));
        }

        [TestCase("local continue = 1\ncontinue = continue + 1\nprint(continue)")]
        [TestCase("local t = { continue = 1 }\nprint(t.continue)")]
        [TestCase("local match = 1\nmatch = match + 1\nprint(match)")]
        [TestCase("local match = { when = 1 }\nprint(match.when)")]
        [TestCase("local function match(x: integer) return x end\nprint(match(2))")]
        public void ContextualWordsStayNames(string source)
        {
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("t.lluna", source), SourceKind.Lluna);
            Assert.That(r.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
        }

        private const string Host = @"@typetest
declare function classOf(x: any): string?
declare class Entity
  id: integer
end
declare class Unit extends Entity
  hp: integer
end
declare class Warrior extends Unit
end
declare class Building extends Entity
end
declare function spawn(): Entity
";

        [Test]
        public void HostClassesAreTestedThroughTheTypeTest()
        {
            var compiler = new LlunaCompiler(new[] { SourceText.FromString("api.d.lluna", Host) });
            Assert.That(compiler.DeclarationDiagnostics.Count, Is.EqualTo(0));
            CompileResult r = compiler.Compile(SourceText.FromString("a.lluna", @"local e = spawn()
if e is Unit then print(e.hp) end
if e is Building then print(""b"") end
"), SourceKind.Lluna);
            Assert.That(r.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
            string lua = System.Text.Encoding.UTF8.GetString(r.Output!);
            Assert.That(lua, Does.Contain("__lluna_tags1[__lluna_classOf(e)] == true"));
            Assert.That(lua, Does.Contain("__lluna_tags1 = { Unit = true, Warrior = true }"));
            Assert.That(lua, Does.Contain("(__lluna_classOf(e) == \"Building\")"));
        }

        [Test]
        public void HostClassesNeedATypeTest()
        {
            var compiler = new LlunaCompiler(new[] { SourceText.FromString("api.d.lluna", "declare class Unit\n  hp: integer\nend\ndeclare function spawn(): any\n") });
            CompileResult r = compiler.Compile(SourceText.FromString("a.lluna", "local e = spawn()\nprint(e is Unit)\n"), SourceKind.Lluna);
            Assert.That(r.Diagnostics.Items.Select(d => d.Code), Is.EqualTo(new[] { 4017 }));
        }

        [Test]
        public void OnlyOneTypeTest()
        {
            var compiler = new LlunaCompiler(new[]
            {
                SourceText.FromString("api.d.lluna", Host),
                SourceText.FromString("two.d.lluna", "@typetest\ndeclare function kindOf(x: any): string\n"),
            });
            Assert.That(compiler.DeclarationDiagnostics.Items.Select(d => d.Code), Is.EqualTo(new[] { 3018 }));
        }

        [Test]
        public void TypeTestOnlyOnHostFunctions()
        {
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("t.lluna", "@typetest\nlocal function f(x: any): string return \"\" end\nprint(f(1))\n"), SourceKind.Lluna);
            Assert.That(r.Diagnostics.Items.Select(d => d.Code), Is.EqualTo(new[] { 3016 }));
        }

        [Test]
        public void CastsThatNarrowAreTestedInCheckedModeOnly()
        {
            const string src = @"class Unit
  hp: integer = 1
end
local function f(v: any): Unit return v as Unit end
local function g(u: Unit): Unit return u as Unit end
local function h(v: integer | string): integer return v as integer end
local function k(v: any): Unit[] return v as Unit[] end
print(f, g, h, k)
";
            CompileResult normal = new LlunaCompiler().Compile(SourceText.FromString("t.lluna", src), SourceKind.Lluna);
            Assert.That(System.Text.Encoding.UTF8.GetString(normal.Output!), Does.Not.Contain("__lluna_as"));
            var options = new LlunaOptions { CheckedMode = true };
            CompileResult r = new LlunaCompiler(System.Array.Empty<SourceText>(), null, options).Compile(SourceText.FromString("t.lluna", src), SourceKind.Lluna);
            string lua = System.Text.Encoding.UTF8.GetString(r.Output!);
            Assert.That(lua, Does.Contain("return __lluna_as1(v, Unit) end"));
            Assert.That(lua, Does.Contain("return u         end"));
            Assert.That(lua, Does.Contain("return __lluna_as2(v, Unit) end"));
            Assert.That(lua, Does.Contain("return __lluna_as3(v, Unit) end"));
            Assert.That(lua.Split('\n').Length, Is.EqualTo(src.Split('\n').Length));
        }
    }
}
