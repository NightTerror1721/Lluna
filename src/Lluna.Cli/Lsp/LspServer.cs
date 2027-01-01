#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Lluna.Checking;
using Lluna.Diagnostics;
using Lluna.Modules;
using Lluna.Syntax;
using Lluna.Text;
using Lluna.Tooling;

namespace Lluna.Cli.Lsp
{
    /// <summary>
    /// <c>lluna lsp</c>: a Language Server Protocol server over stdin/stdout (plan §6.5). Full-text sync; diagnostics,
    /// hover, definition, references, rename, completion and semantic tokens for <c>.lluna</c>, <c>.d.lluna</c> and <c>.lua</c> files.
    /// <c>initializationOptions</c>: <c>declarations</c> (host <c>.d.lluna</c> paths), <c>paths</c> (require roots;
    /// default the workspace folder), <c>lints</c> (generic lints).
    /// </summary>
    public sealed class LspServer
    {
        private readonly Stream _in;
        private readonly Stream _out;
        private readonly Dictionary<string, Document> _documents = new Dictionary<string, Document>(StringComparer.Ordinal);
        private LlunaCompiler _compiler = new LlunaCompiler(Array.Empty<SourceText>(), null, new LlunaOptions { RecordTypes = true });
        private bool _shutdown;

        private sealed class Document
        {
            public Document(string uri, string path) { Uri = uri; Path = path; }

            public readonly string Uri;
            public readonly string Path;
            public string Text = "";
            public byte[] Bytes = Array.Empty<byte>();
            public CompileResult? Result;
            public CompileResult? LastGood; // last result without syntax errors (completion while typing)
        }

        public LspServer(Stream input, Stream output)
        {
            _in = input;
            _out = output;
        }

        /// <summary>Serves until <c>exit</c>; 0 when <c>shutdown</c> came first (the protocol's rule), else 1.</summary>
        public int Run()
        {
            while (true)
            {
                byte[]? message = ReadMessage();
                if (message == null) return 1; // the client went away
                JsonDocument json;
                try { json = JsonDocument.Parse(message); }
                catch (JsonException e)
                {
                    ErrorWithoutId(-32700, "Parse error: " + e.Message);
                    continue;
                }
                using (json)
                {
                    JsonElement root = json.RootElement;
                    string method = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("method", out JsonElement m) &&
                                    m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : "";
                    JsonElement id = default;
                    bool isRequest = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("id", out id);
                    JsonElement p = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("params", out JsonElement pe) ? pe : default;
                    if (method == "exit") return _shutdown ? 0 : 1;
                    // One bad message (a module locked by another program, a malformed request, a lone surrogate) must not
                    // stop the server: a request gets an error, a notification a log line.
                    try
                    {
                        if (isRequest) Request(method, p, id);
                        else Notification(method, p);
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        if (isRequest) Error(id, -32603, e.Message);
                        else LogMessage(1, "lluna: " + method + ": " + e.Message);
                    }
                }
            }
        }

        // ------------------------------------------------------------------ dispatch

        private void Notification(string method, JsonElement p)
        {
            switch (method)
            {
                case "textDocument/didOpen":
                {
                    JsonElement doc = p.GetProperty("textDocument");
                    string uri = doc.GetProperty("uri").GetString()!;
                    var d = new Document(uri, PathOf(uri));
                    _documents[uri] = d;
                    Update(d, doc.GetProperty("text").GetString() ?? "");
                    break;
                }
                case "textDocument/didChange":
                {
                    string uri = p.GetProperty("textDocument").GetProperty("uri").GetString()!;
                    if (!_documents.TryGetValue(uri, out Document? d)) break;
                    string? text = null;
                    foreach (JsonElement change in p.GetProperty("contentChanges").EnumerateArray())
                        text = change.GetProperty("text").GetString(); // full sync: the last change is the whole text
                    if (text != null) Update(d, text);
                    break;
                }
                case "textDocument/didClose":
                {
                    string uri = p.GetProperty("textDocument").GetProperty("uri").GetString()!;
                    _documents.Remove(uri);
                    Publish(uri, null, Array.Empty<byte>(), "");
                    break;
                }
            }
        }

