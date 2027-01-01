using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Lluna.Cli.Lsp;
using NUnit.Framework;

namespace Lluna.Tests.Tooling
{
    /// <summary>L7: <c>lluna lsp</c> over in-memory streams.</summary>
    public sealed class LspServerTests
    {
        private static byte[] Frame(params string[] messages)
        {
            var sb = new MemoryStream();
            foreach (string m in messages)
            {
                byte[] body = Encoding.UTF8.GetBytes(m);
                byte[] header = Encoding.ASCII.GetBytes("Content-Length: " + body.Length + "\r\n\r\n");
                sb.Write(header, 0, header.Length);
                sb.Write(body, 0, body.Length);
            }
            return sb.ToArray();
        }

        private static List<JsonElement> Read(byte[] output)
        {
            var list = new List<JsonElement>();
            string all = Encoding.UTF8.GetString(output);
            int at = 0;
            while (at < all.Length)
            {
                int colon = all.IndexOf(':', at), end = all.IndexOf("\r\n\r\n", at, System.StringComparison.Ordinal);
                int length = int.Parse(all.Substring(colon + 1, end - colon - 1).Trim());
                byte[] bytes = Encoding.UTF8.GetBytes(all);
                int start = Encoding.UTF8.GetByteCount(all.Substring(0, end + 4));
                string body = Encoding.UTF8.GetString(bytes, start, length);
                list.Add(JsonDocument.Parse(body).RootElement.Clone());
                at = end + 4 + body.Length;
            }
            return list;
        }

        [Test]
        public void ServesDiagnosticsHoverRenameAndCompletion()
        {
            const string uri = "file:///work/a.lluna";
            string text = "local s = 'ñ'\\nlocal n: integer = 1\\nprint(n + s)\\nstring.";
            byte[] input = Frame(
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"capabilities\":{}}}",
                "{\"jsonrpc\":\"2.0\",\"method\":\"initialized\",\"params\":{}}",
                "{\"jsonrpc\":\"2.0\",\"method\":\"textDocument/didOpen\",\"params\":{\"textDocument\":{\"uri\":\"" + uri + "\",\"languageId\":\"lluna\",\"version\":1,\"text\":\"local s = 'ñ'\\nlocal n: integer = 1\\nprint(n + s)\\n\"}}}",
                "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"textDocument/hover\",\"params\":{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":2,\"character\":6}}}",
                "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"textDocument/rename\",\"params\":{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":1,\"character\":6},\"newName\":\"count\"}}",
                "{\"jsonrpc\":\"2.0\",\"method\":\"textDocument/didChange\",\"params\":{\"textDocument\":{\"uri\":\"" + uri + "\",\"version\":2},\"contentChanges\":[{\"text\":\"" + text + "\"}]}}",
                "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"textDocument/completion\",\"params\":{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":3,\"character\":7}}}",
                "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"textDocument/rename\",\"params\":{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":1,\"character\":6},\"newName\":\"end\"}}",
                "{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"shutdown\"}",
                "{\"jsonrpc\":\"2.0\",\"method\":\"exit\"}");
            var output = new MemoryStream();
            int code = new LspServer(new MemoryStream(input), output).Run();
            Assert.That(code, Is.EqualTo(0));
            List<JsonElement> messages = Read(output.ToArray());
            JsonElement Response(int id) => messages.Single(m => m.TryGetProperty("id", out JsonElement i) && i.GetInt32() == id);

            Assert.That(Response(1).GetProperty("result").GetProperty("capabilities").GetProperty("hoverProvider").GetBoolean(), Is.True);
            JsonElement first = messages.First(m => m.TryGetProperty("method", out JsonElement mm) && mm.GetString() == "textDocument/publishDiagnostics");
            JsonElement diag = first.GetProperty("params").GetProperty("diagnostics")[0];
            Assert.That(diag.GetProperty("code").GetString(), Is.EqualTo("LN2009"));
            Assert.That(diag.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32(), Is.EqualTo(2));
            Assert.That(Response(2).GetProperty("result").GetProperty("contents").GetProperty("value").GetString(), Does.Contain("local n: integer"));
            JsonElement edits = Response(3).GetProperty("result").GetProperty("changes").GetProperty(uri);
            Assert.That(edits.GetArrayLength(), Is.EqualTo(2));
            Assert.That(edits[1].GetProperty("range").GetProperty("start").GetProperty("character").GetInt32(), Is.EqualTo(6));
            var labels = Response(4).GetProperty("result").EnumerateArray().Select(i => i.GetProperty("label").GetString()).ToList();
            Assert.That(labels, Does.Contain("format"));
            Assert.That(Response(5).GetProperty("error").GetProperty("code").GetInt32(), Is.EqualTo(-32602));
        }

