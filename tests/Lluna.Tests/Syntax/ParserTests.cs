using System.Linq;
using System.Text;
using Lluna.Diagnostics;
using Lluna.Emit;
using Lluna.Syntax;
using Lluna.Text;
using NUnit.Framework;

namespace Lluna.Tests.Syntax
{
    public sealed class ParserTests
    {
        private static (SyntaxTree Tree, DiagnosticBag Diags, string? Output) Run(string text, SourceKind kind = SourceKind.Lluna)
        {
            var source = SourceText.FromString("t.lluna", text);
            var diags = new DiagnosticBag();
            SyntaxTree tree = Parser.Parse(source, kind, diags);
            byte[]? output = Emitter.Emit(tree, diags);
            return (tree, diags, output == null ? null : Encoding.UTF8.GetString(output));
        }

        private static string Erase(string text)
        {
            var r = Run(text);
            Assert.That(r.Diags.Items.Select(d => d.ToString()), Is.Empty);
            Assert.That(r.Output!.Length, Is.EqualTo(text.Length));
            return r.Output!;
        }

        private static int[] Codes(string text, SourceKind kind = SourceKind.Lluna) =>
            Run(text, kind).Diags.Items.Select(d => d.Code).ToArray();

        [TestCase("local x: integer = 1", "local x          = 1")]
        [TestCase("local k <const>: string = 'a'", "local k <const>         = 'a'")]
        [TestCase("local <const> a: integer, b: T? = 1, 2", "local <const> a         , b     = 1, 2")]
        [TestCase("global pop: Pop", "global pop     ")]
        [TestCase("function f<T>(xs: T[], n?: integer, ...: any): T? end", "function f   (xs     , n          , ...     )     end")]
        [TestCase("function g(...args: string): (boolean, string?) end", "function g(...args        )                     end")]
        [TestCase("local m = Map.new::<UnitId, integer>()", "local m = Map.new                   ()")]
        [TestCase("local u = byId[id]!.hp", "local u = byId[id] .hp")]
        [TestCase("x = a + b as integer * 2", "x = a + b            * 2")]
        [TestCase("for i: integer = 1, 2 do end", "for i          = 1, 2 do end")]
        [TestCase("for k: string, v: Unit in pairs(t) do end", "for k        , v       in pairs(t) do end")]
        [TestCase("obj:m::<T>(1)", "obj:m     (1)")]
        [TestCase("local f = function(a: fun(x: integer): boolean): () end", "local f = function(a                          )     end")]
        public void ErasesTypeSyntax(string source, string expected)
        {
            Assert.That(Erase(source), Is.EqualTo(expected));
        }

        [Test]
        public void DeclarationsBecomeBlankLines()
        {
            const string src = "type Cell = {\n  x: integer, z: integer }\ninterface I\n  hp: integer\n  f(self, a: integer): ()\nend\nlocal a = 1";
            string output = Erase(src);
            Assert.That(output.Split('\n').Length, Is.EqualTo(src.Split('\n').Length));
            Assert.That(output.Trim(), Is.EqualTo("local a = 1"));
        }

        [TestCase("type Pair<A, B> = [A, B]")]
        [TestCase("type M = {[string]: integer}")]
        [TestCase("type U = | 'a' | 'b' | -1 | true | nil")]
        [TestCase("type F = fun<T: A & B = C>(x: T, y?: integer, ...: any): (T, ...: string)")]
        [TestCase("type K = keyof Cell")]
        [TestCase("type R = readonly Unit[]")]
        [TestCase("type D = distinct opaque integer")]
        [TestCase("type O = typeof defaults.a")]
        [TestCase("type N = Map<K, List<V>>")]
        [TestCase("type X = Cell['x']")]
        [TestCase("type P = (A | B)[]")]
        [TestCase("type V = fun(): ()")]
        [TestCase("type W<in T, out U> = fun(x: T): U")]
        [TestCase("type S = { readonly a: integer; b?: string, [integer]: boolean }")]
        [TestCase("type Fn = function")]
        public void TypeExpressions(string source)
        {
            Assert.That(Erase(source).Trim(), Is.Empty);
        }

        [Test]
        public void NestedGenericsSplitShiftAndGreaterEqual()
        {
            Erase("local m: Map<K, List<V>>= nil");
            Erase("local m: Map<K, Map<K, List<V>>> = nil");
        }