        private void Request(string method, JsonElement p, JsonElement id)
        {
            switch (method)
            {
                case "initialize":
                    Initialize(p);
                    Respond(id, w =>
                    {
                        w.WriteStartObject();
                        w.WriteStartObject("capabilities");
                        w.WriteNumber("textDocumentSync", 1);
                        w.WriteBoolean("hoverProvider", true);
                        w.WriteBoolean("definitionProvider", true);
                        w.WriteBoolean("referencesProvider", true);
                        w.WriteBoolean("renameProvider", true);
                        w.WriteStartObject("semanticTokensProvider");
                        w.WriteStartObject("legend");
                        w.WriteStartArray("tokenTypes");
                        foreach (string t in TokenTypes) w.WriteStringValue(t);
                        w.WriteEndArray();
                        w.WriteStartArray("tokenModifiers");
                        foreach (string t in TokenModifiers) w.WriteStringValue(t);
                        w.WriteEndArray();
                        w.WriteEndObject();
                        w.WriteBoolean("full", true);
                        w.WriteEndObject();
                        w.WriteStartObject("completionProvider");
                        w.WriteStartArray("triggerCharacters");
                        w.WriteStringValue(".");
                        w.WriteStringValue(":");
                        w.WriteEndArray();
                        w.WriteEndObject();
                        w.WriteEndObject();
                        w.WriteStartObject("serverInfo");
                        w.WriteString("name", "lluna");
                        w.WriteString("version", LlunaInfo.Version);
                        w.WriteEndObject();
                        w.WriteEndObject();
                    });
                    return;
                case "shutdown":
                    _shutdown = true;
                    Respond(id, w => w.WriteNullValue());
                    return;
                case "textDocument/hover":
                {
                    if (!At(p, out Document? d, out int offset) || d!.Result == null) { Respond(id, w => w.WriteNullValue()); return; }
                    SymbolInfo? info = SemanticModel.Of(d.Result).InfoAt(offset);
                    string? text = info != null && info.Token.Kind != SemanticKind.Unknown && info.Signature != info.Name
                        ? (info.Token.Kind == SemanticKind.Local || info.Token.Kind == SemanticKind.Constant ? "local " : "(" + Word(info.Token.Kind) + ") ") + info.Signature
                        : LanguageService.Hover(d.Result, offset);
                    string? doc = LanguageService.Documentation(d.Result, offset);
                    Respond(id, w =>
                    {
                        if (text == null && doc == null) { w.WriteNullValue(); return; }
                        w.WriteStartObject();
                        w.WriteStartObject("contents");
                        w.WriteString("kind", "markdown");
                        string code = text == null ? "" : "```lluna\n" + text + "\n```";
                        w.WriteString("value", doc == null ? code : code.Length == 0 ? doc : code + "\n\n---\n\n" + doc);
                        w.WriteEndObject();
                        w.WriteEndObject();
                    });
                    return;
                }
                case "textDocument/definition":
                {
                    DeclaredAt? at = At(p, out Document? d, out int offset) && d!.Result != null ? LanguageService.DeclarationOf(d.Result, offset) : null;
                    if (at != null && !ReferenceEquals(at.Source, d!.Result!.Tree.Source) && !File.Exists(at.Source.Path)) at = null; // the bundled library
                    Respond(id, w =>
                    {
                        if (at == null) w.WriteNullValue();
                        else if (ReferenceEquals(at.Source, d!.Result!.Tree.Source)) Location(w, d, at.Name);
                        else
                        {
                            byte[] bytes = at.Source.Bytes.ToArray();
                            w.WriteStartObject();
                            w.WriteString("uri", new Uri(Path.GetFullPath(at.Source.Path)).AbsoluteUri);
                            Range(w, bytes, Encoding.UTF8.GetString(bytes), at.Name);
                            w.WriteEndObject();
                        }
                    });
                    return;
                }
                case "textDocument/semanticTokens/full":
                {
                    string uri = p.GetProperty("textDocument").GetProperty("uri").GetString()!;
                    _documents.TryGetValue(uri, out Document? d);
                    Respond(id, w =>
                    {
                        w.WriteStartObject();
                        w.WriteStartArray("data");
                        if (d?.Result != null) Tokens(w, d);
                        w.WriteEndArray();
                        w.WriteEndObject();
                    });
                    return;
                }
                case "textDocument/references":
                {
                    bool withDeclaration = !p.TryGetProperty("context", out JsonElement ctx) ||
                                           !ctx.TryGetProperty("includeDeclaration", out JsonElement inc) || inc.GetBoolean();
                    IReadOnlyList<TextSpan> spans = At(p, out Document? d, out int offset) && d!.Result != null
                        ? LanguageService.References(d.Result, offset, withDeclaration)
                        : Array.Empty<TextSpan>();
                    Respond(id, w =>
                    {
                        w.WriteStartArray();
                        foreach (TextSpan span in spans) Location(w, d!, span);
                        w.WriteEndArray();
                    });
                    return;
                }
                case "textDocument/rename":
                {
                    string newName = p.GetProperty("newName").GetString() ?? "";
                    string why = "Open the file first.";
                    IReadOnlyList<TextSpan>? spans = At(p, out Document? d, out int offset) && d!.Result != null
                        ? LanguageService.Rename(_compiler, d.Result, offset, newName, out why)
                        : null;
                    if (spans == null)
                    {
                        Error(id, -32602, why);
                        return;
                    }
                    Respond(id, w =>
                    {
                        w.WriteStartObject();
                        w.WriteStartObject("changes");
                        w.WriteStartArray(d!.Uri);
                        foreach (TextSpan s in spans)
                        {
                            w.WriteStartObject();
                            Range(w, d, s);
                            w.WriteString("newText", newName);
                            w.WriteEndObject();
                        }
                        w.WriteEndArray();
                        w.WriteEndObject();
                        w.WriteEndObject();
                    });
                    return;
                }
                case "textDocument/completion":
                {
                    IReadOnlyList<CompletionItem> items = At(p, out Document? d, out int offset)
                        ? LanguageService.Complete(_compiler, d!.LastGood, d.Text, offset)
                        : Array.Empty<CompletionItem>();
                    Respond(id, w =>
                    {
                        w.WriteStartArray();
                        foreach (CompletionItem item in items)
                        {
                            w.WriteStartObject();
                            w.WriteString("label", item.Label);
                            w.WriteNumber("kind", item.Kind switch
                            {
                                CompletionKind.Function => 3,
                                CompletionKind.Field => 5,
                                CompletionKind.Method => 2,
                                CompletionKind.Keyword => 14,
                                _ => 6,
                            });
                            if (item.Detail.Length > 0) w.WriteString("detail", item.Detail);
                            w.WriteEndObject();
                        }
                        w.WriteEndArray();
                    });
                    return;
                }
                default:
                    Error(id, -32601, "Method not found: " + method);
                    return;
            }
        }

