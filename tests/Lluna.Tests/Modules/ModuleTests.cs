using System.Collections.Generic;
using System.Linq;
using Lluna.Modules;
using Lluna.Text;
using NUnit.Framework;

namespace Lluna.Tests.Modules
{
    /// <summary>L5: require, exported types, declaration files and the declaration writer.</summary>
    public sealed class ModuleTests
    {
        private sealed class MemoryResolver : ISourceResolver
        {
            private readonly Dictionary<string, string> _files;

            public MemoryResolver(Dictionary<string, string> files) => _files = files;

            public bool TryResolve(string requirePath, string fromPath, out SourceText source, out SourceKind kind)
            {
                string name = requirePath.Replace('.', '/');
                foreach (string ext in new[] { ".lluna", ".d.lluna", ".lua" })
                    if (_files.TryGetValue(name + ext, out string? text))
                    {
                        source = SourceText.FromString(name + ext, text);
                        kind = LlunaCompiler.KindOf(name + ext);
                        return true;
                    }
                source = null!;
                kind = SourceKind.Lua;
                return false;
            }
        }

        private static readonly Dictionary<string, string> Files = new Dictionary<string, string>
        {
            ["lib/squads.lluna"] = @"export class Squad
  size: integer = 0
  grow(n: integer)
    self.size = self.size + n
  end
end
export type Id = distinct integer
export enum Stance
  Hold, Guard
end
type Hidden = string
local function make(): Squad
  return Squad.new()
end
local function id(n: integer): Id
  return n as Id
end
return { Squad = Squad, make = make, id = id, Stance = Stance }
",
            ["lib/a.lluna"] = "local b = require(\"lib/b\")\nreturn { x = 1 }\n",
            ["lib/b.lluna"] = "local a = require(\"lib/a\")\nreturn { y = 2 }\n",
            ["lib/shapes.lluna"] = @"export abstract class Shape
  private secret: integer = 1
  abstract area(): number
  __add(o: Shape): number
    return self:area() + o:area()
  end
end
export class Square extends Shape
  side: number = 1
  override area(): number
    return self.side * self.side
  end
end
export class Hidden
end
return { Shape = Shape, Square = Square }
",
            ["lib/writer.lluna"] = @"export enum Stance
  Hold, Guard
end
export type Id = distinct integer
export type Id2 = Id
export class Squad
  private secret: integer = 0
  protected kin: integer = 0
  size: integer = 0
end
export type S2 = Squad
export abstract class Base
  abstract f(): integer
end
export class Box<T>
  item: T
  new(item: T)
    self.item = item
  end
end
export type Num = integer
class Node
  a: Node?
  b: Node?
  c: Node?
end
local function pick(s: Stance?): integer
  return 1
end
local function node(): Node
  return Node.new()
end
local t = { [""a-b""] = 1, [""end""] = 2, ok = 3 }
return { Squad = Squad, Base = Base, Box = Box, pick = pick, node = node, weird = t, [""not-a-name""] = 1, n = 1 as Num }
",
            ["lib/nil.lluna"] = "return nil\n",
            ["lib/plain.lua"] = "return { f = function() end }\n",
            ["lib/util.d.lluna"] = @"declare function clamp(x: number, lo: number, hi: number): number
declare class Vec
  x: number
  y: number
  len(): number
end
declare function vec(x: number, y: number): Vec
",
        };

        private static CompileResult Compile(string source, params string[] declarations) =>
            new LlunaCompiler(declarations.Select((d, i) => SourceText.FromString("host" + i + ".d.lluna", d)), new MemoryResolver(Files))
                .Compile(SourceText.FromString("main.lluna", source), SourceKind.Lluna);

        private static int[] Codes(CompileResult r) => r.Diagnostics.Items.Select(d => d.Code).ToArray();

        private static string All(CompileResult r) => string.Join("\n", r.Diagnostics.Items.Select(d => d.ToString()));

