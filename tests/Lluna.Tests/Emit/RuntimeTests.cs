using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Lluna.Modules;
using Lluna.Text;
using NUnit.Framework;

namespace Lluna.Tests.Emit
{
    /// <summary>
    /// Runs the generated Lua in a real Lua 5.5 interpreter (the path in <c>LLUNA_LUA</c>); ignored when it is not set.
    /// CI builds Lua 5.5.1 on Linux and sets it.
    /// </summary>
    public sealed class RuntimeTests
    {
        private static string? Interpreter()
        {
            string? lua = Environment.GetEnvironmentVariable("LLUNA_LUA");
            if (string.IsNullOrEmpty(lua) || !File.Exists(lua)) Assert.Ignore("LLUNA_LUA does not point to a Lua 5.5 interpreter.");
            return lua;
        }

        private static string Run(byte[] source, string name = "t.lluna", LlunaOptions? options = null)
        {
            string lua = Interpreter()!;
            CompileResult r = new LlunaCompiler(Array.Empty<SourceText>(), null, options).Compile(new SourceText(name, source), SourceKind.Lluna);
            Assert.That(r.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
            return Exec(lua, r.Output!);
        }

        private static string Exec(string lua, byte[] output)
        {
            string file = Path.Combine(Path.GetTempPath(), "lluna-" + Guid.NewGuid().ToString("N") + ".lua");
            File.WriteAllBytes(file, output);
            try
            {
                var start = new ProcessStartInfo(lua, "\"" + file + "\"")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                using Process p = Process.Start(start)!;
                string stdout = p.StandardOutput.ReadToEnd();
                string stderr = p.StandardError.ReadToEnd();
                p.WaitForExit();
                Assert.That(p.ExitCode, Is.EqualTo(0), stderr);
                return stdout.Replace("\r\n", "\n");
            }
            finally
            {
                File.Delete(file);
            }
        }

        private static string Run(string source) => Run(Encoding.UTF8.GetBytes(source));

        [Test]
        public void CheckedModeChecksParametersAndNonNil()
        {
            const string src = @"local function area(w: integer, h: integer?, tag: string | number): integer
  return w * (h or 1)
end
class Box
  n: integer = 0
  new(n: integer)
    self.n = n
  end
  add(k: integer): integer
    return self.n + k
  end
end
local function first(t: integer[]?): integer
  return t![1]
end
local function fails(f: any, ...: any): string
  local ok, e = pcall(f, ...)
  return (string.gsub(tostring(e), '^[^ ]*:%d+: ', ''))
end
print(area(2, nil, 'a'), Box.new(3):add(1), first({ 5 }))
print(fails(area, 'x'))
print(fails(area, 1, 2.5, 'n'))
print(fails(Box.new, 'x'))
print(fails(Box.new(1).add, Box.new(1), true))
print(fails(first, nil))
";
            var options = new LlunaOptions { CheckedMode = true };
            Assert.That(Run(Encoding.UTF8.GetBytes(src), "t.lluna", options), Is.EqualTo(
                "2\t4\t5\n" +
                "bad argument #1 to 'area' (integer expected, got string)\n" +
                "bad argument #2 to 'area' (integer? expected, got number)\n" +
                "bad argument #1 to 'Box.new' (integer expected, got string)\n" +
                "bad argument #1 to 'Box:add' (integer expected, got boolean)\n" +
                "non-nil assertion failed\n"));
        }

        [Test]
        public void CheckedCastsRaiseWhenTheValueDoesNotFit()
        {
            const string src = @"class Unit
  hp: integer = 1
end
type Pt = { x: number, y: number }
local function f(v: any): Unit return v as Unit end
local function g(v: unknown): Pt return v as Pt end
local function h(v: integer | string): integer return v as integer end
local function fails(fn: any, ...: any): string
  local ok, e = pcall(fn, ...)
  return (string.gsub(tostring(e), '^[^ ]*:%d+: ', ''))
end
print(f(Unit.new()).hp, g({ x = 1, y = 2 }).y, h(3))
print(fails(f, {}))
print(fails(g, { x = 1 }))
print(fails(h, 's'))
";
            var options = new LlunaOptions { CheckedMode = true };
            Assert.That(Run(Encoding.UTF8.GetBytes(src), "t.lluna", options), Is.EqualTo(
                "1\t2\t3\n" +
                "cast to 'Unit' failed (got table)\n" +
                "cast to 'Pt' failed (got table)\n" +
                "cast to 'integer' failed (got string)\n"));
            Assert.That(Run(src).Split('\n')[3], Is.EqualTo("s")); // normal builds erase the casts: h returns its argument
        }

        [Test]
        public void ReviewedIsAndMatchRun()
        {
            Assert.That(Run(@"type A = { b: B?, n: integer }
type B = { a: A?, s: string }
type X = { kind: ""a"", x: integer }
type Y = { kind: ""a"", y: string }
local function f(z: any): boolean return z is B end
local function g(v: X | Y): string
  if v is X then return ""x"" end
  return ""y""
end
local function h(n: integer): string
  match n
    when 1 +
      1 then return ""two""
    when 3, 4,
      5 then return ""345""
    else return ""other""
  end
end
print(f({ s = ""x"", a = { n = 1 } }), f({ s = ""x"", a = { n = ""no"" } }), g({ kind = ""a"", y = ""s"" }))
print(h(2), h(5), h(9), debug.getinfo(1, ""l"").currentline)
"), Is.EqualTo("true\tfalse\ty\ntwo\t345\tother\t20\n")); // line 20: the cases written over two lines keep them
        }

        private static string Exec(string lua, string arguments, string directory)
        {
            var start = new ProcessStartInfo(lua, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = directory,
            };
            using Process p = Process.Start(start)!;
            string stdout = p.StandardOutput.ReadToEnd();
            string stderr = p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.That(p.ExitCode, Is.EqualTo(0), stderr);
            return stdout.Replace("\r\n", "\n");
        }

        [Test]
        public void ModulesRequireEachOther()
        {
            string lua = Interpreter()!;
            string dir = Path.Combine(Path.GetTempPath(), "lluna-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(dir, "lib"));
            try
            {
                File.WriteAllText(Path.Combine(dir, "lib", "squads.lluna"), @"export class Squad
  size: integer = 0
  grow(n: integer)
    self.size = self.size + n
  end
  __tostring(): string
    return ""squad "" .. self.size
  end
end
export enum Stance
  Hold, Guard
end
return { Squad = Squad, Stance = Stance }
");
                File.WriteAllText(Path.Combine(dir, "main.lluna"), @"local squads = require(""lib.squads"")
class Elite extends squads.Squad
  override grow(n: integer)
    super.grow(self, n * 2)
  end
end
local e = Elite.new()
e:grow(2)
local s: squads.Squad = e
print(tostring(s), e is squads.Squad, squads.Stance.Guard, squads.Stance:name(squads.Stance.Hold))
");
                var compiler = new LlunaCompiler(Array.Empty<SourceText>(), new DirectorySourceResolver(dir));
                foreach (string name in new[] { "lib/squads", "main" })
                {
                    string path = Path.Combine(dir, name + ".lluna");
                    CompileResult r = compiler.Compile(new SourceText(path, File.ReadAllBytes(path)), SourceKind.Lluna);
                    Assert.That(r.Diagnostics.Items.Select(d => d.ToString()), Is.Empty, name);
                    File.WriteAllBytes(Path.Combine(dir, name + ".lua"), r.Output!);
                }
                Assert.That(Exec(lua, "main.lua", dir), Is.EqualTo("squad 4\ttrue\t2\tHold\n"));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Test]
        public void ClassesEnumsAndIsRun()
        {
            // defaults lowered (enum, cast), ';' before a '(' statement, enum literal + method, negative enum keys,
            // super:m "x" / super:m {...}, inherited constructor, assertNever as a value
            Assert.That(Run(@"enum Mode
  Attack = ""attack"", Defend = ""defend""
end
enum Sign: integer
  Neg = -1, Pos = 1
end
class Base
  tag: string = Mode.Attack
  hp: integer
  new(hp: integer)
    self.hp = hp
  end
  hello(s: string): string
    return self.tag .. "":"" .. s
  end
  list(t: integer[]): integer
    return #t
  end
end
class Unit extends Base
  rank: integer = (Sign.Pos as integer) + 1
  new(hp: integer)
    super.new(hp * 2)
  end
  override hello(s: string): string
    return super:hello ""x"" .. ""/"" .. s .. ""/"" .. super:list { 1, 2, 3 }
  end
end
class Plain extends Unit
end
(print)(""after"")
local u = Unit.new(5)
print(u.hp, u.rank, u.tag, u:hello(""y""))
local p = Plain.new(1)
print(p.hp, p.rank, p is Unit, p is Base, u is Plain)
print(Mode.Attack:upper(), Sign:name(Sign.Neg), Sign:name(Sign.Pos))
local function pick(m: Mode): string
  if m == Mode.Attack then return ""a"" elseif m == Mode.Defend then return ""d"" end
  return assertNever(m)
end
print(pick(Mode.Defend))
"), Is.EqualTo("after\n10\t2\tattack\tattack:x/y/3\n2\t2\ttrue\ttrue\tfalse\nATTACK\tNeg\tPos\nd\n"));
        }

        [Test]
        public void ConstructorsRunOnceThroughTheChain()
        {
            Assert.That(Run(@"class A
  log: string[] = {}
  new()
    self.log[#self.log + 1] = ""A""
  end
end
class B extends A
  n: integer = 2
  new(n: integer)
    super.new()
    self.log[#self.log + 1] = ""B"" .. self.n
    self.n = n
  end
end
class C extends B
end
local c = C.new(7)
print(table.concat(c.log, "",""), c.n, #A.new().log, C.new(1) is B)
"), Is.EqualTo("A,B2\t7\t1\ttrue\n"));
        }

        [Test]
        public void ByteOrderMarkKeepsThePreludeValid()
        {
            byte[] src = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("class A\n  n: integer = 1\nend\nprint(A.new().n, A.new() is A)\n")).ToArray();
            Assert.That(Run(src), Is.EqualTo("1\ttrue\n"));
        }

        [Test]
        public void CheckedRangesRaiseOutsideTheirBounds()
        {
            const string src = @"type Skill = integer range 0 .. 255
type Temp = number range -40 .. 50.5
local function f(s: Skill, t: Temp?): integer return s end
local function g(v: any): Skill return v as Skill end
local function fails(fn: any, ...: any): string
  local ok, e = pcall(fn, ...)
  return (string.gsub(tostring(e), '^[^ ]*:%d+: ', ''))
end
print(f(0, nil), f(255, -40), g(7))
print(fails(f, 256))
print(fails(f, 1, 60))
print(fails(f, 1.5))
print(fails(g, -1))
";
            var options = new LlunaOptions { CheckedMode = true };
            Assert.That(Run(Encoding.UTF8.GetBytes(src), "t.lluna", options), Is.EqualTo(
                "0\t255\t7\n" +
                "bad argument #1 to 'f' (Skill expected, got 256)\n" +
                "bad argument #2 to 'f' ((number range -40 .. 50.5)? expected, got 60)\n" +
                "bad argument #1 to 'f' (Skill expected, got number)\n" +
                "cast to 'Skill' failed (got number)\n"));
        }

        [Test]
        public void SugarHelpersEvaluateOnce()
        {
            Assert.That(Run(@"local calls = 0
local function get(): { a: { b: integer, m: fun(self: any, n: integer): integer, end: integer }? }?
  calls += 1
  return { a = { b = 2, m = function(self, n) return self.b + n end, end = 5 } }
end
local function none(): { a: { b: integer }? }? calls += 1 return nil end
print(get()?.a?.b, get()?.a?:m(1), none()?.a?.b, calls)
local function flag(): boolean? calls += 1 return false end
local v = flag() ?? true
print(v, calls)
local function pt(): { x: integer, y: integer } calls += 1 return { x = 1, y = 2 } end
local { x, y } = pt()
print(x, y, calls)
local o = { [""end""] = function(self: any, n: integer): integer return n * 2 end }
local function obj(): any calls += 1 return o end
print(obj():end(4), calls)
"), Is.EqualTo("2\t3\tnil\t3\nfalse\t4\n1\t2\t5\n8\t6\n"));
        }

        [Test]
        public void CodeReviewFixesRun()
        {
            Assert.That(Run(@"--!nonstrict
local a = { [""end""] = { [""do""] = 4 } }
print(a?.end?.do, a?.end!.do)
class A
  get() return { x = 1 } end
  m(n) return ""ab"" .. n end
end
class B extends A
  override get() return { x = 2 } end
  test() return super:get()?.x, super:m(1)?:upper() end
end
print(B.new():test())
local t = { 5 }
@record
class R
  x: integer = t[1]
end
print(R.new().x, R.new({ x = 3 }).x)
local u = { a = { n = 1, m = function(self) print(""m"", self.n) end } }
local x = u
u?.a!:m()
local y = u
u?.a!.n = 3
print(u.a.n)
local function f() return u.a end
f().end = 0
f().end += 1
f( --[[ one ]] ).end += 1
print(u.a[""end""])
local function h() return nil end
local s = `a{ -- note }
  ""x\
y"" .. [[
z]] }b`
print(s, `{h() ?? ""none""}`)
"), Is.EqualTo("4\t4\n1\tAB1\n5\t3\nm\t1\n3\n2\nax\nyzb\tnone\n"));
        }

        [Test]
        public void TypeErrorsCanKeepTheirOutput()
        {
            string lua = Interpreter()!;
            const string src = @"local n: integer = ""three""
local function twice(x: integer): integer return x * 2 end
print(n, twice(""4""), #n)
class Box
  v: integer = 1
end
local b = Box.new()
b.w = 2
print(b.v, b.w)
";
            var options = new LlunaOptions { EmitWithTypeErrors = true };
            CompileResult r = new LlunaCompiler(Array.Empty<SourceText>(), null, options).Compile(SourceText.FromString("t.lluna", src), SourceKind.Lluna);
            Assert.That(r.Diagnostics.HasErrors && r.Diagnostics.ErrorCount >= 3, Is.True, string.Join("\n", r.Diagnostics.Items.Select(d => d.ToString())));
            Assert.That(r.Output, Is.Not.Null);
            Assert.That(Exec(lua, r.Output!), Is.EqualTo("three\t8\t5\n1\t2\n"));
        }

        [TestCase("classes.lluna")]
        [TestCase("enums.lluna")]
        [TestCase("types-generics.lluna")]
        [TestCase("types-squads.lluna")]
        [TestCase("second-round.lluna")]
        [TestCase("third-round.lluna")]
        [TestCase("fourth-round.lluna")]
        public void GoldensRun(string name)
        {
            string path = Path.Combine(RepoPaths.Root, "tests", "golden", name);
            string expected = File.ReadAllText(Path.ChangeExtension(path, ".expected.stdout"));
            Assert.That(Run(File.ReadAllBytes(path), name), Is.EqualTo(expected.Replace("\r\n", "\n")));
        }
    }
}