        // ------------------------------------------------------------------ semantic tokens

        private static readonly string[] TokenTypes =
        {
            "variable", "parameter", "function", "namespace", "class", "enumMember", "method", "property", "type", "typeParameter", "decorator", "event", "label",
        };

        private static string Word(SemanticKind kind) => kind switch
        {
            SemanticKind.Parameter => "parameter",
            SemanticKind.Self => "parameter",
            SemanticKind.LoopVariable => "loop variable",
            SemanticKind.LocalFunction => "function",
            SemanticKind.GlobalFunction => "function",
            SemanticKind.Global => "global",
            SemanticKind.DeclaredGlobal => "global",
            SemanticKind.Member => "value",
            SemanticKind.Method => "method",
            SemanticKind.Hook => "method",
            SemanticKind.Property => "field",
            SemanticKind.TableKey => "field",
            SemanticKind.Type => "type",
            _ => "name",
        };

        private static readonly string[] TokenModifiers = { "declaration", "readonly", "deprecated", "defaultLibrary" };

        private static int TypeOf(SemanticKind kind) => kind switch
        {
            SemanticKind.Local => 0,
            SemanticKind.Constant => 0,
            SemanticKind.LoopVariable => 0,
            SemanticKind.DeclaredGlobal => 0,
            SemanticKind.Parameter => 1,
            SemanticKind.LocalFunction => 2,
            SemanticKind.GlobalFunction => 2,
            SemanticKind.Module => 3,
            SemanticKind.Global => 4,
            SemanticKind.Member => 5,
            SemanticKind.Method => 6,
            SemanticKind.Property => 7,
            SemanticKind.TableKey => 7,
            SemanticKind.Type => 8,
            SemanticKind.BuiltinType => 8,
            SemanticKind.TypeParameter => 9,
            SemanticKind.Attribute => 10,
            SemanticKind.Hook => 11,
            SemanticKind.Label => 12,
            _ => -1, // the grammar already says what self, strings and unknown names are
        };

