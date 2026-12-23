using System.Collections.Generic;
using System.Linq;
using Lluna.Diagnostics;
using Lluna.Text;
using NUnit.Framework;

namespace Lluna.Tests.Checking
{
    /// <summary>L4: classes, enums and <c>is</c>; each case lists the error and warning codes it must report, in source order.</summary>
    public sealed class ClassEnumTests
    {
        public static IEnumerable<TestCaseData> Cases() => new[]
        {
            new TestCaseData(@"enum Stance: integer
  Hold = 1, Guard = 2, Aggressive = 3
end
enum Mode
  Attack = ""attack"", Defend = ""defend""
end
@flags
enum Target: integer
  Ground = 1, Air = 2, Water = 4
end
enum Auto
  A, B = 10, C
end
local s: Stance = Stance.Guard
local m = Mode.Attack
local t: Target = Target.Ground | Target.Air
local hasAir: boolean = t & Target.Air ~= 0
print(s, m, t, hasAir, Auto.C, Stance:name(s), #Stance:values())
local function f(x: Stance): string
  if x == Stance.Hold then return ""h""
  elseif x == Stance.Guard then return ""g""
  elseif x == Stance.Aggressive then return ""a""
  else assertNever(x) end
  return ""?""
end
print(f(Stance.Aggressive))
local all = Stance
print(all.Hold, all:name(Stance.Guard), Auto.A .. """")
", System.Array.Empty<int>()).SetName("enums_ok"),
            new TestCaseData(@"enum Stance: integer
  Hold = 1, Guard = 2, Hold = 3
end
enum Bad
  A = 1, B = ""x""
end
enum R
  values, name
end
local s: Stance = 1
local n = Stance.Guard + 1
local q = -Stance.Guard
local z: integer = Stance.Guard
local y = Stance.Nope
", new[] { 3003, 4102, 4105, 4105, 2001, 4103, 4103, 2005 }).SetName("enum_errors"),
            new TestCaseData(@"enum Phase
  Grow, Fight, Rest
end
local function f(p: Phase): integer
  if p == Phase.Grow then return 1
  elseif p == Phase.Fight then return 2
  else assertNever(p) end
  return 0
end
print(f(Phase.Rest))
", new[] { 4104 }).SetName("enum_assert_never"),
            new TestCaseData(@"enum A
  X = 1.5
end
@flags
enum F
  S = ""s""
end
enum D
  P = 1, Q = 1
end
", new[] { 4106, 4106, 4101 }).SetName("enum_bad_values"),
            new TestCaseData(@"interface Named
  label: string
  greet(): string
end
abstract class Shape implements Named
  label: string = ""shape""
  protected name: string
  readonly id: integer
  new(name: string, id: integer)
    self.name = name
    self.id = id
  end
  abstract area(): number
  greet(): string
    return ""I am "" .. self.name .. "" #"" .. self.id
  end
end
class Circle extends Shape
  r: number
  new(r: number)
    super.new(""circle"", 7)
    self.r = r
  end
  override area(): number
    return 3 * self.r * self.r
  end
  override greet(): string
    return super.greet(self) .. ""!""
  end
end
class Vec
  x: number = 0
  y: number = 0
  static ZERO: integer = 0
  static of(x: number, y: number): Vec
    local v = Vec.new()
    v.x = x
    v.y = y
    return v
  end
  __add(o: Vec): Vec
    return Vec.of(self.x + o.x, self.y + o.y)
  end
  __lt(o: Vec): boolean
    return self.x < o.x
  end
  __eq(o: Vec): boolean
    return self.x == o.x and self.y == o.y
  end
  __tostring(): string
    return ""("" .. self.x .. "","" .. self.y .. "")""
  end
  __len(): integer
    return 2
  end
end
class Pool<T>
  items: T[] = {}
  add(x: T)
    table.insert(self.items, x)
  end
  get(i: integer): T
    return self.items[i]
  end
  get size(): integer
    return #self.items
  end
end
class IntPool extends Pool<integer>
  override add(x: integer)
    super.add(self, x)
    super:add(x + 1)
  end
end
local c = Circle.new(2)
local n: Named = c
print(c:area(), n:greet(), c.label, c.id)
local v = Vec.of(1, 2) + Vec.of(3, 4)
print(tostring(v), Vec.of(1, 0) < Vec.of(2, 0), Vec.of(1, 0) > Vec.of(2, 0), v == Vec.of(4, 6), #v, Vec.ZERO)
local p = Pool.new::<string>()
p:add(""a"")
local s: string = p:get(1)
local ip = IntPool.new()
ip:add(10)
local total: integer = ip:get(1) + ip:get(2)
print(s, p.size, total, ip.size)
local list: Pool<integer> = ip
print(list:get(2))
", System.Array.Empty<int>()).SetName("classes_ok"),
            new TestCaseData(@"abstract class Shape
  protected name: string
  private secret: integer = 1
  readonly id: integer
  new(name: string)
    self.name = name
    self.id = 3
  end
  abstract area(): number
  describe(): string
    return self.name .. self.secret
  end
end

class Circle extends Shape
  r: number
  new(r: number)
    super.new(""circle"")
    self.r = r
    self.id = 4
  end
  override area(): number
    return 3.14 * self.r * self.r
  end
  describe(): string
    return self.name .. self.secret
  end
  override perimeter(): number
    return 0
  end
end

class Square extends Shape
  side: number
  new(s: number)
    self.side = s
  end
end

class Bad
  x: integer
  y: integer = ""a""
  new()
    return 1
  end
end

local s = Shape.new(""x"")
local c = Circle.new(2)
print(c.name, c.secret)
c.id = 5
local a: number = c:area()
local sh: Shape = c
local c2: Circle = sh
local n: integer = c
c.missing = 1
print(c:describe() + 1)

interface Named
  label: string
  greet(): string
end
class Person implements Named
  label: string = ""p""
end
class Vec
  x: number = 0
  __add(o: Vec): Vec
    local v = Vec.new()
    v.x = self.x + o.x
    return v
  end
  __lt(o: Vec): boolean
    return self.x < o.x
  end
end
local v = Vec.new() + Vec.new()
local w: Vec = v
local q = Vec.new() + 1
print(Vec.new() < Vec.new(), Vec.new() > Vec.new())
class Pool<T>
  items: T[] = {}
  add(x: T)
    table.insert(self.items, x)
  end
  get(i: integer): T
    return self.items[i]
  end
end
local p = Pool.new::<integer>()
p:add(1)
p:add(""x"")
local g: integer = p:get(1)
local p2: Pool<string> = p
class IntPool extends Pool<integer>
  override add(x: integer)
    super.add(self, x)
    super:add(x + 1)
  end
end
local ip = IntPool.new()
ip:add(2)
local asPool: Pool<integer> = ip
", new[] { 2006, 4003, 4006, 4004, 4001, 4015, 4005, 2001, 4014, 4002, 4007, 4006, 2006, 2001, 2001, 2005, 2009, 4001, 2009, 2002, 2001 }).SetName("class_errors"),
            new TestCaseData(@"class A extends B
end
class B extends A
end
class C extends string
end
class D
  abstract m(): integer
end
class E
  m(x: integer): integer
    return x
  end
end
class F extends E
  override m(x: string): integer
    return 1
  end
end
interface I
  n: integer
end
class G implements I
  n: string = ""x""
end
class H
  f(): integer
    return 1
  end
end
local h = H.new()
print(h.f())
class P
  x: integer =
    1
end
", new[] { 4019, 4010, 4010, 4011, 4012, 4013, 4009 }).SetName("class_misc"),
            new TestCaseData(@"class P
  x: integer[] = {
    1 }
end
", new[] { 4016 }).SetName("class_default_multiline"),
            new TestCaseData(@"class Animal
  name: string = ""a""
end
class Dog extends Animal
  bark(): string
    return ""woof""
  end
end
class Cat extends Animal
end
local function describe(a: Animal | string | integer | nil): string
  if a is Dog then
    return a:bark()
  elseif a is Animal then
    return ""animal "" .. a.name
  elseif a is string then
    return ""str "" .. a
  elseif a is nil then
    return ""nil""
  end
  local n: integer = a
  return ""int "" .. n
end
print(describe(Dog.new()), describe(Cat.new()), describe(""x""), describe(nil), describe(3))
local v: string | integer | boolean = 3
local t = v is (string | integer)
print(t, (v) is boolean, Dog.new() is Animal, Animal.new() is Dog)
local x: any = 2.5
if x is float then
  local f: float = x
  print(""float"", f)
end
local y: Animal = Dog.new()
if not (y is Dog) then
  print(""no"")
else
  print(y:bark())
end
", System.Array.Empty<int>()).SetName("is_narrowing"),
            new TestCaseData(@"class Box<T>
  v: T
  new(v: T)
    self.v = v
  end
end
local function get(): any return 1 end
local x: any = 1
local a = x is { n: integer }
local b = x is Box<integer>
local c = get() is (string | integer)
local d = x is integer[]
", new[] { 4017, 4018 }).SetName("is_errors"), // table types are testable since 0.9 (plan §12.4)
            new TestCaseData(@"class K
  __index(k: string): integer
    return 1
  end
  get only(): integer
    return 1
  end
end
local k = K.new()
k.only = 2
", new[] { 4020, 2006 }).SetName("class_reserved_and_getter_only"),
            new TestCaseData(@"export class X
end
export enum E
  A
end
", System.Array.Empty<int>()).SetName("export_class_and_enum"),
            new TestCaseData(@"local function f() return Later.new() end
class Later
end
print(f())
", new[] { 3001 }).SetName("class_used_before_declared_is_global"),
            new TestCaseData(@"local size = 3
class P
  n: integer = size
  m: integer = size + 1
  new(size: integer)
    self.m = size
  end
end
", new[] { 4021, 4021 }).SetName("default_hidden_by_new_parameter"),
            new TestCaseData(@"class B
  v: integer = 1
  static make(): integer return 1 end
  get p(): integer return 1 end
  set w(x: integer) end
end
class D extends B
  static v(): integer return 2 end
  make(): integer return 2 end
  get p(): string return """" end
end
local b = B.new()
print(b.w)
", new[] { 3003, 3003, 4012, 4025 }).SetName("static_instance_clash_and_properties"),
            new TestCaseData(@"class Pool<T>
  items: T[] = {}
  add(x: T)
    self.items[#self.items + 1] = x
  end
  first(): T
    return self.items[1]
  end
end
class Ints extends Pool<integer>
  override add(x: integer)
    super.add(self, x)
    super:add(x + 1)
  end
  sum(): integer
    local f: integer = super.first(self)
    return f
  end
end
class Bad extends Pool<integer>
  override add(x: integer)
    super:add(""s"")
  end
end
", new[] { 2002 }).SetName("super_of_generic_base"),
            new TestCaseData(@"class P
  a: integer
  b: integer
  c: integer
  d: integer
  new(x: integer)
    if x > 0 then
      self.a = 1
      self.b = 1
    else
      self.a = 2
    end
    if x > 1 then
      self.c = 1
    end
    while x > 5 do
      self.d = 1
      x = x - 1
    end
  end
end
class Q
  a: integer
  new(x: integer)
    if x > 0 then
      self.a = 1
    else
      error(""no"")
    end
  end
end
", new[] { 4005, 4005, 4005 }).SetName("fields_assigned_on_every_path"),
            new TestCaseData(@"class A
  private n: integer = 1
end
class B
  n: integer = 2
end
local function f(x: A | B): integer
  return x.n
end
print(f(B.new()))
", new[] { 4006 }).SetName("access_checks_every_union_part"),
            new TestCaseData(@"abstract class S
  abstract area(): number
end
class C extends S
  override area(): number
    return super.area(self) + super:area()
  end
end
", new[] { 4022, 4022 }).SetName("abstract_through_super"),
            new TestCaseData(@"class B
  m(): integer return 1 end
end
class C extends B
  static s(): integer
    return super:m()
  end
end
", new[] { 4023 }).SetName("super_method_in_static"),
            new TestCaseData(@"class C
  static get x(): integer return 1 end
  static new()
  end
  abstract f: integer = 1
end
", new[] { 4024, 4024, 4024 }).SetName("modifier_not_allowed"),
            new TestCaseData(@"type Meters = distinct number
type Seconds = distinct number
local function f(x: Meters | Seconds, y: string | ""a"" | integer, z: integer | float)
  if x is Meters then print(1) end
  if y is ""a"" then print(2) end
  if z is integer then print(3) end
end
", new[] { 4017 }).SetName("is_cannot_tell_parts_apart"),
            new TestCaseData(@"interface I
  n: integer
  m: integer
  o: integer
end
class C implements I
  private n: integer = 1
  readonly m: integer = 1
  o?: integer
end
class D
  __init(): integer return 1 end
end
", new[] { 4013, 4013, 4013, 4020 }).SetName("implements_checks_modifiers"),
            new TestCaseData(@"class B
  x: integer = 1
end
class C extends B
  new()
    print(1)
    super.new()
  end
end
class E extends B
  new()
    super.new()
    super.new()
  end
end
", new[] { 4015, 4015, 4015 }).SetName("super_new_only_first"),
        };
        [TestCaseSource(nameof(Cases))]
        public void Reports(string source, int[] expected)
        {
            CompileResult r = Compile(source);
            int[] codes = r.Diagnostics.Items.Where(d => d.Severity != Severity.Info).Select(d => d.Code).ToArray();
            Assert.That(codes, Is.EqualTo(expected), string.Join("\n", r.Diagnostics.Items.Select(d => d.ToString())));
            Assert.That(r.Output == null, Is.EqualTo(r.Diagnostics.HasErrors));
            if (r.Output != null) AssertSameLines(source, Lua(r));
        }

        private static CompileResult Compile(string source, string name = "t.lluna") =>
            new LlunaCompiler().Compile(SourceText.FromString(name, source), SourceKind.Lluna);

        private static string Lua(CompileResult r) => System.Text.Encoding.UTF8.GetString(r.Output!);

        private static void AssertSameLines(string source, string output) =>
            Assert.That(output.Count(ch => ch == '\n'), Is.EqualTo(source.Count(ch => ch == '\n')), "line count (P3)");

        private static string[] Lines(string lua) => lua.Split('\n').Select(l => l.TrimEnd()).ToArray();

        [Test]
        public void ClassLowersToTheLuaIdiom()
        {
            CompileResult r = Compile("class Squad extends Group\n  hp: integer = 0\n  new(n: integer)\n    super.new()\n    self.hp = n\n  end\n" +
                                      "  size(): integer\n    return self.hp\n  end\nend\nclass Group\nend\n");
            Assert.That(r.Diagnostics.Items.Select(d => d.Code), Is.EqualTo(new[] { 4019 })); // the base must exist when the class is built
            r = Compile("class Group\nend\nclass Squad extends Group\n  hp: integer = 0\n  new(n: integer)\n    super.new()\n    self.hp = n\n  end\n" +
                        "  size(): integer\n    return self.hp\n  end\n  static count: integer = 0\nend\n");
            Assert.That(r.Diagnostics.Items.Select(d => d.ToString()), Is.Empty);
            string[] lines = Lines(Lua(r));
            Assert.That(lines[0], Is.EqualTo("local __lluna_setmetatable = setmetatable local Group = {} Group.__index = Group;"));
            Assert.That(lines[1], Is.EqualTo("function Group.__init(self) end function Group.new(...) local self = __lluna_setmetatable({}, Group) Group.__init(self, ...) return self end"));
            Assert.That(lines[2], Is.EqualTo("local Squad = __lluna_setmetatable({}, { __index = Group }) Squad.__index = Squad;"));
            Assert.That(lines[3], Is.Empty);
            Assert.That(lines[4], Is.EqualTo("  function Squad.__init(self, n         );"));
            Assert.That(lines[5], Is.EqualTo("    Group.__init(self) self.hp = 0;"));
            Assert.That(lines[7], Is.EqualTo("  end function Squad.new(...) local self = __lluna_setmetatable({}, Squad) Squad.__init(self, ...) return self end"));
            Assert.That(lines[8], Is.EqualTo("  function Squad:size()"));
            Assert.That(lines[11], Is.EqualTo("  Squad.count = 0;"));
            Assert.That(lines[12], Is.EqualTo(";"));
        }

        [Test]
        public void PropertiesUseLookupFunctionsOnlyWhenPresent()
        {
            string plain = Lua(Compile("class A\n  x: integer = 1\nend\n"));
            Assert.That(plain, Does.Not.Contain("__get"));
            string props = Lua(Compile("class A\n  x: integer = 1\n  get double(): integer\n    return self.x * 2\n  end\nend\nprint(A.new().double)\n"));
            Assert.That(props, Does.Contain("A.__get.double = function(self)"));
            Assert.That(props, Does.Contain("A.__index = function(t, k) local g = A.__get[k]"));
        }

        [Test]
        public void IsHelperOnlyWhenAClassIsTested()
        {
            string none = Lua(Compile("local x: any = 1\nprint(x is integer, x is (string | nil))\n"));
            Assert.That(none, Does.Not.Contain("__lluna_is"));
            Assert.That(none, Does.Contain("(__lluna_mathtype(x) == \"integer\")"));
            Assert.That(none, Does.Contain("((x == nil) or (__lluna_type(x) == \"string\"))"));
            string cls = Lua(Compile("#!/usr/bin/lua\nclass A\nend\nlocal x: any = 1\nprint(x is A, x is A)\n"));
            string[] lines = Lines(cls);
            Assert.That(lines[0], Is.EqualTo("#!/usr/bin/lua"));
            Assert.That(lines[1], Does.StartWith("local __lluna_getmetatable = getmetatable ").And.Contain(" local function __lluna_is(v, c) "));
            Assert.That(cls.Split("local function __lluna_is").Length, Is.EqualTo(2));
            Assert.That(lines[4], Is.EqualTo("print(__lluna_is(x, A), __lluna_is(x, A))"));
        }

        [Test]
        public void EnumTableOnlyWhenUsedAsAValue()
        {
            string inline = Lua(Compile("enum E\n  A, B\nend\nlocal x = E.B\n"));
            Assert.That(Lines(inline), Is.EqualTo(new[] { "", "", "", "local x = 2", "" }));
            string names = Lua(Compile("enum E\n  A, B\nend\nprint(E:name(E.A))\n"));
            Assert.That(Lines(names), Is.EqualTo(new[] { "", "", "", "print(({ [ 1 ] = \"A\", [ 2 ] = \"B\" })[1])", "" }));
            string table = Lua(Compile("enum E\n  A, B\nend\nlocal all = E\nprint(all:name(E.A))\n"));
            Assert.That(Lines(table)[0], Does.StartWith("local __lluna_setmetatable = setmetatable local E = __lluna_setmetatable({ A = 1, B = 2 }"));
        }

        [Test]
        public void UncheckedFilesStillLowerSimpleIsTests()
        {
            CompileResult r = Compile("--!nocheck\nclass A\nend\nprint(A.new() is A, 1 is integer, x is Foo)\n");
            Assert.That(r.Diagnostics.Items.Select(d => d.Code), Is.EqualTo(new[] { 4017 }));
        }
    }
}