        [TestCase("local type = 1")]
        [TestCase("type(x)")]
        [TestCase("class = 1")]
        [TestCase("local class = {}")]
        [TestCase("enum = {}")]
        [TestCase("declare(x)")]
        [TestCase("export = 1")]
        [TestCase("global = 1")]
        [TestCase("global.x = 1")]
        [TestCase("local as, is = 1, 2")]
        [TestCase("interface.x = 1")]
        public void ContextualWordsStayNames(string source)
        {
            Assert.That(Erase(source), Is.EqualTo(source));
        }

        [Test]
        public void InterfaceMembers()
        {
            var tree = Run("interface I<T> extends A, B\n readonly x: integer\n y?: T\n [string]: V\n m<U>(a: U): T\n (n: integer): integer\nend").Tree;
            var decl = (InterfaceDecl)tree.Root.Body.Statements[0];
            Assert.That(decl.Extends.Count, Is.EqualTo(2));
            Assert.That(decl.Members.Select(m => m.Kind), Is.EqualTo(new[]
                { MemberKind.Field, MemberKind.Field, MemberKind.IndexSignature, MemberKind.Method, MemberKind.CallSignature }));
            Assert.That(decl.Members[0].Modifiers, Is.EqualTo(Modifiers.Readonly));
            Assert.That(decl.Members[1].Optional, Is.True);
        }

        [Test]
        public void FieldThenIndexSignatureOnNextLine()
        {
            var tree = Run("interface I\n foo: T\n [string]: V\nend").Tree;
            var decl = (InterfaceDecl)tree.Root.Body.Statements[0];
            Assert.That(decl.Members.Select(m => m.Kind), Is.EqualTo(new[] { MemberKind.Field, MemberKind.IndexSignature }));
        }

        [Test]
        public void ClassParses()
        {
            var r = Run("@final\nexport abstract class Squad<T> extends Group implements I, J\n" +
                        "  members: Unit[]\n  private static count: integer = 0\n  readonly hp: integer = 0\n" +
                        "  new(leader: Unit)\n    self.members = { leader }\n  end\n" +
                        "  size(): integer\n    return #self.members\n  end\n" +
                        "  abstract tick(now: Ticks): ()\n" +
                        "  get total(): integer\n    return 1\n  end\n  set total(v: integer)\n  end\nend");
            var decl = (ClassDecl)r.Tree.Root.Body.Statements[0];
            Assert.That(decl.IsAbstract && decl.Export == ExportMode.Export, Is.True);
            Assert.That(decl.Attributes.Count, Is.EqualTo(1));
            Assert.That(decl.Members.Select(m => m.Kind), Is.EqualTo(new[]
            {
                MemberKind.Field, MemberKind.Field, MemberKind.Field, MemberKind.Constructor, MemberKind.Method,
                MemberKind.Method, MemberKind.Getter, MemberKind.Setter,
            }));
            Assert.That(decl.Members[1].Modifiers, Is.EqualTo(Modifiers.Private | Modifiers.Static));
            Assert.That(decl.Members[5].Body, Is.Null);
            Assert.That(decl.Members[3].Function, Is.Not.Null);
            Assert.That(r.Tree.Lowerings, Has.Member(decl));
            Assert.That(r.Diags.Items.Select(d => d.Code), Is.Empty);
        }

        [Test]
        public void EnumsAndIsParse()
        {
            var r = Run("enum Stance: integer\n  Hold = 1, Guard, Aggressive = -3\nend\nlocal b = x is Squad");
            var e = (EnumDecl)r.Tree.Root.Body.Statements[0];
            Assert.That(e.Items.Count, Is.EqualTo(3));
            Assert.That(r.Tree.Lowerings.Count, Is.EqualTo(2));
            Assert.That(r.Diags.Items.Select(d => d.Code), Is.Empty);
        }

        [Test]
        public void DeclarationFile()
        {
            var r = Run("declare type UnitId = distinct opaque integer\n" +
                        "declare enum UnitKind: integer Brave = 2, Warrior = 3 end\n" +
                        "declare class Unit\n  readonly id: UnitId\n  move(x: integer, z: integer): (boolean, string?)\nend\n" +
                        "declare function pop.log.info(message: string): ()\n" +
                        "declare function Unit:kill(): ()\n" +
                        "declare extension Unit\n  tag: string?\nend\n" +
                        "declare module \"lib/x\"\n  declare function f(): integer\nend\n" +
                        "declare global pop: Pop\nglobal ui: Ui", SourceKind.Declarations);
            Assert.That(r.Diags.Items.Select(d => d.ToString()), Is.Empty);
            Assert.That(r.Output, Is.Null);
            Assert.That(r.Tree.Root.Body.Statements.Count, Is.EqualTo(9));
        }