        private static void Tokens(Utf8JsonWriter w, Document d)
        {
            int line = 0, character = 0, at = 0, lastLine = 0, lastCharacter = 0;
            foreach (SemanticToken t in SemanticModel.Of(d.Result!).Tokens)
            {
                int type = TypeOf(t.Kind);
                if (type < 0 || t.Span.Start < at) continue;
                for (; at < t.Span.Start; at++)
                {
                    byte b = d.Bytes[at];
                    if (b == '\n') { line++; character = 0; }
                    else if ((b & 0xC0) != 0x80) character += b >= 0xF0 ? 2 : 1; // UTF-16 units
                }
                int modifiers = (t.Has(SemanticModifiers.Declaration) ? 1 : 0) | (t.Has(SemanticModifiers.Readonly) ? 2 : 0) |
                                (t.Has(SemanticModifiers.Deprecated) ? 4 : 0) | (t.Has(SemanticModifiers.Library) ? 8 : 0);
                w.WriteNumberValue(line - lastLine);
                w.WriteNumberValue(line == lastLine ? character - lastCharacter : character);
                w.WriteNumberValue(Encoding.UTF8.GetCharCount(d.Bytes, t.Span.Start, t.Span.Length));
                w.WriteNumberValue(type);
                w.WriteNumberValue(modifiers);
                lastLine = line;
                lastCharacter = character;
            }
        }

        // ------------------------------------------------------------------ compiling

        private void Initialize(JsonElement p)
        {
            var declarations = new List<SourceText>();
            var roots = new List<string>();
            var options = new LlunaOptions { RecordTypes = true };
            if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("initializationOptions", out JsonElement o) && o.ValueKind == JsonValueKind.Object)
            {
                if (o.TryGetProperty("declarations", out JsonElement ds) && ds.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement d in ds.EnumerateArray())
                    {
                        string path = d.GetString() ?? "";
                        try { declarations.Add(new SourceText(path, File.ReadAllBytes(path))); }
                        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
                        {
                            LogMessage(1, "lluna: cannot read declarations '" + path + "': " + e.Message);
                        }
                    }
                if (o.TryGetProperty("paths", out JsonElement ps) && ps.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement r in ps.EnumerateArray()) roots.Add(r.GetString() ?? ".");
                if (o.TryGetProperty("lints", out JsonElement l) && (l.ValueKind == JsonValueKind.True || l.ValueKind == JsonValueKind.False))
                    options.GenericLints = l.GetBoolean();
            }
            if (roots.Count == 0 && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("rootUri", out JsonElement ru) && ru.ValueKind == JsonValueKind.String)
                roots.Add(PathOf(ru.GetString()!));
            _compiler = new LlunaCompiler(declarations,
                roots.Count > 0 ? new OpenDocuments(new DirectorySourceResolver(roots.ToArray()), _documents) : null, options);
            foreach (Diagnostic d in _compiler.DeclarationDiagnostics.Items)
                LogMessage(2, "lluna: " + d);
        }

        private void Update(Document d, string text)
        {
            d.Text = text;
            d.Bytes = Encoding.UTF8.GetBytes(text);
            Recompile(d);
            // open files that require this one see its unsaved text
            foreach (Document other in _documents.Values)
                if (other != d && other.Result != null && Requires(other.Result, d.Path))
                    Recompile(other);
        }

        private void Recompile(Document d)
        {
            var source = new SourceText(d.Path, d.Bytes);
            d.Result = _compiler.Compile(source, LlunaCompiler.KindOf(d.Path));
            // names (binding) and, where the last one had them, types: a result without types (an error the checker
            // never saw, such as a 'goto' with no label) would lose field completion until it is fixed
            if (d.Result.Binding != null && (d.Result.Check != null || d.LastGood?.Check == null)) d.LastGood = d.Result;
            Publish(d.Uri, d.Result, d.Bytes, d.Text);
        }

