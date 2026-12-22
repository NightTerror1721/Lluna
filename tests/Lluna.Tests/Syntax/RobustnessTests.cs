using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using Lluna.Diagnostics;
using Lluna.Syntax;
using Lluna.Text;
using NUnit.Framework;

namespace Lluna.Tests.Syntax
{
    public sealed class RobustnessTests
    {
        private static readonly string[] Vocabulary =
        {
            "local", "function", "end", "if", "then", "else", "elseif", "for", "in", "do", "while", "repeat", "until",
            "return", "break", "goto", "::", "global", "type", "interface", "class", "enum", "declare", "export", "as",
            "is", "fun", "x", "y", "T", "1", "2.5", "'s'", "[[l]]", "(", ")", "{", "}", "[", "]", "<", ">", ">>", "=",
            "==", ",", ";", ":", ".", "..", "...", "+", "-", "*", "/", "^", "#", "!", "?", "@", "|", "&", "~", "not",
            "and", "or", "nil", "true", "\n", "--c\n", "--[[ ]]", "[=", "\"", "\\",
        };

        /// <summary>Plan §8: random token streams must never crash or hang the parser.</summary>
        [Test]
        public void RandomTokenStreamsDoNotCrash()
        {
            var random = new Random(1234);
            var sb = new StringBuilder();
            for (int n = 0; n < 3000; n++)
            {
                sb.Clear();
                int length = random.Next(1, 60);
                for (int i = 0; i < length; i++)
                    sb.Append(Vocabulary[random.Next(Vocabulary.Length)]).Append(random.Next(4) == 0 ? "" : " ");
                foreach (SourceKind kind in new[] { SourceKind.Lua, SourceKind.Lluna, SourceKind.Declarations })
                {
                    var source = SourceText.FromString("fuzz", sb.ToString());
                    Assert.DoesNotThrow(() => new LlunaCompiler().Compile(source, kind), sb.ToString());
                }
            }
        }

        /// <summary>Plan §5.8 probe (reported, not asserted: CI machines vary). Target: lex + parse 1,000 lines &lt; 1 ms.</summary>
        [Test]
        public void ParsePerformanceProbe()
        {
            string dir = Path.Combine(RepoPaths.Root, "tests", "lua-testes");
            SourceText[] files = Array.ConvertAll(Directory.GetFiles(dir, "*.lua"), f => new SourceText(f, File.ReadAllBytes(f)));
            long lines = 0;
            foreach (SourceText f in files) lines += f.LineCount;
            for (int i = 0; i < 5; i++)
                foreach (SourceText f in files) Parser.Parse(f, SourceKind.Lluna, new DiagnosticBag()); // warm up (tiered JIT)
            const int runs = 10;
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < runs; i++)
                foreach (SourceText f in files) Parser.Parse(f, SourceKind.Lluna, new DiagnosticBag());
            double msPer1000 = sw.Elapsed.TotalMilliseconds / runs / lines * 1000.0;
            TestContext.Out.WriteLine("lex+parse: " + msPer1000.ToString("F3") + " ms per 1,000 lines (" + lines + " lines)");
            Assert.Pass();
        }

        /// <summary>Plan §5.8 probe (reported, not asserted). Target: check + emit 1,000 lines &lt; 5 ms.</summary>
        [Test]
        public void CheckPerformanceProbe()
        {
            string dir = Path.Combine(RepoPaths.Root, "tests", "lua-testes");
            string[] paths = Directory.GetFiles(dir, "*.lua");
            var files = new SourceText[paths.Length];
            long lines = 0;
            for (int i = 0; i < paths.Length; i++)
            {
                string text = File.ReadAllText(paths[i], System.Text.Encoding.Latin1);
                if (text.StartsWith("#", StringComparison.Ordinal)) text = "--" + text;
                files[i] = SourceText.FromString(paths[i], "--!nonstrict\n" + text);
                lines += files[i].LineCount;
            }
            var compiler = new LlunaCompiler();
            for (int i = 0; i < 3; i++)
                foreach (SourceText f in files) compiler.Compile(f, SourceKind.Lluna);
            const int runs = 5;
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < runs; i++)
                foreach (SourceText f in files) compiler.Compile(f, SourceKind.Lluna);
            double msPer1000 = sw.Elapsed.TotalMilliseconds / runs / lines * 1000.0;
            TestContext.Out.WriteLine("parse+bind+check+emit: " + msPer1000.ToString("F3") + " ms per 1,000 lines (" + lines + " lines)");
            Assert.Pass();
        }
    }
}