        [Test]
        public void ExpressionPrecedence()
        {
            var tree = Run("x = -a! as T ^ 2 .. b .. c").Tree;
            var assign = (AssignStat)tree.Root.Body.Statements[0];
            var concat = (BinaryExpr)assign.Values[0];
            Assert.That(concat.Op, Is.EqualTo(TokenKind.DotDot));
            Assert.That(concat.Right, Is.InstanceOf<BinaryExpr>()); // right associative
            var neg = (UnaryExpr)concat.Left;
            var pow = (BinaryExpr)neg.Operand; // unary binds looser than ^
            Assert.That(pow.Op, Is.EqualTo(TokenKind.Caret));
            Assert.That(pow.Left, Is.InstanceOf<CastExpr>());
            Assert.That(((CastExpr)pow.Left).Operand, Is.InstanceOf<NonNilExpr>());
        }

        [Test]
        public void CastTakesAPostfixType()
        {
            var tree = Run("x = y as integer | mask").Tree;
            var or = (BinaryExpr)((AssignStat)tree.Root.Body.Statements[0]).Values[0];
            Assert.That(or.Op, Is.EqualTo(TokenKind.Pipe));
            Erase("x = y as (integer | string)");
        }

        [TestCase("x = = 1", 1012)]
        [TestCase("x", 1014)]
        [TestCase("f() = 1", 1014)]
        [TestCase("x! = 1", 1014)]
        [TestCase("local function f() return ... end", 1013)]
        [TestCase("if x then\n\n y()", 1011)]
        [TestCase("return 1 x = 2", 1010)]
        [TestCase("local x: integer = 1", 1020, SourceKind.Lua)]
        [TestCase("function f(a: integer) end", 1020, SourceKind.Lua)]
        [TestCase("local x: Foo <const> = 1", 1021)]
        [TestCase("local x: = 1", 1022)]
        [TestCase("do type T = integer end", 1023)]
        [TestCase("local x = 1", 1025, SourceKind.Declarations)]
        [TestCase("goto", 1010)]
        public void SyntaxErrors(string source, int code, SourceKind kind = SourceKind.Lluna)
        {
            Assert.That(Codes(source, kind), Has.Member(code));
        }

        [Test]
        public void RecoversAndReportsSeveralErrors()
        {
            int[] codes = Codes("x = = 1\nlocal y = 2\nz = = 3\nlocal w = 4");
            Assert.That(codes.Length, Is.EqualTo(2));
        }

        [Test]
        public void DeepNestingIsReportedNotCrashed()
        {
            string src = "x = " + new string('(', 500) + "1" + new string(')', 500);
            Assert.That(Codes(src), Has.Member(9002));
        }

        [Test]
        public void LuaFilesKeepLlunaWordsAsNames()
        {
            Assert.That(Codes("local x = a as b", SourceKind.Lua), Is.Not.Empty); // 'a as b' is not Lua
            Assert.That(Codes("type T = 1", SourceKind.Lua), Is.Not.Empty);
            Assert.That(Codes("local class = 1; global <const> *", SourceKind.Lua), Is.Empty);
        }

        // ---- review fixes (PR #3)

        [TestCase("local a = b as T\n(f or g)()", "local a = b ;   \n(f or g)()")]
        [TestCase("f()\ntype T = x\n(g)()", "f()\n;         \n(g)()")]
        [TestCase("x = y\ninterface I\n  a: integer\nend\n(g)()", "x = y\n;          \n            \n   \n(g)()")]
        [TestCase("local a = b as T\nf()", "local a = b     \nf()")]
        public void ErasureNeverJoinsTwoStatements(string source, string expected)
        {
            Assert.That(Erase(source), Is.EqualTo(expected));
        }

        [Test]
        public void SyntaxErrorsCannotBeSuppressed()
        {
            var source = SourceText.FromString("t.lluna", "--@lluna-ignore LN1012\nx = = 4");
            CompileResult r = new LlunaCompiler().Compile(source, SourceKind.Lluna);
            Assert.That(r.Diagnostics.Items.Select(d => d.Code), Is.EqualTo(new[] { 3, 1012 }));
            Assert.That(r.Output, Is.Null);
        }

        [TestCase("readonly ")]
        [TestCase("keyof ")]
        [TestCase("distinct ")]
        public void LongTypeOperatorChainsHitTheDepthLimit(string op)
        {
            string src = "type R = " + string.Concat(Enumerable.Repeat(op, 20000)) + "T";
            Assert.That(Codes(src), Has.Member(9002));
        }