        private static bool Requires(CompileResult r, string path)
        {
            foreach (ModuleDependency dep in r.Dependencies)
                if (SamePath(dep.Path, path)) return true;
            return false;
        }

        internal static bool SamePath(string a, string b)
        {
            if (a.Length == 0 || b.Length == 0) return false;
            try
            {
                a = System.IO.Path.GetFullPath(a);
                b = System.IO.Path.GetFullPath(b);
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
            {
                return false;
            }
            return string.Equals(a, b, System.IO.Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        /// <summary>Requires resolve on disk, but an open file is read from the editor (its unsaved text).</summary>
        private sealed class OpenDocuments : ISourceResolver
        {
            private readonly ISourceResolver _disk;
            private readonly Dictionary<string, Document> _open;

            public OpenDocuments(ISourceResolver disk, Dictionary<string, Document> open)
            {
                _disk = disk;
                _open = open;
            }

            public bool TryResolve(string requirePath, string fromPath, out SourceText source, out SourceKind kind)
            {
                if (!_disk.TryResolve(requirePath, fromPath, out source, out kind)) return false;
                foreach (Document d in _open.Values)
                    if (SamePath(d.Path, source.Path))
                    {
                        source = new SourceText(source.Path, d.Bytes);
                        break;
                    }
                return true;
            }
        }

        private void Publish(string uri, CompileResult? result, byte[] bytes, string text)
        {
            Notify("textDocument/publishDiagnostics", w =>
            {
                w.WriteStartObject();
                w.WriteString("uri", uri);
                w.WriteStartArray("diagnostics");
                if (result != null)
                    foreach (Diagnostic diag in result.Diagnostics.Items)
                    {
                        w.WriteStartObject();
                        Range(w, bytes, text, diag.Span);
                        w.WriteNumber("severity", diag.Severity == Severity.Error ? 1 : diag.Severity == Severity.Warning ? 2 : 3);
                        w.WriteString("code", diag.Id);
                        w.WriteString("source", "lluna");
                        w.WriteString("message", diag.Message);
                        w.WriteEndObject();
                    }
                w.WriteEndArray();
                w.WriteEndObject();
            });
        }

        // ------------------------------------------------------------------ positions

        private bool At(JsonElement p, out Document? d, out int offset)
        {
            offset = 0;
            string uri = p.GetProperty("textDocument").GetProperty("uri").GetString()!;
            if (!_documents.TryGetValue(uri, out d)) return false;
            JsonElement pos = p.GetProperty("position");
            offset = Positions.Offset(d.Text, pos.GetProperty("line").GetInt32(), pos.GetProperty("character").GetInt32());
            return true;
        }

        private static void Location(Utf8JsonWriter w, Document d, TextSpan span)
        {
            w.WriteStartObject();
            w.WriteString("uri", d.Uri);
            Range(w, d, span);
            w.WriteEndObject();
        }

        private static void Range(Utf8JsonWriter w, Document d, TextSpan span) => Range(w, d.Bytes, d.Text, span);

        private static void Range(Utf8JsonWriter w, byte[] bytes, string text, TextSpan span)
        {
            w.WriteStartObject("range");
            Position(w, "start", bytes, text, span.Start);
            Position(w, "end", bytes, text, span.End);
            w.WriteEndObject();
        }

        private static void Position(Utf8JsonWriter w, string name, byte[] bytes, string text, int offset)
        {
            (int line, int character) = Positions.LineCharacter(bytes, text, offset);
            w.WriteStartObject(name);
            w.WriteNumber("line", line);
            w.WriteNumber("character", character);
            w.WriteEndObject();
        }

        /// <summary>
        /// The file path of a <c>file:</c> URI. Windows editors send <c>file:///d%3A/x/a.lluna</c>: the drive letter comes
        /// back as <c>d:/x/a.lluna</c> (with <c>\</c> on Windows), never as <c>/d:/…</c>.
        /// </summary>
        public static string PathOf(string uri)
        {
            if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri? u) || !u.IsFile) return uri;
            string path = Uri.UnescapeDataString(u.AbsolutePath);
            if (path.Length >= 3 && path[0] == '/' && char.IsLetter(path[1]) && path[2] == ':') path = path.Substring(1);
            if (!string.IsNullOrEmpty(u.Host)) path = "//" + u.Host + path; // UNC
            return System.IO.Path.DirectorySeparatorChar == '\\' ? path.Replace('/', '\\') : path;
        }

        // ------------------------------------------------------------------ JSON-RPC

        private byte[]? ReadMessage()
        {
            int length = -1;
            var line = new StringBuilder();
            while (true)
            {
                int b = _in.ReadByte();
                if (b < 0) return null;
                if (b == '\r') continue;
                if (b != '\n')
                {
                    line.Append((char)b);
                    continue;
                }
                if (line.Length == 0) break; // end of headers
                string header = line.ToString();
                line.Clear();
                const string name = "Content-Length:";
                if (header.StartsWith(name, StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(header.Substring(name.Length).Trim(), System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out int n))
                    length = n;
            }
            if (length < 0) return Array.Empty<byte>();
            var body = new byte[length];
            int read = 0;
            while (read < length)
            {
                int k = _in.Read(body, read, length - read);
                if (k <= 0) return null;
                read += k;
            }
            return body;
        }

        private void Respond(JsonElement id, Action<Utf8JsonWriter> result) => Send(w =>
        {
            w.WriteString("jsonrpc", "2.0");
            w.WritePropertyName("id");
            id.WriteTo(w);
            w.WritePropertyName("result");
            result(w);
        });

        private void Error(JsonElement id, int code, string message) => Send(w =>
        {
            w.WriteString("jsonrpc", "2.0");
            w.WritePropertyName("id");
            id.WriteTo(w);
            w.WriteStartObject("error");
            w.WriteNumber("code", code);
            w.WriteString("message", message);
            w.WriteEndObject();
        });

        private void ErrorWithoutId(int code, string message) => Send(w =>
        {
            w.WriteString("jsonrpc", "2.0");
            w.WriteNull("id");
            w.WriteStartObject("error");
            w.WriteNumber("code", code);
            w.WriteString("message", message);
            w.WriteEndObject();
        });

        private void Notify(string method, Action<Utf8JsonWriter> parameters) => Send(w =>
        {
            w.WriteString("jsonrpc", "2.0");
            w.WriteString("method", method);
            w.WritePropertyName("params");
            parameters(w);
        });

        private void LogMessage(int type, string message) => Notify("window/logMessage", w =>
        {
            w.WriteStartObject();
            w.WriteNumber("type", type);
            w.WriteString("message", message);
            w.WriteEndObject();
        });

        private void Send(Action<Utf8JsonWriter> body)
        {
            var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer))
            {
                w.WriteStartObject();
                body(w);
                w.WriteEndObject();
            }
            byte[] header = Encoding.ASCII.GetBytes("Content-Length: " + buffer.Length + "\r\n\r\n");
            _out.Write(header, 0, header.Length);
            buffer.Position = 0;
            buffer.CopyTo(_out);
            _out.Flush();
        }
    }

    /// <summary>LSP positions (0-based line, UTF-16 character) and byte offsets of UTF-8 text.</summary>
    public static class Positions
    {
        public static int Offset(string text, int line, int character)
        {
            int i = 0;
            for (int l = 0; l < line && i < text.Length; i++)
                if (text[i] == '\n') l++;
            int end = i;
            while (end < text.Length && text[end] != '\n') end++;
            int at = Math.Min(i + Math.Max(character, 0), end);
            return Encoding.UTF8.GetByteCount(text.AsSpan(0, at));
        }

        public static (int Line, int Character) LineCharacter(byte[] bytes, string text, int offset)
        {
            offset = Math.Max(0, Math.Min(offset, bytes.Length));
            int chars = Encoding.UTF8.GetCharCount(bytes, 0, offset);
            int line = 0, lineStart = 0;
            for (int i = 0; i < chars && i < text.Length; i++)
                if (text[i] == '\n')
                {
                    line++;
                    lineStart = i + 1;
                }
            return (line, chars - lineStart);
        }
    }
}