        [Test]
        public void ServesSemanticTokensAndDefinitionsInOtherFiles()
        {
            string dir = Path.Combine(Path.GetTempPath(), "lluna-lsp-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "goals.lluna"), "local goals = {}\n--- Makes ñ.\nfunction goals.make(n: integer): integer return n end\nreturn goals\n");
                string uri = new System.Uri(Path.Combine(dir, "a.lluna")).AbsoluteUri;
                string root = JsonSerializer.Serialize(dir);
                byte[] input = Frame(
                    "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"capabilities\":{},\"initializationOptions\":{\"paths\":[" + root + "]}}}",
                    "{\"jsonrpc\":\"2.0\",\"method\":\"textDocument/didOpen\",\"params\":{\"textDocument\":{\"uri\":\"" + uri + "\",\"languageId\":\"lluna\",\"version\":1,\"text\":\"local goals = require('goals')\\nlocal s = 'ñ' local n = goals.make(1)\\n\"}}}",
                    "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"textDocument/semanticTokens/full\",\"params\":{\"textDocument\":{\"uri\":\"" + uri + "\"}}}",
                    "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"textDocument/definition\",\"params\":{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":1,\"character\":32}}}",
                    "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"textDocument/hover\",\"params\":{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":1,\"character\":32}}}",
                    "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"shutdown\"}",
                    "{\"jsonrpc\":\"2.0\",\"method\":\"exit\"}");
                var output = new MemoryStream();
                new LspServer(new MemoryStream(input), output).Run();
                List<JsonElement> messages = Read(output.ToArray());
                JsonElement Result(int id) => messages.Single(m => m.TryGetProperty("id", out JsonElement i) && i.GetInt32() == id).GetProperty("result");

                JsonElement legend = Result(1).GetProperty("capabilities").GetProperty("semanticTokensProvider").GetProperty("legend");
                string[] types = legend.GetProperty("tokenTypes").EnumerateArray().Select(t => t.GetString()!).ToArray();
                int[] data = Result(2).GetProperty("data").EnumerateArray().Select(d => d.GetInt32()).ToArray();
                Assert.That(data.Length % 5, Is.EqualTo(0));
                int line = 0, character = 0;
                var seen = new List<string>();
                for (int i = 0; i < data.Length; i += 5)
                {
                    line += data[i];
                    character = data[i] == 0 ? character + data[i + 1] : data[i + 1];
                    seen.Add(line + ":" + character + "+" + data[i + 2] + " " + types[data[i + 3]]);
                }
                Assert.That(seen, Does.Contain("0:6+5 namespace").And.Contain("1:20+1 variable").And.Contain("1:30+4 method"));
                Assert.That(Result(3).GetProperty("uri").GetString(), Does.EndWith("/goals.lluna"));
                Assert.That(Result(3).GetProperty("range").GetProperty("start").GetProperty("line").GetInt32(), Is.EqualTo(2));
                Assert.That(Result(4).GetProperty("contents").GetProperty("value").GetString(), Does.Contain("(method) make(n: integer): integer").And.Contain("Makes ñ."));
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Test]
        public void PositionsCountUtf16()
        {
            const string text = "a = 'ñ😀'\nb";
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            int b = Positions.Offset(text, 1, 0);
            Assert.That(bytes[b], Is.EqualTo((byte)'b'));
            Assert.That(Positions.LineCharacter(bytes, text, b), Is.EqualTo((1, 0)));
            int quote = bytes.Length - 3; // the closing quote
            Assert.That(Positions.LineCharacter(bytes, text, quote), Is.EqualTo((0, 8)));
            Assert.That(Positions.Offset(text, 0, 8), Is.EqualTo(quote));
        }

        [Test]
        public void StartsAsAnEditorStartsItAndReadsWindowsUris()
        {
            Assert.That(Lluna.Cli.Program.IsLsp(new[] { "lsp" }), Is.True);
            Assert.That(Lluna.Cli.Program.IsLsp(new[] { "lsp", "--stdio" }), Is.True); // vscode-languageclient adds it
            Assert.That(Lluna.Cli.Program.IsLsp(new[] { "lsp", "x" }), Is.False);
            char sep = Path.DirectorySeparatorChar;
            Assert.That(LspServer.PathOf("file:///d%3A/Game/Scripts/a.lluna"), Is.EqualTo("d:" + sep + "Game" + sep + "Scripts" + sep + "a.lluna"));
            Assert.That(LspServer.PathOf("file:///c:/My%20Game/a.lluna"), Is.EqualTo("c:" + sep + "My Game" + sep + "a.lluna"));
            Assert.That(LspServer.PathOf("file:///work/a.lluna"), Is.EqualTo(sep + "work" + sep + "a.lluna"));
        }

        [Test]
        public void SurvivesBadMessagesAndSeesUnsavedModules()
        {
            string dir = Path.Combine(Path.GetTempPath(), "lluna-lsp-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "b.lluna"), "return { n = 1 }\n");
                string root = new System.Uri(dir + Path.DirectorySeparatorChar).AbsoluteUri;
                string a = root + "a.lluna", b = root + "b.lluna";
                byte[] input = Frame(
                    "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"rootUri\":\"" + root + "\",\"capabilities\":{}}}",
                    "{not json",
                    "{\"jsonrpc\":\"2.0\",\"method\":\"textDocument/didOpen\",\"params\":{}}",
                    "{\"jsonrpc\":\"2.0\",\"method\":\"textDocument/didOpen\",\"params\":{\"textDocument\":{\"uri\":\"" + a + "\",\"languageId\":\"lluna\",\"version\":1,\"text\":\"local b = require('b')\\nlocal x = 1\\nprint(b.n, x)\\n\"}}}",
                    "{\"jsonrpc\":\"2.0\",\"method\":\"textDocument/didOpen\",\"params\":{\"textDocument\":{\"uri\":\"" + b + "\",\"languageId\":\"lluna\",\"version\":1,\"text\":\"return { m = 1 }\\n\"}}}",
                    "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"textDocument/references\",\"params\":{\"textDocument\":{\"uri\":\"" + a + "\"},\"position\":{\"line\":2,\"character\":12},\"context\":{\"includeDeclaration\":false}}}",
                    "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"shutdown\"}",
                    "{\"jsonrpc\":\"2.0\",\"method\":\"exit\"}");
                var output = new MemoryStream();
                Assert.That(new LspServer(new MemoryStream(input), output).Run(), Is.EqualTo(0));
                List<JsonElement> messages = Read(output.ToArray());
                Assert.That(messages.Any(m => m.TryGetProperty("error", out JsonElement e) && e.GetProperty("code").GetInt32() == -32700), Is.True);
                List<JsonElement> forA = messages.Where(m => m.TryGetProperty("method", out JsonElement mm) && mm.GetString() == "textDocument/publishDiagnostics" &&
                                                             m.GetProperty("params").GetProperty("uri").GetString() == a).ToList();
                Assert.That(forA.Count, Is.EqualTo(2)); // opened, then again when b was opened with other text
                Assert.That(forA[0].GetProperty("params").GetProperty("diagnostics").GetArrayLength(), Is.EqualTo(0));
                Assert.That(forA[1].GetProperty("params").GetProperty("diagnostics").GetArrayLength(), Is.GreaterThan(0));
                JsonElement refs = messages.Single(m => m.TryGetProperty("id", out JsonElement i) && i.ValueKind == JsonValueKind.Number && i.GetInt32() == 2)
                    .GetProperty("result");
                Assert.That(refs.GetArrayLength(), Is.EqualTo(1)); // the use of x, without its declaration
                Assert.That(refs[0].GetProperty("range").GetProperty("start").GetProperty("line").GetInt32(), Is.EqualTo(2));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