        [Test]
        public void NestedParenthesisedReturnTypesAreLinear()
        {
            string t = "T";
            for (int i = 0; i < 30; i++) t = "fun(): (" + t + ")[]";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Run("type F = " + t);
            Assert.That(sw.ElapsedMilliseconds, Is.LessThan(2000));
        }

        [Test]
        public void ClassMethodKeepsAllReturnTypes()
        {
            var r = Run("class C\n  m(): (integer, string)\n    return 1, 'a'\n  end\n  get v(): integer\n    return 1\n  end\nend");
            var decl = (ClassDecl)r.Tree.Root.Body.Statements[0];
            Assert.That(decl.Members[0].Returns!.Types.Count, Is.EqualTo(2));
            Assert.That(decl.Members[1].Type, Is.InstanceOf<NamedType>());
        }

        [TestCase("if x = 1 then\n  y()\nend\nz = 2")]
        [TestCase("function f(a b)\n  return 1\nend\nlocal ok = 1")]
        [TestCase("for i = 1 do\n  y()\nend\nz = 2")]
        [TestCase("while x == do\n  y()\nend\nz = 2")]
        [TestCase("repeat\n  y()\nuntil = 1\nz = 2")]
        [TestCase("do\n  return = 1\nend\nz = 2")]
        public void BrokenHeaderDoesNotCascade(string source)
        {
            Assert.That(Codes(source).Length, Is.EqualTo(1), string.Join(",", Codes(source)));
        }

        [Test]
        public void ByteOrderMarkIsSkippedLikeLua()
        {
            byte[] bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("#!/bin/lua\nx = 1")).ToArray();
            var source = new SourceText("bom.lua", bytes);
            CompileResult r = new LlunaCompiler().Compile(source, SourceKind.Lua);
            Assert.That(r.Diagnostics.Count, Is.Zero);
            Assert.That(r.Output, Is.EqualTo(bytes));
        }

        [TestCase("return 1")]
        [TestCase("class A\nend")]
        [TestCase("enum E\n  A\nend")]
        public void DeclarationFilesRejectCode(string source)
        {
            Assert.That(Codes(source, SourceKind.Declarations), Has.Member(1025));
        }

        [TestCase("enum E: Foo\n  A\nend")]
        [TestCase("class C\n  new(): integer\n  end\nend")]
        [TestCase("class C\n  set v(x: integer): integer\n  end\nend")]
        [TestCase("class C\n  get v(x: integer): integer\n  end\nend")]
        [TestCase("class C\n  get v()\n  end\nend")]
        [TestCase("interface I\n  private x: integer\nend")]
        [TestCase("interface I\n  readonly m(): ()\nend")]
        public void DeclarationsFollowTheGrammar(string source)
        {
            Assert.That(Codes(source), Has.Member(1010));
        }

        [TestCase("function f()\n  x = 1\n", "'function' at line 1")]
        [TestCase("while x do\n  y()\n", "'while' at line 1")]
        [TestCase("class C\n  m()\n    x = 1\n  \nend", "'class' at line 1")]
        [TestCase("class C\n  m()\n    x = 1\n", "'m' at line 2")]
        public void MissingEndNamesTheOpener(string source, string expected)
        {
            Assert.That(Run(source).Diags.Items.Select(d => d.Message), Has.Some.Contains(expected));
        }

        [Test]
        public void PlainLuaIgnoresDirectives()
        {
            Assert.That(Codes("--!fast\n--@lluna-ignore\nx = 1", SourceKind.Lua), Is.Empty);
        }

        [Test]
        public void DirectivesAfterABrokenFirstStatementAreComments()
        {
            Assert.That(Codes("x = = 1\n--!fast\n"), Is.EqualTo(new[] { 1012 }));
        }

        [TestCase("local type\nx = 1")]
        [TestCase("x = y\nas = 2")]
        [TestCase("x = y\nas(z)")]
        [TestCase("local class\nx = 1")]
        public void ContextualWordsNeedTheSameLine(string source)
        {
            Assert.That(Erase(source), Is.EqualTo(source));
        }

        [TestCase("local x <foo> = 1", 1015)]
        [TestCase("global <close> x", 1016)]
        [TestCase("global x <close>", 1016)]
        [TestCase("global <close> *", 1016)]
        public void Attributes(string source, int code)
        {
            Assert.That(Codes(source, SourceKind.Lua), Has.Member(code));
        }
    }
}
