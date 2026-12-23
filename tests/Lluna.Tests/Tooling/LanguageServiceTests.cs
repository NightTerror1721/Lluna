using System;
using System.Linq;
using Lluna.Text;
using Lluna.Tooling;
using NUnit.Framework;

namespace Lluna.Tests.Tooling
{
    /// <summary>L7: the editor queries behind the language server.</summary>
    public sealed class LanguageServiceTests
    {
        private const string Source = @"class Unit
  hp: integer = 10
  heal(n: integer)
    self.hp = self.hp + n
  end
end
local u = Unit.new()
local function pick(): Unit? return nil end
local target = pick()
if target then
  print(target.hp)
end
local function twice(x: integer): integer
  return x * 2
end
print(twice(u.hp))
";

        private static LlunaCompiler Compiler() => new LlunaCompiler(Array.Empty<SourceText>(), null, new LlunaOptions { RecordTypes = true });

        private static int At(string text, string marker, int delta = 0) => System.Text.Encoding.UTF8.GetByteCount(text.Substring(0, text.IndexOf(marker, StringComparison.Ordinal))) + delta;

        private static CompileResult Compile(LlunaCompiler c, string text) =>
            c.Compile(SourceText.FromString("t.lluna", text), SourceKind.Lluna);

        [Test]
        public void DocumentationShowsDocCommentsAndDeprecation()
        {
            var api = SourceText.FromString("d.d.lluna", @"--- Number of markers.
--- One per line.
declare function count(): integer
declare global Map: { size: integer }
--- The marker with this id.
@deprecated(""use Map.find"")
declare function Map.marker(n: integer): integer
--- Something alive.
declare class Unit
  --- Hit points.
  hp: integer
  --- Walks to x.
  go(x: integer): void
end
declare function brave(): Unit
");
            var compiler = new LlunaCompiler(new[] { api }, null, new LlunaOptions { RecordTypes = true });
            Assert.That(compiler.DeclarationDiagnostics.Count, Is.EqualTo(0));
            const string text = @"--- Doubles x.
local function twice(x: integer): integer return x * 2 end
---- not a doc
local plain = 1
--- A squad.
class Squad
  --- Joins it.
  join() end
end
local s = Squad.new()
local u = brave()
print(count(), Map.marker(1), twice(plain), u.hp)
u:go(1)
s:join()
";
            CompileResult r = Compile(compiler, text);
            Assert.That(LanguageService.Documentation(r, At(text, "count()", 1)), Is.EqualTo("Number of markers.\nOne per line."));
            Assert.That(LanguageService.Documentation(r, At(text, "marker(1)", 1)), Is.EqualTo("The marker with this id.\n\n@deprecated: use Map.find"));
            Assert.That(LanguageService.Documentation(r, At(text, "twice(plain)", 1)), Is.EqualTo("Doubles x."));
            Assert.That(LanguageService.Documentation(r, At(text, "plain)", 1)), Is.Null);
            Assert.That(LanguageService.Documentation(r, At(text, "hp)", 1)), Is.EqualTo("Hit points."));
            Assert.That(LanguageService.Documentation(r, At(text, "go(1)", 1)), Is.EqualTo("Walks to x."));
            Assert.That(LanguageService.Documentation(r, At(text, "join()\n", 1)), Is.EqualTo("Joins it."));
            Assert.That(LanguageService.Documentation(r, At(text, "Squad.new", 1)), Is.EqualTo("A squad."));
        }

        [Test]
        public void HoverShowsTypesNarrowedWhereTheyAre()
        {
            CompileResult r = Compile(Compiler(), Source);
            Assert.That(r.Diagnostics.Items, Is.Empty);
            Assert.That(LanguageService.Hover(r, At(Source, "target = pick", 1)), Is.EqualTo("local target: Unit?"));
            Assert.That(LanguageService.Hover(r, At(Source, "target.hp", 1)), Is.EqualTo("local target: Unit"));
            Assert.That(LanguageService.Hover(r, At(Source, "hp)\nend", 0)), Is.EqualTo("(field) hp: integer"));
            Assert.That(LanguageService.Hover(r, At(Source, "x * 2")), Is.EqualTo("(parameter) x: integer"));
            Assert.That(LanguageService.Hover(r, At(Source, "twice(u", 1)), Is.EqualTo("local twice: fun(x: integer): integer"));
            Assert.That(LanguageService.Hover(r, At(Source, "print(twice", 1)), Does.StartWith("(global) print: fun("));
            Assert.That(LanguageService.Hover(r, At(Source, "= 10")), Is.Null);
        }

        [Test]
        public void DefinitionAndReferences()
        {
            CompileResult r = Compile(Compiler(), Source);
            int use = At(Source, "twice(u.hp)");
            TextSpan? def = LanguageService.Definition(r, use);
            Assert.That(def?.Start, Is.EqualTo(At(Source, "twice(x")));
            var refs = LanguageService.References(r, use);
            Assert.That(refs.Select(s => s.Start), Is.EqualTo(new[] { At(Source, "twice(x"), use }));
            Assert.That(LanguageService.References(r, At(Source, "print(twice")), Is.Empty); // a free global is not renamed
            Assert.That(LanguageService.Definition(r, At(Source, "print(twice")), Is.Null);
        }

        [Test]
        public void CompletionOfFieldsAndNames()
        {
            LlunaCompiler c = Compiler();
            CompileResult last = Compile(c, Source);
            string text = Source + "u.";
            var fields = LanguageService.Complete(c, last, text, System.Text.Encoding.UTF8.GetByteCount(text));
            Assert.That(fields.Select(f => f.Label), Is.EquivalentTo(new[] { "heal", "hp" }));
            Assert.That(fields.Single(f => f.Label == "hp").Detail, Is.EqualTo("integer"));
            text = Source + "u:h";
            var methods = LanguageService.Complete(c, last, text, System.Text.Encoding.UTF8.GetByteCount(text));
            Assert.That(methods.Select(f => f.Label), Is.EqualTo(new[] { "heal" }));
            text = Source + "string.fo";
            Assert.That(LanguageService.Complete(c, last, text, System.Text.Encoding.UTF8.GetByteCount(text)).Select(f => f.Label),
                Does.Contain("format"));
            text = Source + "tw";
            var names = LanguageService.Complete(c, last, text, System.Text.Encoding.UTF8.GetByteCount(text));
            Assert.That(names.Select(n => n.Label), Does.Contain("twice").And.Contain("local").And.Contain("print").And.Contain("u"));
            Assert.That(names.Single(n => n.Label == "twice").Kind, Is.EqualTo(CompletionKind.Function));
        }

        private static int End(string text) => System.Text.Encoding.UTF8.GetByteCount(text);

        [Test]
        public void ClassNamesAreReferencesAndRenameSafely()
        {
            LlunaCompiler c = Compiler();
            CompileResult r = Compile(c, Source);
            Assert.That(LanguageService.Hover(r, At(Source, "Unit?")), Is.EqualTo("(type) Unit"));
            Assert.That(LanguageService.Definition(r, At(Source, "Unit?"))?.Start, Is.EqualTo(At(Source, "Unit\n")));
            var refs = LanguageService.References(r, At(Source, "Unit.new"));
            Assert.That(refs.Select(s => s.Start), Is.EqualTo(new[] { At(Source, "Unit\n"), At(Source, "Unit.new"), At(Source, "Unit?") }));
            var spans = LanguageService.Rename(c, r, At(Source, "Unit?"), "Soldier", out string error);
            Assert.That(error, Is.Empty);
            Assert.That(spans!.Count, Is.EqualTo(3));
            Assert.That(LanguageService.Hover(r, At(Source, "heal(n", 1) + 6), Is.Null.Or.Not.Contains("(type)"));
        }

        [Test]
        public void RenameRefusesImplicitSelfAndNamesThatWouldCollide()
        {
            LlunaCompiler c = Compiler();
            CompileResult r = Compile(c, Source);
            Assert.That(LanguageService.Rename(c, r, At(Source, "self.hp ="), "me", out string error), Is.Null);
            Assert.That(error, Does.Contain("implicit"));
            Assert.That(LanguageService.References(r, At(Source, "self.hp ="), includeDeclaration: false).Count, Is.EqualTo(2));
            const string text = "local a = 1\nlocal b = 2\nprint(a, b)\n";
            CompileResult t = Compile(c, text);
            Assert.That(LanguageService.Rename(c, t, At(text, "a = 1"), "b", out error), Is.Null);
            Assert.That(error, Does.Contain("would change"));
            const string inner = "local b = 1\ndo\n  local a = 2\n  print(a, b)\nend\n";
            Assert.That(LanguageService.Rename(c, Compile(c, inner), At(inner, "a = 2"), "b", out error), Is.Null);
            Assert.That(LanguageService.Rename(c, t, At(text, "a = 1"), "c", out error)!.Count, Is.EqualTo(2));
        }

        [Test]
        public void RenameRefusesPatternNamesAndCompletionFollowsOptionalChains()
        {
            LlunaCompiler c = Compiler();
            const string text = "local p: { x: integer, y: integer }? = { x = 1, y = 2 }\nlocal { x, y } = p!\nprint(x, y)\n";
            CompileResult r = Compile(c, text);
            Assert.That(LanguageService.Rename(c, r, At(text, "x, y)"), "z", out string error), Is.Null);
            Assert.That(error, Does.Contain("pattern"));
            foreach (string more in new[] { "p?.", "p?:", "p?.x." })
            {
                string typed = text + more;
                var labels = LanguageService.Complete(c, r, typed, End(typed)).Select(i => i.Label).ToList();
                if (more == "p?.") Assert.That(labels, Does.Contain("x").And.Contain("y"));
                else if (more == "p?:") Assert.That(labels, Is.Empty);
                else Assert.That(labels, Is.Empty.Or.Not.Contain("x"));
            }
        }

        [Test]
        public void CompletionFollowsScopes()
        {
            LlunaCompiler c = Compiler();
            const string text = "local v = 'x'\ndo\n  local v = { hp = 1 }\n  local inner = 2\nend\nlocal function f(p: integer)\nend\n";
            CompileResult last = Compile(c, text);
            string dot = text + "v.";
            Assert.That(LanguageService.Complete(c, last, dot, End(dot)).Select(i => i.Label), Does.Not.Contain("hp").And.Contain("upper"));
            string names = text + "i";
            var labels = LanguageService.Complete(c, last, names, End(names)).Select(i => i.Label).ToList();
            Assert.That(labels, Does.Contain("v").And.Contain("f").And.Not.Contain("inner").And.Not.Contain("p"));
            // typing inside a block: the last good text is shorter, its names still count
            const string body = "local function g(unit: { hp: integer })\n  \nend\n";
            CompileResult good = Compile(c, body);
            string typed = body.Insert(body.IndexOf("  \n", StringComparison.Ordinal) + 2, "unit.");
            Assert.That(LanguageService.Complete(c, good, typed, At(typed, "unit.", 5)).Select(i => i.Label), Is.EqualTo(new[] { "hp" }));
        }

        [Test]
        public void CompletionOfHostIntersectionsMethodsAndPathsThatAreNotVariables()
        {
            var c = new LlunaCompiler(new[] { SourceText.FromString("h.d.lluna", "declare global both: { a: integer } & { b: integer }\n") }, null,
                new LlunaOptions { RecordTypes = true });
            Assert.That(LanguageService.Complete(c, null, "both.", 5).Select(i => i.Label), Is.EqualTo(new[] { "a", "b" }));
            LlunaCompiler plain = Compiler();
            CompileResult last = Compile(plain, Source);
            string text = Source + "u:heal.";
            Assert.That(LanguageService.Complete(plain, last, text, End(text)), Is.Empty);
            text = Source + "pick().";
            Assert.That(LanguageService.Complete(plain, last, text, End(text)), Is.Empty);
            const string call = "local s = 'x'\nlocal u = { heal = function(self: any, n: integer) end }\nu:heal(1)\n";
            CompileResult r = Compile(plain, call);
            Assert.That(LanguageService.Hover(r, At(call, "heal(1")), Does.StartWith("(method) heal: fun("));
            text = call + "s:";
            Assert.That(LanguageService.Complete(plain, r, text, End(text)).Select(i => i.Label), Does.Contain("upper"));
        }
    }
}
