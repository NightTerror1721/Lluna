using System.Collections.Generic;
using System.Linq;
using Lluna.Diagnostics;
using Lluna.Text;
using NUnit.Framework;

namespace Lluna.Tests.Checking
{
    /// <summary>L10 (plan §12.6 D5–D8, ranges): each case lists the error and warning codes it must report, in source order.</summary>
    public sealed class FourthRoundTests
    {
        public static IEnumerable<TestCaseData> Cases() => new[]
        {
            new TestCaseData(@"local function f(u: { a: { b: integer }? }?): integer?
  return u?.a?.b
end
local function g(u: { a: { b: integer }? }?): integer
  return u?.a?.b
end
local n: integer = f(nil) ?? 0
print(g, n)
", new[] { 2001 }).SetName("optional_chain_adds_nil"),
            new TestCaseData(@"local t: { m: fun(self: any, x: integer): integer }? = nil
local r: integer = t?:m(1)
local k: integer? = t?:m(1)
local function f(s: { list: integer[] }?)
  local e: integer? = s?.list[1]
  local i: integer? = s?.[""list""]
  return e, i
end
print(r, k, f)
", new[] { 2001, 2001 }).SetName("optional_method_and_index"),
            new TestCaseData(@"local function g(a: integer?, e: boolean?)
  local b: string = a ?? ""x""
  local c: integer = a ?? 2
  local d = (a ?? 1) + 1
  local f: boolean = e ?? true
  local h: integer = e ?? 1
  return b, c, d, f, h
end
print(g)
", new[] { 2001, 2001 }).SetName("coalesce_types"),
            new TestCaseData(@"local function flag(): boolean return false end
local function other(): boolean return true end
local x = flag() ?? other()
local y = flag() ?? true
local v: any = 1
local w = v ?? other()
local z = v ?? (v)
print(x, y, w, z)
", new[] { 4108, 4108 }).SetName("coalesce_needs_a_closure"),
            new TestCaseData(@"local inc = (x: integer): integer => x + 1
local bad = (x: integer): string => x + 1
local cb: fun(n: integer): integer = (n) => n * 2
local cb2: fun(n: integer): string = (n) => n * 2
local nested = (x: integer) => (y: integer) => x + y
local r: integer = nested(1)(2)
local m = (x: integer) => { x = x }
local q: { x: integer } = m(1)
print(inc, bad, cb, cb2, r, q)
", new[] { 2001, 2001 }).SetName("short_functions"),
            new TestCaseData(@"local n = 3
local s: string = `n = {n}`
local t: integer = `x`
local u = `a {nil} b {{ 1 }} c {s .. n}`
print(s, t, u)
", new[] { 2001 }).SetName("interpolation_is_a_string"),
            new TestCaseData(@"local p = { x = 1, y = ""a"" }
local { x, y } = p
local a: integer = x
local b: integer = y
local { z } = p
local { x: string } = p
local q: { r: integer? } = {}
local { r } = q
local c: integer = r
print(a, b, z, c)
", new[] { 2001, 2005, 2001, 2001 }).SetName("destructuring"),
            new TestCaseData(@"@record
class V
  x: number
  y: number = 0
  tag: string?
end
local a = V.new({ x = 1 })
local b = V.new({ y = 2 })
local c = V.new({ x = ""s"" })
local d = V.new({ x = 1, w = 2 })
local e = V.new()
local f = V.new { x = 2, tag = ""t"" }
print(a, b, c, d, e, f)
", new[] { 2008, 2001, 2007, 2003 }).SetName("record_fields"),
            new TestCaseData(@"@record
class Opt
  a: integer = 1
  b: string?
end
@record
class More extends Opt
  c: integer
end
local o = Opt.new()
local m = More.new({ c = 1 })
local bad = More.new({ a = 2 })
print(o.a, o.b, m.a, m.c, bad)
", new[] { 2008 }).SetName("record_bases_and_optional_tables"),
            new TestCaseData(@"@record
class P
  x: number
  new() end
end
class Plain
  n: integer = 1
end
@record
class Q extends Plain
end
@record
local function g() end
print(P.new({ x = 1 }), Q, g)
", new[] { 4027, 4028, 3016 }).SetName("record_errors"),
            new TestCaseData(@"local t = { end = 1, while = 2 }
t.do = 3
print(t.end + t.while + t.do)
local s: { end: integer, function: string } = { end = 1, [""function""] = ""f"" }
print(s.end, s.function)
local o = { goto = function(_: any, n: integer): integer return n end }
print(o:goto(2))
local w: string = s.end
", new[] { 2001 }).SetName("reserved_words_as_fields"),
            new TestCaseData(@"type Skill = integer range 0 .. 255
type Pct = number range 0 .. 100
local a: Skill = 0
local b: Skill = 255
local c: Pct = 99.5
local d: Pct = 100
local e: Pct = 100.5
local f: Skill = 256
local i: integer = a
local g: Skill = i
local h: Pct = a
local k: Skill = c
local m: Skill? = nil
local n: Skill | string = -3
local o: (integer range -5 .. -1)[] = { -5, -1, 0 }
print(a, b, c, d, e, f, g, h, k, m, n, o)
", new[] { 2105, 2105, 2103, 2001, 2105 }).SetName("ranges"),
            new TestCaseData(@"type Bad1 = string range 0 .. 4
type Bad2 = integer range 0 .. 4.5
type Bad3 = integer range 9 .. 1
type Bad4 = float range 0 .. 1
type Ok = float range 0.0 .. 1.5
local function f(s: integer range 0 .. 3) return s end
f(4)
f(2)
", new[] { 2022, 2022, 2022, 2022, 2105 }).SetName("range_declarations"),
            new TestCaseData(@"type Digit = integer range 0 .. 9
local function f(x: integer): Digit
  if x is Digit then return x end
  return 0
end
local function g(x: integer | string): string
  if x is Digit then return ""d"" end
  if x is integer then return ""i"" end
  return x
end
local function h(x: Digit | string): string
  if x is Digit then return ""d"" end
  return x
end
local function k(x: integer): Digit
  if not (x is Digit) then return 0 end
  return x
end
print(f, g, h, k)
", System.Array.Empty<int>()).SetName("ranges_narrow_with_is"),
            new TestCaseData(@"local function get(): { a: { b: integer }? }? return nil end
local function key(): string return ""b"" end
local function n(x: integer): integer return x end
local function map(): { [string]: integer }? return nil end
local t: { m: fun(self: any, n: integer): integer }? = nil
print(map()?.[key()], get()?.a?.b, t?:m(n(1)))
local function first(): { m: fun(self: any, n: integer): integer }? return nil end
print(first()?:m(n(2)))
", new[] { 4109, 4109 }).SetName("helper_chains_refuse_calls_after_the_start"),
            new TestCaseData(@"class P
  get v(): integer return 1 end
end
local function f(cfg: { d: { n: integer } }?, flag: boolean | integer | nil, c: { d: { on: boolean } }?, p: P)
  local a = flag ?? cfg!.d.n
  local b = flag ?? (cfg as any).d.n
  local d = flag ?? c!.d.on
  local e = flag ?? p.v
  return a, b, d, e
end
print(f)
", new[] { 4108, 4108 }).SetName("coalesce_reads_early_only_what_is_safe"),
            new TestCaseData(@"local function f(u: { a: integer }?, w: { a: integer? })
  if u?.a == nil then print(u.a) end
  if w?.a == nil then print(w.a) end
end
print(f)
", new[] { 2005 }).SetName("optional_chain_tests_do_not_narrow_the_plain_path"),
            new TestCaseData(@"local function f(a: { b: fun(): integer }?, c: { d: { e: integer }? }?, g: { h: integer?, flag: boolean }?,
                 m: { [string]: integer }?, o: { x: integer, m: fun(self: any): integer? }?, v: { k: integer | string }?)
  if a?.b then a.b() end
  if a?.b ~= nil then a.b() end
  if c?.d?.e then print(c.d.e + 1) end
  if c?.d then print(c.d.e) end
  if g?.h then print(g.h + 1) end
  if g?.flag == false then print(g.h) end
  if m?.[""k""] then print(m.k) end
  if o?:m() then print(o.x) end
  if v?.k is integer then print(v.k + 1) end
  local ok = a?.b and a.b()
  if not a?.b then return ok end
  return a.b()
end
print(f)
", System.Array.Empty<int>()).SetName("optional_chain_tests_narrow_their_links"),
            new TestCaseData(@"local function f(a: { b: fun(): integer }?, g: { h: integer }?, v: { k: integer | string }?)
  if not a?.b then print(a.b) end
  if a?.b then else a.b() end
  if a?.b or g then a.b() end
  if v?.k is integer? then print(v.k) end
  local x = a?.b
  if x then a.b() end
end
print(f)
", new[] { 2201, 2201, 2201, 2201, 2201 }).SetName("optional_chain_links_stay_nil_able_otherwise"),
            new TestCaseData(@"local function f(a: { x: integer, n: { f: fun(): integer }? }?, c: { d: { e: integer }? }?, o: { m: fun(self: any): (integer, integer) }?)
  if a?.x then local z: integer = a?.x print(z) end
  if a?.n?.f then print(a?.n?.f() + 1) end
  if (c?.d) ~= nil then print(c.d.e) end
  if (c?.d) is { e: integer } then print(c.d.e) end
  if (c?.d)?.e then print(c.d.e) end
  if not (c?.d is nil) then print(c.d.e) end
  if not (c?.d is { e: integer }?) then print(c.d.e) end
  if type(c?.d) == ""table"" then print(c.d.e) end
  if type(c?.d) ~= ""nil"" then print(c.d.e) end
  if math.type(c?.d?.e) == ""integer"" then print(c.d.e) end
  if o then local p, q = o?:m() print(p, q) end
end
local function g(c: { d: { e: integer }? }?)
  if type(c?.d) == ""nil"" then print(c.d) end
  if math.type(c?.d?.e) ~= ""integer"" then print(c.d) end
  if c?.d is { e: integer }? then print(c.d) end
end
print(f, g)
", new[] { 2305, 2201, 2201, 2201 }).SetName("optional_chain_links_through_parentheses_is_and_type"),
            new TestCaseData(@"--!nocheck
local function get() return nil end
local flag = false
print(flag ?? get(), flag ?? 1, flag ?? -2, flag ?? not flag)
", new[] { 4108 }).SetName("coalesce_without_types_reads_early_only_names_and_literals"),
            new TestCaseData(@"local function f(flag: boolean?, g: fun(): boolean)
  --@lluna-ignore LN4108
  return flag ?? g()
end
print(f)
", new[] { 3, 4108 }).SetName("coalesce_errors_cannot_be_suppressed"),
        };

        [TestCaseSource(nameof(Cases))]
        public void Reports(string source, int[] expected)
        {
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("t.lluna", source), SourceKind.Lluna);
            int[] codes = r.Diagnostics.Items.Where(d => d.Severity != Severity.Info).Select(d => d.Code).ToArray();
            Assert.That(codes, Is.EqualTo(expected), string.Join("\n", r.Diagnostics.Items.Select(d => d.ToString())));
            Assert.That(r.Output == null, Is.EqualTo(r.Diagnostics.HasErrors));
        }

        [TestCase("local a = b ?? 1", 1012)]
        [TestCase("local f = (x) => x", 1012)]
        [TestCase("local s = `a`", 1001)]
        [TestCase("local t = {} print(t.end)", 1010)]
        [TestCase("local { x } = {}", 1010)]
        [TestCase("local a = b?.c", 1012)]
        [TestCase("local t = { end = 1 }", 1012)]
        public void LuaFilesKeepLuaSyntax(string source, int code)
        {
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("t.lua", source), SourceKind.Lua);
            Assert.That(r.Diagnostics.Items.Select(d => d.Code).First(), Is.EqualTo(code));
        }

        [TestCase("local range = 1\nrange = range + 1\nprint(range)")]
        [TestCase("local t = { range = 2 }\nprint(t.range)")]
        [TestCase("local function f(range: integer): integer return range end\nprint(f(1))")]
        [TestCase("type R = { range: integer }\nlocal r: R = { range = 1 }\nprint(r.range)")]
        [TestCase("local x: integer = 1\nrange = 2\nprint(x, range)")]
        [TestCase("local record = 1\nlocal t = { x = 1 }\nlocal a = t ? 1 : 2", 1012)]
        public void ContextualWordsStayNames(string source, int code = 0)
        {
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("t.lluna", "--!nonstrict\n" + source), SourceKind.Lluna);
            Assert.That(r.Diagnostics.Items.Select(d => d.Code), code == 0 ? (NUnit.Framework.Constraints.IResolveConstraint)Is.Empty : Does.Contain(code));
        }

        [TestCase("local n: integer = \"x\"\nprint(n)", true)]
        [TestCase("local t: { a: integer } = { a = 1 }\nprint(t.b)", true)]
        [TestCase("class B extends Nope\nend\nprint(B)", false)] // the base is code
        [TestCase("class B implements Nope\nend\nenum Color\n  Red\nend\nprint(B, Color.Blue)", true)]
        [TestCase("local n: integer = \"x\"\nprint(n", false)] // syntax error
        [TestCase("local n: integer = \"x\"\ngoto nowhere", false)] // a Lua compile error
        [TestCase("local n: integer = \"x\"\nlocal k <const> = 1\nk = 2", false)]
        [TestCase("local function f(): boolean? return nil end\nlocal v = f() ?? print()\nprint(v)", false)] // LN4108
        [TestCase("class Box<T>\n  v: T? = nil\nend\nlocal v: any = 1\nlocal n: integer = \"x\"\nprint(v is Box<integer>, n)", false)] // LN4017
        [TestCase("local t = setmetatable({}, { __gc = function() end })\nlocal n: integer = \"x\"\nprint(t, n)", false, "__gc")] // LN4008
        public void TypeErrorsKeepTheOutputOnlyWhenTheyAreErased(string source, bool kept, string? forbidden = null)
        {
            var options = new LlunaOptions { EmitWithTypeErrors = true };
            if (forbidden != null) options.ForbiddenMetamethods.Add(forbidden);
            CompileResult r = new LlunaCompiler(System.Array.Empty<SourceText>(), null, options).Compile(SourceText.FromString("t.lluna", source), SourceKind.Lluna);
            string all = string.Join("\n", r.Diagnostics.Items.Select(d => d.ToString()));
            Assert.That(r.Diagnostics.HasErrors, Is.True, all);
            Assert.That(r.Output != null, Is.EqualTo(kept), all);
            CompileResult plain = new LlunaCompiler().Compile(SourceText.FromString("t.lluna", source), SourceKind.Lluna);
            Assert.That(plain.Output, Is.Null);
            Assert.That(plain.CacheKey, Is.Not.EqualTo(r.CacheKey));
        }

        [Test]
        public void ReservedFieldNamesStayOnTheLineOfTheDot()
        {
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("t.lluna", "local t = { x = 1 }\nif true then\n  print(t.\nend\n"), SourceKind.Lluna);
            Diagnostic first = r.Diagnostics.Items.First();
            Assert.That((first.Code, first.Span.Start), Is.EqualTo((1010, 44)));
        }

        [Test]
        public void ChainsWithCallsUseHelpers()
        {
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("t.lluna", @"local function get(): { a: { b: integer }? }? return nil end
print(get()?.a?.b)
local t: { a: { b: integer }? }? = nil
print(t?.a?.b)
"), SourceKind.Lluna);
            Assert.That(r.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
            string lua = System.Text.Encoding.UTF8.GetString(r.Output!);
            Assert.That(lua, Does.Contain("print((__lluna_get(__lluna_get(get(), \"a\"), \"b\")))"));
            Assert.That(lua, Does.Contain("print((t and t.a and t.a.b))"));
        }

        [Test]
        public void CoalesceKeepsTheRightSideLateUnlessItIsSafe()
        {
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("t.lluna", @"local function f(cfg: { d: { n: integer } }?, flag: boolean | integer | nil, sure: { d: { n: integer } })
  local a = flag ?? cfg!.d.n
  local b = flag ?? sure.d.n
  local c = flag ?? cfg?.d
  return a, b, c
end
print(f)
"), SourceKind.Lluna);
            Assert.That(r.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
            string lua = System.Text.Encoding.UTF8.GetString(r.Output!);
            Assert.That(lua, Does.Contain("local a = ((flag ) == nil and cfg .d.n or (flag))"));
            Assert.That(lua, Does.Contain("local b = __lluna_coalesce(flag , sure.d.n)"));
            Assert.That(lua, Does.Contain("local c = __lluna_coalesce(flag , (cfg and cfg.d))"));
        }

        [Test]
        public void RangeCastsAndTestsAreCheckedWhenNotSure()
        {
            const string src = @"type D = integer range 0 .. 9
local function f(v: integer[], i: integer, k: D[]): (boolean, D, boolean)
  return v is D[], i as D, k is integer[]
end
print(f)
";
            var options = new LlunaOptions { CheckedMode = true };
            CompileResult r = new LlunaCompiler(System.Array.Empty<SourceText>(), null, options).Compile(SourceText.FromString("t.lluna", src), SourceKind.Lluna);
            Assert.That(r.Diagnostics.Items.Where(d => d.Severity != Severity.Info).Select(d => d.ToString()), Is.Empty);
            string lua = System.Text.Encoding.UTF8.GetString(r.Output!);
            Assert.That(lua, Does.Contain("return __lluna_is1(v), __lluna_as1(i), __lluna_is2(k)"));
            Assert.That(lua, Does.Contain("__lluna_inrange(e, 0, 9, \"integer\")"));
        }

        [Test]
        public void RangesAreCheckedAtRunTimeInCheckedModeOnly()
        {
            const string src = @"type Skill = integer range 0 .. 255
local function f(s: Skill): Skill return s end
local function g(v: any): Skill return v as Skill end
print(f, g)
";
            CompileResult normal = new LlunaCompiler().Compile(SourceText.FromString("t.lluna", src), SourceKind.Lluna);
            Assert.That(System.Text.Encoding.UTF8.GetString(normal.Output!), Does.Not.Contain("__lluna_bounds").And.Not.Contain("__lluna_inrange"));
            var options = new LlunaOptions { CheckedMode = true };
            CompileResult r = new LlunaCompiler(System.Array.Empty<SourceText>(), null, options).Compile(SourceText.FromString("t.lluna", src), SourceKind.Lluna);
            string lua = System.Text.Encoding.UTF8.GetString(r.Output!);
            Assert.That(lua, Does.Contain("__lluna_arg(s, \"i\", 1, \"f\", \"Skill\") __lluna_bounds(s, 0, 255, 1, \"f\", \"Skill\");"));
            Assert.That(lua, Does.Contain("if __lluna_inrange(v, 0, 255, \"integer\") then return v end"));
            Assert.That(lua.Split('\n').Length, Is.EqualTo(src.Split('\n').Length));
        }

        [Test]
        public void RangesAreWrittenToDeclarations()
        {
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("m.lluna", @"export type Skill = integer range 0 .. 255
local M = {}
function M.level(s: Skill, t: (number range -1.5 .. 2)?): Skill return s end
return M
"), SourceKind.Lluna);
            Assert.That(r.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
            string d = LlunaCompiler.WriteDeclarations(r)!;
            Assert.That(d, Does.Contain("type Skill = integer range 0 .. 255"));
            Assert.That(d, Does.Contain("declare function level(s: Skill, t: (number range -1.5 .. 2)?): Skill"));
        }
    }
}
