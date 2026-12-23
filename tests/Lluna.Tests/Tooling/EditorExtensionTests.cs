using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Lluna.Tests.Tooling
{
    /// <summary>L7: the VS Code extension's files are well formed and in step with the compiler.</summary>
    public sealed class EditorExtensionTests
    {
        private static string Folder => Path.Combine(RepoPaths.Root, "editors", "vscode");

        private static JsonElement Json(string name) => JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, name))).RootElement;

        [Test]
        public void ManifestMatchesTheCompilerVersionAndNamesItsFiles()
        {
            JsonElement package = Json("package.json");
            Assert.That(package.GetProperty("version").GetString(), Is.EqualTo(LlunaInfo.Version));
            JsonElement grammar = package.GetProperty("contributes").GetProperty("grammars")[0];
            Assert.That(File.Exists(Path.Combine(Folder, grammar.GetProperty("path").GetString()!)), Is.True);
            Assert.That(File.Exists(Path.Combine(Folder, package.GetProperty("main").GetString()!)), Is.True);
            Assert.That(Json("language-configuration.json").GetProperty("comments").GetProperty("lineComment").GetString(), Is.EqualTo("--"));
        }

        [Test]
        public void GrammarCoversTheLlunaWords()
        {
            string text = File.ReadAllText(Path.Combine(Folder, "syntaxes", "lluna.tmLanguage.json"));
            Assert.That(Json("syntaxes/lluna.tmLanguage.json").GetProperty("scopeName").GetString(), Is.EqualTo("source.lluna"));
            foreach (string word in new[] { "class", "enum", "interface", "export", "declare", "extends", "implements", "abstract", "private",
                                            "readonly", "override", "distinct", "opaque", "typeof", "keyof", "integer", "strictIndex", "lluna-ignore",
                                            "continue", "match", "when", "range", "string.interpolated" })
                Assert.That(Regex.IsMatch(text, @"\b" + Regex.Escape(word) + @"\b"), Is.True, word);
        }
    }
}
