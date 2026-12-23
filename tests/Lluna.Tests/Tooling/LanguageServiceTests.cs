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
    }
}
