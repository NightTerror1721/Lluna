using System.Collections.Generic;
using System.IO;
using System.Linq;
using Lluna.Diagnostics;
using Lluna.Emit;
using Lluna.Syntax;
using Lluna.Text;
using NUnit.Framework;

namespace Lluna.Tests.Syntax
{
    /// <summary>Plan §8 L1 and P1: Lua's own test suite parses without diagnostics and round-trips byte for byte.</summary>
    public sealed class LuaTestSuiteTests
    {
        public static IEnumerable<string> Files() =>
            Directory.GetFiles(Path.Combine(RepoPaths.Root, "tests", "lua-testes"), "*.lua")
                .Select(Path.GetFileName)
                .OrderBy(n => n, System.StringComparer.Ordinal)!;

        [TestCaseSource(nameof(Files))]
        public void ParsesAsLuaAndRoundTrips(string file) => Check(file, SourceKind.Lua);

        [TestCaseSource(nameof(Files))]
        public void ParsesAsLlunaAndRoundTrips(string file) => Check(file, SourceKind.Lluna);

        private static void Check(string file, SourceKind kind)
        {
            byte[] bytes = File.ReadAllBytes(Path.Combine(RepoPaths.Root, "tests", "lua-testes", file));
            var source = new SourceText(file, bytes);
            var diagnostics = new DiagnosticBag();
            SyntaxTree tree = Parser.Parse(source, kind, diagnostics);
            byte[]? output = Emitter.Emit(tree, diagnostics);
            Assert.That(diagnostics.Items.Select(d => d.Format(source)), Is.Empty);
            Assert.That(tree.Erasures, Is.Empty);
            Assert.That(output, Is.EqualTo(bytes));
        }
    }
}
