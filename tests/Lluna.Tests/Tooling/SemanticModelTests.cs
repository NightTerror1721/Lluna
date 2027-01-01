using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Lluna.Modules;
using Lluna.Text;
using Lluna.Tooling;
using NUnit.Framework;

namespace Lluna.Tests.Tooling
{
    /// <summary>v0.11: what every name is, its signature and where it is declared.</summary>
    public sealed class SemanticModelTests
    {
        private const string Api = @"--- The land.
declare global Map: { readonly size: integer }
--- A marker by number.
declare function Map.marker(n: integer): Place
--- Waits.
declare function wait(s: integer): void
--- A place.
declare type Place = { x: integer, z: integer }
declare type Kinds = ""a"" | ""b"" | ""c""
--- What to create.
interface Spawn
  --- Where.
  at: Place
  --- How many.
  count?: integer
  kind?: Kinds
end
--- Something alive.
declare class Unit
  --- Hit points.
  hp: integer
  --- Comes when it dies.
  OnDied?: fun(self: self, by: Unit?): void
  @deprecated(""use go"")
  walk(x: integer): void
end
--- Creates one.
declare function spawn(what: Spawn): Unit
";

        private const string Module = @"--!strict
--- Everything about goals.
local goals = {}
--- A goal of the level.
export class Goal
  --- Its name.
  name: string = """"
  --- Finishes it.
  done(): boolean return true end
  --- The most.
  static max(): integer return 9 end
end
goals.Goal = Goal
--- Makes one.
function goals.make(name: string): Goal
  return Goal.new()
end
return goals
";

        private sealed class Files : ISourceResolver
        {
            public bool TryResolve(string requirePath, string fromPath, out SourceText source, out SourceKind kind)
            {
                source = SourceText.FromString("goals.lluna", Module);
                kind = SourceKind.Lluna;
                return requirePath == "goals";
            }
        }

        private static CompileResult Compile(string text)
        {
            var c = new LlunaCompiler(new[] { SourceText.FromString("api.d.lluna", Api) }, new Files(), new LlunaOptions { RecordTypes = true });
            Assert.That(c.DeclarationDiagnostics.Items.Select(d => d.Message), Is.Empty);
            return c.Compile(SourceText.FromString("t.lluna", text), SourceKind.Lluna);
        }

        private static int At(string marked, out string text)
        {
            int at = marked.IndexOf('|');
            text = marked.Remove(at, 1);
            return Encoding.UTF8.GetByteCount(text.Substring(0, at));
        }

        private static SymbolInfo Info(string marked)
        {
            int at = At(marked, out string text);
            SymbolInfo? info = SemanticModel.Of(Compile(text)).InfoAt(at);
            Assert.That(info, Is.Not.Null, marked);
            return info!;
        }

        [TestCase("local u = spawn { at = Map.marker(1) }\nprint(u.h|p)", SemanticKind.Property, "hp: integer", "Hit points.")]
        [TestCase("local u = spawn { at = Map.marker(1) }\nu.h|p = 3", SemanticKind.Property, "hp: integer", "Hit points.")]
        [TestCase("local u = spawn { a|t = Map.marker(1) }", SemanticKind.TableKey, "at: Place", "Where.")]
        [TestCase("local u = spawn { at = Map.marker(1), cou|nt = 2 }", SemanticKind.TableKey, "count?: integer", "How many.")]
        [TestCase("local u = spawn { at = Map.marker(1), ki|nd = \"a\" }", SemanticKind.TableKey, "kind?: Kinds", null)]
        [TestCase("local u = spawn { at = Map.mar|ker(1) }", SemanticKind.Method, "marker(n: integer): Place", "A marker by number.")]
        [TestCase("local u = spa|wn { at = Map.marker(1) }", SemanticKind.GlobalFunction, "spawn(what: Spawn): Unit", "Creates one.")]
        [TestCase("print(M|ap.size)", SemanticKind.Global, "Map", "The land.")]
        [TestCase("local u: Un|it? = nil", SemanticKind.Type, "Unit", "Something alive.")]
        [TestCase("local p: Pla|ce? = nil", SemanticKind.Type, "Place = { x: integer, z: integer }", "A place.")]
        [TestCase("local u = spawn { at = Map.marker(1) }\nfunction u:OnD|ied(by) end", SemanticKind.Hook, "OnDied(by: Unit?): void", "Comes when it dies.")]
        [TestCase("local goals = require(\"goals\")\nlocal g = go|als.make(\"a\")", SemanticKind.Module, "goals", "Everything about goals.")]
        [TestCase("local goals = require(\"go|als\")", SemanticKind.ModulePath, "goals", "Everything about goals.")]
        [TestCase("local goals = require(\"goals\")\nlocal g = goals.ma|ke(\"a\")", SemanticKind.Method, "make(name: string): Goal", "Makes one.")]
        [TestCase("local goals = require(\"goals\")\nlocal g = goals.make(\"a\")\nprint(g:do|ne())", SemanticKind.Method, "done(): boolean", "Finishes it.")]
        [TestCase("local goals = require(\"goals\")\nlocal g = goals.make(\"a\")\ng.na|me = \"b\"", SemanticKind.Property, "name: string", "Its name.")]
        [TestCase("local goals = require(\"goals\")\nlocal function f(g: goals.Go|al) end", SemanticKind.Type, "Goal", "A goal of the level.")]
        [TestCase("type T = { a|: integer, b?: string[] }", SemanticKind.Property, "a: integer", null)]
        [TestCase("type T = { a: integer, b|?: string[] }", SemanticKind.Property, "b?: string[]", null)]
        [TestCase("--- Twice.\nlocal function tw|ice(x: integer): integer return x * 2 end", SemanticKind.LocalFunction, "twice(x: integer): integer", "Twice.")]
        [TestCase("tab|le.sort({})", SemanticKind.Global, "table", null)]
        [TestCase("class A\n  a: integer = 1\nend\nlocal x = A|.new()", SemanticKind.Type, "A", null)]
        [TestCase("enum E\n  One\n  Two\nend\nprint(E.O|ne)", SemanticKind.Member, "One: E.One", null)]
        public void SaysWhatANameIs(string marked, SemanticKind kind, string signature, string? about)
        {
            SymbolInfo info = Info(marked);
            Assert.That(info.Token.Kind, Is.EqualTo(kind));
            Assert.That(info.Signature, Is.EqualTo(signature));
            Assert.That(info.Documentation, Is.EqualTo(about));
        }

        [TestCase("local a|, b = 1, 2\nprint(b)", SemanticModifiers.Unused)]
        [TestCase("local a| = 1\na = 2\nprint(a)", SemanticModifiers.Reassigned)]
        [TestCase("local a| <const> = 1\nprint(a)", SemanticModifiers.Readonly)]
        [TestCase("local u = spawn { at = Map.marker(1) }\nu:wa|lk(1)", SemanticModifiers.Deprecated)]
        [TestCase("prin|t(1)", SemanticModifiers.Library)]
        public void SaysHowANameIsUsed(string marked, SemanticModifiers modifier)
        {
            Assert.That(Info(marked).Token.Has(modifier), Is.True);
        }

        [Test]
        public void KindsOfEveryVariableAndNoOverlaps()
        {
            CompileResult r = Compile(@"local k <const> = 1
local function f<T>(p: T, ...: any): T
  for i = 1, k do print(i, p, ...) end
  return p
end
class A
  @deprecated(""old"") old: integer = 1
  grow()
    self.old = self.old + k
  end
end
goto out
::out::
A.new():grow()
print(f(1))
");
            Assert.That(r.Diagnostics.Items.Where(d => d.Severity == Lluna.Diagnostics.Severity.Error).Select(d => d.Message), Is.Empty);
            IReadOnlyList<SemanticToken> tokens = SemanticModel.Of(r).Tokens;
            string Of(string name) => tokens.First(t => r.Tree.Source.ToString(t.Span) == name).Kind.ToString();
            Assert.That(new[] { "k", "f", "T", "p", "i", "self", "A", "deprecated", "out", "integer" }.Select(Of), Is.EqualTo(new[]
            {
                "Constant", "LocalFunction", "TypeParameter", "Parameter", "LoopVariable", "Self", "Type", "Attribute", "Label", "BuiltinType",
            }));
            for (int i = 1; i < tokens.Count; i++) Assert.That(tokens[i].Span.Start, Is.GreaterThanOrEqualTo(tokens[i - 1].Span.End));
        }

        [TestCase("local goals = require(\"goals\")\nlocal g = goals.ma|ke(\"a\")", "goals.lluna", "make")]
        [TestCase("local goals = require(\"go|als\")", "goals.lluna", "")]
        [TestCase("local u = spawn { a|t = Map.marker(1) }", "api.d.lluna", "at")]
        [TestCase("local u: Un|it? = nil", "api.d.lluna", "Unit")]
        [TestCase("local x = 1\nprint(x|)", "t.lluna", "x")]
        public void FindsDeclarationsInOtherFiles(string marked, string file, string name)
        {
            int at = At(marked, out string text);
            var declared = LanguageService.DeclarationOf(Compile(text), at);
            Assert.That(declared, Is.Not.Null);
            Assert.That(declared!.Source.Path, Is.EqualTo(file));
            Assert.That(declared.Source.ToString(declared.Name), Is.EqualTo(name));
        }

        [Test]
        public void HoverReachesAssignedFieldsOptionsAndCallsNextToClassesOfModules()
        {
            string Hover(string marked)
            {
                int at = At(marked, out string text);
                CompileResult r = Compile(text);
                return LanguageService.Hover(r, at) + " # " + LanguageService.Documentation(r, at);
            }
            Assert.That(Hover("local u = spawn { cou|nt = 1, at = Map.marker(1) }"), Is.EqualTo("(field) count?: integer # How many."));
            Assert.That(Hover("local goals = require(\"goals\")\nlocal p = Map.mar|ker(1)"), Does.EndWith("# A marker by number."));
            Assert.That(Hover("local goals = require(\"goals\")\nlocal g = goals.ma|ke(\"a\")"), Does.EndWith("# Makes one."));
        }

        [Test]
        public void CompletionSaysKindsDeclarationsAttributesAndWords()
        {
            var c = new LlunaCompiler(new[] { SourceText.FromString("api.d.lluna", Api) }, new Files(), new LlunaOptions { RecordTypes = true });
            List<CompletionItem> Items(string marked)
            {
                int at = At(marked, out string text);
                CompileResult last = c.Compile(SourceText.FromString("t.lluna", text.Replace("u.", "").Replace("@", "")), SourceKind.Lluna);
                return LanguageService.Complete(c, last, text, at).ToList();
            }
            CompletionItem hp = Items("local u = spawn { at = Map.marker(1) }\nu.|").Single(i => i.Label == "hp");
            Assert.That(hp.Semantic, Is.EqualTo(SemanticKind.Property));
            Assert.That(hp.Declared!.Documentation, Is.EqualTo("Hit points."));
            List<CompletionItem> names = Items("local function mine() end\n|");
            Assert.That(names.Single(i => i.Label == "mine").Semantic, Is.EqualTo(SemanticKind.LocalFunction));
            Assert.That(names.Single(i => i.Label == "spawn").Declared!.Documentation, Is.EqualTo("Creates one."));
            Assert.That(names.Select(i => i.Label), Is.SupersetOf(new[] { "match", "continue", "is", "as", "extends" }));
            Assert.That(Items("@|").Select(i => i.Label), Is.EqualTo(new[] { "deprecated", "flags", "record" }));
        }

        [Test]
        public void UsesOfAMemberShareItsDeclaration()
        {
            CompileResult r = Compile("local goals = require(\"goals\")\nlocal a = goals.make(\"a\")\nlocal b = goals.make(\"b\")\nlocal make = 1\nprint(a, b, make)\n");
            SemanticModel m = SemanticModel.Of(r);
            int uses = 0;
            for (int i = 0; i < m.Tokens.Count; i++)
                if (r.Tree.Source.ToString(m.Tokens[i].Span) == "make" && m.DeclarationOf(i)!.Source.Path == "goals.lluna") uses++;
            Assert.That(uses, Is.EqualTo(2));
        }

        [Test]
        public void WorksWithoutTypes()
        {
            var c = new LlunaCompiler(Array.Empty<SourceText>(), null, new LlunaOptions { RecordTypes = true });
            CompileResult r = c.Compile(SourceText.FromString("t.lua", "local a = 1\nlocal function f(b) return a + b end\nprint(f(a).c)\n"), SourceKind.Lua);
            Assert.That(SemanticModel.Of(r).Tokens.Select(t => t.Kind), Does.Contain(SemanticKind.LocalFunction).And.Contain(SemanticKind.Parameter));
        }

        // Tables and classes of the same structure share their types: each keeps its own declaration.
        [TestCase("local goals = require(\"goals\")\nlocal b = {}\n--- Mine.\nfunction b.make(name: string): goals.Goal return goals.make(name) end\nb.ma|ke(\"a\")", "t.lluna", "Mine.")]
        [TestCase("local goals = require(\"goals\")\nlocal b = {}\n--- Mine.\nfunction b.ma|ke(name: string): goals.Goal return goals.make(name) end", "t.lluna", "Mine.")]
        [TestCase("local goals = require(\"goals\")\nlocal b = {}\nfunction b.make(name: string): goals.Goal return goals.make(name) end\ngoals.ma|ke(\"a\")", "goals.lluna", "Makes one.")]
        [TestCase("local p = { x = 1, z = 2 }\nprint(p.|x)", "t.lluna", null)]
        [TestCase("local p = { |x = 1, z = 2 }", "t.lluna", null)]
        [TestCase("local goals = require(\"goals\")\nprint(goals.Goal.ma|x())", "goals.lluna", "The most.")]
        [TestCase("class A\n  --- Makes one.\n  static make(): integer return 1 end\nend\nlocal B = A\nprint(B.ma|ke())", "t.lluna", "Makes one.")]
        [TestCase("local goals = require(\"goals\")\nlocal g = goals.Goal.ne|w()", "goals.lluna", "A goal of the level.")]
        public void EachThingHasItsOwnDeclaration(string marked, string file, string? about)
        {
            SymbolInfo info = Info(marked);
            Assert.That(info.Declared, Is.Not.Null);
            Assert.That(info.Declared!.Source.Path, Is.EqualTo(file));
            Assert.That(info.Documentation, Is.EqualTo(about));
            Assert.That(info.Token.Kind, Is.Not.EqualTo(SemanticKind.Hook));
        }

        [Test]
        public void DeclarationsInsideAScriptHaveTheirNames()
        {
            const string Text = "declare function f(s: integer): Unit\ndeclare global G: Place\n";
            SemanticModel model = SemanticModel.Of(Compile(Text));
            Assert.That(model.Tokens.Select(t => Text.Substring(t.Span.Start, t.Span.Length)), Is.EqualTo(new[] { "f", "s", "integer", "Unit", "G", "Place" }));
        }
    }
}
