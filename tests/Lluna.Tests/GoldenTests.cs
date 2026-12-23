using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Lluna.Text;
using NUnit.Framework;

namespace Lluna.Tests
{
    /// <summary>
    /// tests/golden: <c>name.lluna</c> → <c>name.expected.lua</c> (when there is output) + <c>name.expected.diag</c>.
    /// Set LLUNA_UPDATE_GOLDEN=1 to rewrite the expected files, then review the diff.
    /// </summary>
    public sealed class GoldenTests
    {
        private static string Dir => Path.Combine(RepoPaths.Root, "tests", "golden");

        public static IEnumerable<string> Cases() =>
            Directory.GetFiles(Dir, "*.lluna").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal)!;

        [TestCaseSource(nameof(Cases))]
        public void Golden(string file)
        {
            string path = Path.Combine(Dir, file);
            byte[] bytes = File.ReadAllBytes(path);
            var source = new SourceText(file, bytes);
            CompileResult result = new LlunaCompiler().Compile(source, LlunaCompiler.KindOf(file));
            string baseName = file.Substring(0, file.Length - ".lluna".Length);
            string luaPath = Path.Combine(Dir, baseName + ".expected.lua");
            string diagPath = Path.Combine(Dir, baseName + ".expected.diag");
            string diag = string.Join("\n", result.Diagnostics.Items.Select(d => d.Format(source))) + "\n";
            bool update = Environment.GetEnvironmentVariable("LLUNA_UPDATE_GOLDEN") == "1";
            if (update)
            {
                File.WriteAllText(diagPath, diag);
                if (result.Output != null) File.WriteAllBytes(luaPath, result.Output);
                else if (File.Exists(luaPath)) File.Delete(luaPath);
            }
            Assert.That(diag, Is.EqualTo(File.ReadAllText(diagPath)), "diagnostics");
            Assert.That(result.Output != null, Is.EqualTo(File.Exists(luaPath)), "output exists");
            if (result.Output == null) return;
            Assert.That(Encoding.UTF8.GetString(result.Output), Is.EqualTo(File.ReadAllText(luaPath)), "output");
            if (result.Tree.Lowerings.Count == 0) AssertLinesPreserved(bytes, result.Output);
            else AssertSameLineBreaks(bytes, result.Output); // classes, enums and 'is' write code on their own lines
        }

        /// <summary>P3 for lowered files: the same line breaks, in the same order.</summary>
        private static void AssertSameLineBreaks(byte[] source, byte[] output)
        {
            static string Breaks(byte[] b) => new string(b.Where(c => c == '\n' || c == '\r').Select(c => (char)c).ToArray());
            Assert.That(Breaks(output), Is.EqualTo(Breaks(source)), "line breaks");
        }

        /// <summary>P3: same line breaks; every output byte is the source byte or a blank.</summary>
        private static void AssertLinesPreserved(byte[] source, byte[] output)
        {
            Assert.That(output.Length, Is.EqualTo(source.Length));
            for (int i = 0; i < source.Length; i++)
            {
                bool newline = source[i] == '\n' || source[i] == '\r';
                if (newline)
                    Assert.That(output[i], Is.EqualTo(source[i]), "line break at byte " + i);
                else if (output[i] != source[i])
                    Assert.That(output[i], Is.EqualTo((byte)' '), "byte " + i);
            }
        }
    }
}