        [Test]
        public void RequireGivesTheModuleValueAndItsExportedTypes()
        {
            CompileResult r = Compile(@"local squads = require(""lib/squads"")
local s: squads.Squad = squads.make()
s:grow(2)
local n: integer = s.size
local i: squads.Id = squads.id(3)
local st: squads.Stance = squads.Stance.Guard
local bad: string = s.size
local h: squads.Hidden = ""a""
local j: squads.Id = 3
");
            Assert.That(Codes(r), Is.EqualTo(new[] { 2001, 3006, 2001 }), All(r));
        }

        [Test]
        public void ClassesExtendClassesOfOtherModules()
        {
            CompileResult r = Compile(@"local squads = require(""lib/squads"")
class Elite extends squads.Squad
  override grow(n: integer)
    super.grow(self, n * 2)
  end
end
local e = Elite.new()
e:grow(1)
local s: squads.Squad = e
print(e.size)
");
            Assert.That(r.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
            Assert.That(System.Text.Encoding.UTF8.GetString(r.Output!), Does.Contain("__lluna_setmetatable({}, { __index = squads.Squad })"));
        }

        [Test]
        public void MissingAndCircularRequiresAreReported()
        {
            Assert.That(Codes(Compile("local m = require(\"lib/missing\")\nlocal x: m.T = 1\n")), Is.EqualTo(new[] { 3004 }));
            CompileResult r = new LlunaCompiler(System.Array.Empty<SourceText>(), new MemoryResolver(Files))
                .Compile(SourceText.FromString("lib/a.lluna", Files["lib/a.lluna"]), SourceKind.Lluna);
            Assert.That(Codes(r), Is.EqualTo(new[] { 3005 }), All(r));
            Assert.That(r.Diagnostics.Items[0].Message, Does.Contain("a.lluna -> b.lluna -> a.lluna"));
        }

        [Test]
        public void LuaModulesAreUntypedAndDeclarationFilesAreTyped()
        {
            CompileResult r = Compile(@"local plain = require(""lib/plain"")
plain.anything(1)
local util = require(""lib/util"")
local v: util.Vec = util.vec(1, 2)
local l: number = v:len() + util.clamp(v.x, 0, 1)
util.clamp(""a"", 0, 1)
local w: util.Missing = v
");
            Assert.That(Codes(r), Is.EqualTo(new[] { 2002, 3006 }), All(r));
        }

        [Test]
        public void DeclaredModulesComeBeforeFiles()
        {
            CompileResult r = Compile(@"local json = require(""json"")
local s: string = json.encode({ 1, 2 })
local v: json.Value = 1
local bad: json.Value = true
", @"declare module ""json""
  declare type Value = string | number
  declare function encode(v: any): string
  declare function decode(s: string): Value
end
");
            Assert.That(Codes(r), Is.EqualTo(new[] { 2001 }), All(r));
        }

        [Test]
        public void HostClassesExtensionsAndEnums()
        {
            const string host = @"declare class Unit
  readonly id: integer
  hp: integer
  move(x: integer, z: integer): boolean
end
declare class Brave extends Unit
  pray(): ()
end
declare extension Unit
  tag: string
end
declare extension Unit
  hp: integer
end
declare enum UnitKind: integer
  Brave = 2, Warrior = 3
end
declare function spawn(kind: UnitKind): Brave
";
            CompileResult r = Compile(@"local b = spawn(UnitKind.Warrior)
local ok: boolean = b:move(1, 2)
b:pray()
b.tag = ""x""
local u: Unit = b
print(UnitKind:name(UnitKind.Brave), ok, u)
", host);
            Assert.That(r.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
            string lua = System.Text.Encoding.UTF8.GetString(r.Output!);
            Assert.That(lua, Does.StartWith("local b = spawn(3)"));
            Assert.That(lua, Does.Contain("print(({ [ 2 ] = \"Brave\", [ 3 ] = \"Warrior\" })[2], ok, u)"));
            var compiler = new LlunaCompiler(new[] { SourceText.FromString("host.d.lluna", host) });
            Assert.That(compiler.DeclarationDiagnostics.Items.Select(d => d.Code), Is.EqualTo(new[] { 3011 }));
            CompileResult e = compiler.Compile(SourceText.FromString("m.lluna", "local b = spawn(UnitKind.Brave)\nb.id = 1\nlocal u: Brave = b\nlocal x = b is Unit\nlocal k: UnitKind = 2\n"), SourceKind.Lluna);
            Assert.That(Codes(e), Is.EqualTo(new[] { 2006, 4017, 2001 }), All(e));
        }

        [Test]
        public void DeclarationWriterRoundTrips()
        {
            CompileResult lib = new LlunaCompiler().Compile(SourceText.FromString("lib/squads.lluna", Files["lib/squads.lluna"]), SourceKind.Lluna);
            Assert.That(lib.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
            string? d = LlunaCompiler.WriteDeclarations(lib);
            Assert.That(d, Is.Not.Null);
            Assert.That(d, Does.Contain("declare class Squad\n  grow(n: integer): void\n  size: integer\nend\n"));
            Assert.That(d, Does.Contain("declare type Id = distinct integer\n"));
            Assert.That(d, Does.Contain("declare enum Stance: integer\n  Hold = 1, Guard = 2\nend\n"));
            Assert.That(d, Does.Contain("declare function make(): Squad\n"));
            Assert.That(d, Does.Contain("declare function id(n: integer): Id\n"));
            Assert.That(d, Does.Contain("declare global Squad: { readonly grow: fun(self: Squad, n: integer): void, readonly new: fun(): Squad }\n"));
            Assert.That(d, Does.Not.Contain("declare global Stance"));
            var files = new Dictionary<string, string>(Files);
            files.Remove("lib/squads.lluna");
            files["lib/squads.d.lluna"] = d!;
            CompileResult r = new LlunaCompiler(System.Array.Empty<SourceText>(), new MemoryResolver(files)).Compile(SourceText.FromString("main.lluna", @"local squads = require(""lib/squads"")
local s: squads.Squad = squads.make()
s:grow(2)
local i: squads.Id = squads.id(3)
local st: squads.Stance = squads.Stance.Guard
local bad: string = s.size
local j: squads.Id = 3
"), SourceKind.Lluna);
            Assert.That(Codes(r), Is.EqualTo(new[] { 2001, 2001 }), All(r) + "\n" + d);
        }

        [Test]
        public void ImportedClassesAreCheckedInFilesWithoutClasses()
        {
            CompileResult r = Compile(@"local shapes = require(""lib/shapes"")
local a = shapes.Shape.new()
local q = shapes.Square.new()
print(q.secret)
local n: number = q + q
");
            Assert.That(Codes(r), Is.EqualTo(new[] { 4002, 4006 }), All(r));
        }

        [Test]
        public void ModulesAreFilesNotSpellings()
        {
            CompileResult r = new LlunaCompiler(System.Array.Empty<SourceText>(), new MemoryResolver(Files))
                .Compile(SourceText.FromString("./lib/../lib/a.lluna", Files["lib/a.lluna"]), SourceKind.Lluna);
            Assert.That(Codes(r), Is.EqualTo(new[] { 3005 }), All(r));
        }

        [Test]
        public void RequireOfNilGivesTrue()
        {
            CompileResult r = Compile("local t: true = require(\"lib/nil\")\n");
            Assert.That(r.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
        }

        [Test]
        public void DeclarationFilesAreCheckedOnTheirOwn()
        {
            var c = new LlunaCompiler();
            CompileResult r = c.Compile(SourceText.FromString("bad.d.lluna", "declare global g: Missing\ndeclare global h: integer\ndeclare global h: string\n"), SourceKind.Declarations);
            Assert.That(Codes(r), Is.EqualTo(new[] { 3002, 3011 }), All(r));
        }

        [Test]
        public void HostEnumsAsValuesAndInUncheckedFiles()
        {
            var c = new LlunaCompiler(new[] { SourceText.FromString("host.d.lluna", "declare enum Kind: integer\n  A = 1, B = 2\nend\n") });
            CompileResult r = c.Compile(SourceText.FromString("m.lluna", "local k = Kind\nlocal v = Kind.values\nprint(k.A, Kind.B)\n"), SourceKind.Lluna);
            string lua = System.Text.Encoding.UTF8.GetString(r.Output!);
            Assert.That(lua, Does.StartWith("local __lluna_setmetatable = setmetatable local k = (__lluna_setmetatable({ A = 1, B = 2 }"));
            Assert.That(lua, Does.Contain("print(k.A, 2)"));
            r = c.Compile(SourceText.FromString("n.lluna", "--!nocheck\nprint(Kind.B)\n"), SourceKind.Lluna);
            Assert.That(System.Text.Encoding.UTF8.GetString(r.Output!), Does.Contain("print(2)"));
        }

        [Test]
        public void DeclarationWriterRoundTripsSelf()
        {
            CompileResult lib = new LlunaCompiler().Compile(SourceText.FromString("exp.lluna", @"export class Exp
  n: integer = 0
  add(o: self): self
    self.n = self.n + o.n
    return self
  end
end
return { Exp = Exp }
"), SourceKind.Lluna);
            Assert.That(lib.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
            string d = LlunaCompiler.WriteDeclarations(lib)!;
            Assert.That(d, Does.Contain("  add(o: self): self\n"));
            Assert.That(d, Does.Contain("readonly add: fun(self: Exp, o: Exp): Exp"));
            var compiler = new LlunaCompiler(new[] { SourceText.FromString("exp.d.lluna", d) });
            Assert.That(compiler.DeclarationDiagnostics.Items.Select(x => x.ToString()), Is.Empty);
        }

        [Test]
        public void DeclarationWriterKeepsNamesAndHidesWhatIsPrivate()
        {
            CompileResult lib = new LlunaCompiler().Compile(SourceText.FromString("lib/writer.lluna", Files["lib/writer.lluna"]), SourceKind.Lluna);
            Assert.That(lib.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
            string d = LlunaCompiler.WriteDeclarations(lib)!;
            Assert.That(d, Does.Contain("declare type Id2 = Id\n"));
            Assert.That(d, Does.Contain("declare type S2 = Squad\n"));
            Assert.That(d, Does.Contain("declare class Squad\n  size: integer\nend\n"));
            Assert.That(d, Does.Contain("declare function pick(s: Stance?): integer\n"));
            Assert.That(d, Does.Contain("declare global Base: { readonly f: fun(self: Base): integer }\n"));
            Assert.That(d, Does.Contain("new: fun<T>(item: T): Box<T>"));
            Assert.That(d, Does.Contain("-- left out 'not-a-name': not a Lua name\n"));
            Assert.That(d, Does.Contain("declare global weird: { ok: integer }\n"));
            Assert.That(d, Does.Contain("declare global n: integer\n")); // 'Num = integer' does not rename integer
            Assert.That(d, Does.Contain("declare type Num = integer\n"));
            Assert.That(d.Length, Is.LessThan(4000), d);
            var files = new Dictionary<string, string>(Files) { ["lib/w.d.lluna"] = d };
            CompileResult r = new LlunaCompiler(System.Array.Empty<SourceText>(), new MemoryResolver(files)).Compile(SourceText.FromString("main.lluna", @"local w = require(""lib/w"")
local s: w.Stance? = nil
print(w.pick(s))
local i: w.Id2 = 3 as w.Id
local q: w.S2 = w.Squad.new()
local g: w.Box<string> = w.Box.new(""x"")
local b = w.Base.new()
print(q.secret, i, g, b)
"), SourceKind.Lluna);
            Assert.That(Codes(r), Is.EqualTo(new[] { 2005, 2005 }), All(r) + "\n" + d);
        }

        [Test]
        public void DirectoryResolverFollowsLuaPaths()
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lluna-" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(dir, "a", "c"));
            try
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "a", "b.lua"), "return 1");
                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "a", "b.lluna"), "return 2");
                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "a", "c", "init.lua"), "return 3");
                var r = new DirectorySourceResolver(System.IO.Path.Combine(dir, "missing"), dir);
                Assert.That(r.TryResolve("a.b", "x", out SourceText s, out SourceKind k), Is.True);
                Assert.That((System.IO.Path.GetFileName(s.Path), k), Is.EqualTo(("b.lluna", SourceKind.Lluna)));
                Assert.That(r.TryResolve("a/c", "x", out s, out k), Is.True);
                Assert.That((System.IO.Path.GetFileName(s.Path), k), Is.EqualTo(("init.lua", SourceKind.Lua)));
                Assert.That(r.TryResolve("../a/b", "x", out _, out _), Is.False);
                Assert.That(r.TryResolve("a.z", "x", out _, out _), Is.False);
            }
            finally
            {
                System.IO.Directory.Delete(dir, true);
            }
        }

        [Test]
        public void IsWithAClassOfAnotherModule()
        {
            CompileResult r = Compile(@"local squads = require(""lib/squads"")
type S = squads.Squad
local x: any = 1
print(x is squads.Squad, x is S)
local y = x is (squads.Squad | string)
");
            Assert.That(r.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
            string lua = System.Text.Encoding.UTF8.GetString(r.Output!);
            Assert.That(lua, Does.Contain("print(__lluna_is(x, squads.Squad), __lluna_is(x, squads.Squad))"));
            r = Compile(@"local shapes = require(""lib/shapes"")
local x: any = 1
print(x is shapes.Hidden)
class E extends shapes.Hidden
end
local function f()
  local shapes = 3
  print(x is shapes.Square)
end
");
            Assert.That(Codes(r), Is.EqualTo(new[] { 3014, 3014, 3014 }), All(r));
        }

        [Test]
        public void DeclarationWriterNeedsATable()
        {
            CompileResult r = new LlunaCompiler().Compile(SourceText.FromString("f.lluna", "return function(x: integer): integer return x end\n"), SourceKind.Lluna);
            Assert.That(LlunaCompiler.WriteDeclarations(r), Is.Null);
            Assert.That(Codes(r), Is.EqualTo(new[] { 3013 }));
        }
    }
}
