#nullable enable

using System;
using System.Collections.Generic;
using Lluna.Binding;
using Lluna.Checking;
using Lluna.Lint;
using Lluna.Syntax;
using Lluna.Text;
using Lluna.Types;

namespace Lluna.Tooling
{
    public enum CompletionKind : byte
    {
        Variable,
        Function,
        Field,
        Method,
        Keyword,
    }

    /// <summary>One completion proposal.</summary>
    public readonly struct CompletionItem
    {
        public CompletionItem(string label, CompletionKind kind, string detail)
            : this(label, kind, detail, SemanticKind.Unknown, null)
        {
        }

        internal CompletionItem(string label, CompletionKind kind, string detail, SemanticKind semantic, DeclaredAt? declared)
        {
            Semantic = semantic;
            Declared = declared;
            Label = label;
            Kind = kind;
            Detail = detail;
        }

        public string Label { get; }
        public CompletionKind Kind { get; }

        /// <summary>The type, as Lluna writes it ("" for keywords).</summary>
        public string Detail { get; }

        /// <summary>What the name is, as the highlighter says it (v0.11); Unknown for keywords.</summary>
        public SemanticKind Semantic { get; }

        /// <summary>Where it is declared, with its documentation (v0.11); null when that is not known.</summary>
        public DeclaredAt? Declared { get; }
    }

    /// <summary>
    /// Editor queries over a compiled file (plan §6.5): the name under a position, hover text, definition, references
    /// and completion. Offsets are byte offsets into the file's UTF-8 text. Results of a file with syntax errors have
    /// no names: editors keep the last good result for completion.
    /// </summary>
    public static class LanguageService
    {
        /// <summary>The variable named at <paramref name="offset"/> and the name node there; false when none is.</summary>
        public static bool TrySymbolAt(CompileResult r, int offset, out Symbol symbol, out NameNode name)
        {
            symbol = null!;
            name = null!;
            if (r.Binding == null) return false;
            foreach (var pair in r.Binding.References)
                if (Contains(pair.Key.Span, offset))
                {
                    symbol = pair.Value.Symbol;
                    name = pair.Key;
                    return true;
                }
            foreach (var pair in r.Binding.Declarations)
                if (Contains(pair.Key.Span, offset))
                {
                    symbol = pair.Value;
                    name = pair.Key;
                    return true;
                }
            if (r.Check != null)
                foreach (NameNode use in r.Check.TypeNames)
                    if (Contains(use.Span, offset) && TypeSymbol(r, r.Tree.Source.ToString(use.Span), out symbol))
                    {
                        name = use;
                        return true;
                    }
            return false;
        }

        /// <summary>The value symbol of a class or enum this file declares (its table), by name.</summary>
        private static bool TypeSymbol(CompileResult r, string typeName, out Symbol symbol)
        {
            symbol = null!;
            var finder = new Finder(n => n is ClassDecl c && !c.IsDeclared && r.Tree.Source.ToString(c.Name.Span) == typeName ||
                                         n is EnumDecl e && !e.IsDeclared && r.Tree.Source.ToString(e.Name.Span) == typeName);
            finder.Walk(r.Tree.Root);
            NameNode? decl = finder.Found is ClassDecl cd ? cd.Name : finder.Found is EnumDecl ed ? ed.Name : null;
            if (decl == null || r.Binding == null || !r.Binding.Declarations.TryGetValue(decl, out Symbol? s)) return false;
            symbol = s;
            return true;
        }

        private static bool IsTypeName(CompileResult r, NameNode name)
        {
            if (r.Check == null) return false;
            foreach (NameNode use in r.Check.TypeNames)
                if (use == name) return true;
            return false;
        }

        private static bool Contains(TextSpan span, int offset) => offset >= span.Start && offset <= span.End;

        /// <summary>A line about what is at <paramref name="offset"/> (<c>local hp: integer</c>), or null.</summary>
        public static string? Hover(CompileResult r, int offset)
        {
            CheckResult? check = r.Check;
            if (TrySymbolAt(r, offset, out Symbol symbol, out NameNode name))
            {
                if (IsTypeName(r, name)) return "(type) " + symbol.Name;
                string what = symbol.Kind switch
                {
                    SymbolKind.Parameter => "(parameter) ",
                    SymbolKind.VarargParameter => "(parameter) ",
                    SymbolKind.ForVariable => "(loop variable) ",
                    SymbolKind.DeclaredGlobal => "global ",
                    SymbolKind.FreeGlobal => "(global) ",
                    _ => symbol.Attrib == VarAttrib.Const || symbol.Attrib == VarAttrib.CompileTimeConstant ? "local <const> " : "local ",
                };
                if (check == null) return what + symbol.Name;
                TypeId t = TypeId.None;
                NameExpr? use = FindNameExpr(r, name);
                if (use != null && check.ExpressionTypes.TryGetValue(use, out TypeId narrowed)) t = narrowed;
                else if (check.Symbols.TryGetValue(symbol, out TypeId declared)) t = declared;
                return t.IsNone ? what + symbol.Name : what + symbol.Name + ": " + check.Table.Display(t);
            }
            if (check == null) return null;
            FieldExpr? field = FindField(r, offset);
            if (field != null && check.ExpressionTypes.TryGetValue(field, out TypeId ft))
                return "(field) " + r.Tree.Source.ToString(field.Name.Span) + ": " + check.Table.Display(ft);
            var finder = new Finder(n => n is CallExpr c && c.Method != null && Contains(c.Method.Span, offset));
            finder.Walk(r.Tree.Root);
            if (finder.Found is CallExpr call && check.ExpressionTypes.TryGetValue(call.Callee, out TypeId receiver))
            {
                string method = r.Tree.Source.ToString(call.Method!.Span);
                TypeId mt = FieldType(check.Table, receiver, method);
                if (!mt.IsNone) return "(method) " + method + ": " + check.Table.Display(mt);
            }
            SymbolInfo? info = SemanticModel.Of(r).InfoAt(offset); // option fields, hooks, member declarations (v0.11)
            if (info == null) return null;
            switch (info.Token.Kind)
            {
                case SemanticKind.TableKey:
                case SemanticKind.Property:
                case SemanticKind.Member:
                    return "(field) " + info.Signature;
                case SemanticKind.Method:
                case SemanticKind.Hook:
                    return "(method) " + info.Signature;
                default:
                    return null;
            }
        }

        /// <summary>
        /// The documentation of what is at <paramref name="offset"/> (the <c>---</c> lines above its declaration, here or in
        /// a declaration file), then <c>@deprecated: note</c> when it is deprecated; null when there is neither (plan §12.5).
        /// </summary>
        public static string? Documentation(CompileResult r, int offset)
        {
            CheckResult? check = r.Check;
            SourceText src = r.Tree.Source;
            string? doc = null, deprecated = null;
            if (TrySymbolAt(r, offset, out Symbol symbol, out NameNode name))
            {
                bool type = IsTypeName(r, name);
                string? key = type ? "T:" + symbol.Name
                    : symbol.Kind == SymbolKind.FreeGlobal || symbol.Kind == SymbolKind.DeclaredGlobal ? "G:" + symbol.Name : null;
                bool documented = symbol.Kind != SymbolKind.Parameter && symbol.Kind != SymbolKind.VarargParameter && symbol.Kind != SymbolKind.ForVariable;
                if (documented && symbol.Declaration != null) doc = src.DocCommentBefore(symbol.Declaration.Span.Start);
                if (key != null && check != null)
                {
                    doc ??= check.DocOf(key);
                    deprecated = check.DeprecationOf(key);
                }
            }
            else if (check != null)
            {
                FieldExpr? field = FindField(r, offset);
                string? member = null;
                Expr? target = null;
                if (field != null)
                {
                    member = src.ToString(field.Name.Span);
                    target = field.Target;
                }
                else
                {
                    var finder = new Finder(n => n is CallExpr c && c.Method != null && Contains(c.Method.Span, offset));
                    finder.Walk(r.Tree.Root);
                    if (finder.Found is CallExpr call)
                    {
                        member = src.ToString(call.Method!.Span);
                        target = call.Callee;
                    }
                }
                if (member == null || target == null) return SemanticModel.Of(r).InfoAt(offset)?.Documentation;
                foreach (string key in MemberKeys(r, check, target, member))
                {
                    doc ??= check.DocOf(key);
                    deprecated ??= check.DeprecationOf(key);
                    if (doc != null) break;
                }
                doc ??= SemanticModel.Of(r).InfoAt(offset)?.Documentation; // a member of a module (v0.11)
            }
            if (doc == null && deprecated == null) return null;
            if (deprecated == null) return doc;
            string note = "@deprecated" + (deprecated.Length > 0 ? ": " + deprecated : "");
            return doc == null ? note : doc + "\n\n" + note;
        }

        /// <summary>The keys that may document <c>target.member</c>: its global path, then its class and their bases.</summary>
        private static List<string> MemberKeys(CompileResult r, CheckResult check, Expr target, string member)
        {
            var keys = new List<string>();
            if (GlobalPath(r, target) is string path) keys.Add("G:" + path + "." + member);
            if (target is NameExpr n && TypeSymbolOrGlobal(r, n)) keys.Add("M:" + r.Tree.Source.ToString(n.Name.Span) + "#" + member);
            if (check.ExpressionTypes.TryGetValue(target, out TypeId t))
            {
                TypeTable table = check.Table;
                TypeId at = table.ClassDeclaration(table.RemoveNil(t));
                for (int guard = 0; guard < 64 && !at.IsNone; guard++)
                {
                    keys.Add("M:" + (table[at].Text ?? "") + "#" + member);
                    at = table.ClassDeclaration(table.ClassBase(at));
                }
            }
            return keys;
        }

        /// <summary>The dotted path of <c>a.b.c</c> whose root is a global; null otherwise.</summary>
        internal static string? GlobalPath(CompileResult r, Expr e)
        {
            if (e is NameExpr n)
                return r.Binding != null && r.Binding.References.TryGetValue(n.Name, out Reference re)
                    && (re.Symbol.Kind == SymbolKind.FreeGlobal || re.Symbol.Kind == SymbolKind.DeclaredGlobal) ? re.Symbol.Name : null;
            if (e is FieldExpr f && GlobalPath(r, f.Target) is string p) return p + "." + r.Tree.Source.ToString(f.Name.Span);
            return null;
        }

        /// <summary>Whether a name is a class or another type of this file or a global (<c>Unit.find</c>: its static members).</summary>
        private static bool TypeSymbolOrGlobal(CompileResult r, NameExpr n) =>
            r.Binding != null && r.Binding.References.TryGetValue(n.Name, out Reference re)
            && (re.Symbol.Kind == SymbolKind.FreeGlobal || re.Symbol.Kind == SymbolKind.DeclaredGlobal || TypeSymbol(r, re.Symbol.Name, out _));

        /// <summary>Where the variable at <paramref name="offset"/> is declared in this file, or null (globals, parameters of the library).</summary>
        public static TextSpan? Definition(CompileResult r, int offset)
        {
            if (!TrySymbolAt(r, offset, out Symbol symbol, out _) || symbol.Declaration == null) return null;
            return symbol.Declaration.Span;
        }

        /// <summary>
        /// Where what is at <paramref name="offset"/> is declared, in whichever file (v0.11): also members, options, hooks,
        /// globals of the host and the file of a <c>require</c>. Null when nothing declares it.
        /// </summary>
        public static DeclaredAt? DeclarationOf(CompileResult r, int offset) => SemanticModel.Of(r).InfoAt(offset)?.Declared;

        /// <summary>
        /// Every name of the variable at <paramref name="offset"/> in this file, its declaration first (when it has one and
        /// <paramref name="includeDeclaration"/>); for a class or an enum also its type names. Empty for a free global.
        /// </summary>
        public static IReadOnlyList<TextSpan> References(CompileResult r, int offset, bool includeDeclaration = true)
        {
            var spans = new List<TextSpan>();
            if (!TrySymbolAt(r, offset, out Symbol symbol, out _) || symbol.Kind == SymbolKind.FreeGlobal) return spans;
            foreach (var pair in r.Binding!.References)
                if (pair.Value.Symbol == symbol && pair.Key != symbol.Declaration) spans.Add(pair.Key.Span);
            if (r.Check != null && symbol.Declaration != null && TypeSymbol(r, symbol.Name, out Symbol typeSymbol) && typeSymbol == symbol)
                foreach (NameNode use in r.Check.TypeNames)
                    if (r.Tree.Source.ToString(use.Span) == symbol.Name) spans.Add(use.Span);
            spans.Sort((a, b) => a.Start.CompareTo(b.Start));
            if (symbol.Declaration != null && includeDeclaration) spans.Insert(0, symbol.Declaration.Span);
            return spans;
        }

        /// <summary>
        /// The edits that rename the variable at <paramref name="offset"/> to <paramref name="newName"/> (every name of
        /// it, ascending), or null with <paramref name="error"/> when it cannot be renamed: not a name of this file, an
        /// implicit name (<c>self</c>) or one whose new name would change what this or another name refers to.
        /// </summary>
        public static IReadOnlyList<TextSpan>? Rename(LlunaCompiler compiler, CompileResult r, int offset, string newName, out string error)
        {
            error = "";
            if (!Literals.IsName(newName))
            {
                error = "'" + newName + "' is not a Lua name.";
                return null;
            }
            if (!TrySymbolAt(r, offset, out Symbol symbol, out _) || symbol.Kind == SymbolKind.FreeGlobal)
            {
                error = "Only locals, parameters, classes, enums and globals declared in this file can be renamed.";
                return null;
            }
            if (symbol.Declaration == null)
            {
                error = "'" + symbol.Name + "' is implicit: it has no declaration to rename.";
                return null;
            }
            TextSpan declared = symbol.Declaration.Span;
            var pattern = new Finder(n => n is VarDeclStat v && v.IsPattern && v.Pattern.Start <= declared.Start && declared.End <= v.Pattern.End);
            pattern.Walk(r.Tree.Root);
            if (pattern.Found != null)
            {
                error = "'" + symbol.Name + "' is declared by a 'local { ... }' pattern, where the name is also the field it reads: " +
                        "write 'local " + symbol.Name + " = t." + symbol.Name + "' first to rename it.";
                return null;
            }
            var spans = new List<TextSpan>(References(r, offset));
            spans.Sort((a, b) => a.Start.CompareTo(b.Start));
            // Rename, compile again and check that the new names are this variable's names, and only they.
            ReadOnlySpan<byte> old = r.Tree.Source.Bytes;
            byte[] name = System.Text.Encoding.UTF8.GetBytes(newName);
            var bytes = new List<byte>(old.Length + spans.Count * name.Length);
            var renamed = new List<TextSpan>(spans.Count);
            int at = 0;
            foreach (TextSpan span in spans)
            {
                for (; at < span.Start; at++) bytes.Add(old[at]);
                renamed.Add(new TextSpan(bytes.Count, name.Length));
                bytes.AddRange(name);
                at = span.End;
            }
            for (; at < old.Length; at++) bytes.Add(old[at]);
            var source = new SourceText(r.Tree.Source.Path, bytes.ToArray());
            CompileResult after = compiler.Compile(source, LlunaCompiler.KindOf(source.Path));
            bool same = after.Binding != null && TrySymbolAt(after, renamed[0].Start, out Symbol s0, out _) && s0.Kind == symbol.Kind;
            if (same)
            {
                IReadOnlyList<TextSpan> now = References(after, renamed[0].Start);
                same = now.Count == renamed.Count;
                for (int i = 0; same && i < renamed.Count; i++)
                    same = Has(now, renamed[i]);
            }
            if (!same)
            {
                error = "Renaming '" + symbol.Name + "' to '" + newName + "' would change what a name refers to.";
                return null;
            }
            return spans;
        }

        private static bool Has(IReadOnlyList<TextSpan> spans, TextSpan span)
        {
            foreach (TextSpan s in spans)
                if (s.Start == span.Start && s.Length == span.Length) return true;
            return false;
        }

        /// <summary>
        /// Proposals at <paramref name="offset"/> of <paramref name="text"/> (the editor's current text), using
        /// <paramref name="last"/>, the last result of the file without syntax errors (its offsets are close enough).
        /// After <c>a.b.</c> or <c>a:</c>: the fields of that value's type; elsewhere: keywords, names declared before the
        /// position and globals.
        /// </summary>
        public static IReadOnlyList<CompletionItem> Complete(LlunaCompiler compiler, CompileResult? last, string text, int offset)
        {
            var items = new List<CompletionItem>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
            if (offset > bytes.Length) offset = bytes.Length;
            int start = offset;
            while (start > 0 && IsNameByte(bytes[start - 1])) start--;
            int before = ToLast(last, bytes, start); // the same place in the last good text
            if (start > 0 && bytes[start - 1] == (byte)'@')
            {
                foreach (string name in compiler.AttributeNames)
                    items.Add(new CompletionItem(name, CompletionKind.Keyword, "", SemanticKind.Attribute, null));
                return items;
            }
            if (start > 0 && (bytes[start - 1] == (byte)'.' || bytes[start - 1] == (byte)':'))
            {
                bool method = bytes[start - 1] == (byte)':';
                int dot = start - 1;
                if (dot > 0 && bytes[dot - 1] == (byte)'?') dot--; // 'u?.', 'u?:' (v0.10)
                List<string>? path = PathBefore(bytes, dot);
                if (path == null) return items;
                // A layered table: looking at an intersection interns its merged shape, and the shared one is frozen.
                TypeTable table = last?.Check?.Table ?? new TypeTable(compiler.Environment.Table);
                TypeId t = RootType(compiler, last, path[0], before);
                for (int i = 1; i < path.Count && !t.IsNone; i++) t = FieldType(table, t, path[i]);
                if (t.IsNone) return items;
                Origins? origins = last?.Check?.Origins ?? compiler.Environment.Origins;
                string? global = last?.Binding == null || !Declares(last, path[0], before) ? string.Join(".", path) : null;
                TypeKind tk = table.KindOf(table.Behaviour(table.RemoveNil(t)));
                if ((tk == TypeKind.String || tk == TypeKind.StringLiteral) && compiler.Environment.Globals.TryGetValue("string", out TypeId lib))
                    t = lib; // a string's methods are the string library's
                foreach (ShapeField f in Fields(table, t))
                {
                    if (!seen.Add(f.Name)) continue;
                    TypeKind k = table.KindOf(table.Behaviour(f.Type));
                    bool fn = k == TypeKind.Func || k == TypeKind.Function;
                    if (method && !fn) continue;
                    DeclaredAt? declared = origins?.FindMember(table, t, f.Name) ?? (global != null ? origins?.FindGlobal(global + "." + f.Name) : null);
                    SemanticKind semantic = fn ? SemanticKind.Method : global != null && declared != null && char.IsUpper(f.Name[0]) ? SemanticKind.Member : SemanticKind.Property;
                    items.Add(new CompletionItem(f.Name, fn ? (method ? CompletionKind.Method : CompletionKind.Function) : CompletionKind.Field,
                        table.Display(f.Type), semantic, declared));
                }
                return items;
            }
            foreach (string k in Keywords)
                if (seen.Add(k)) items.Add(new CompletionItem(k, CompletionKind.Keyword, ""));
            if (last?.Binding != null)
            {
                var declared = new List<KeyValuePair<NameNode, Symbol>>(last.Binding.Declarations);
                declared.Sort((a, b) => b.Key.Span.Start.CompareTo(a.Key.Span.Start)); // nearest first
                foreach (var pair in declared)
                {
                    if (!Visible(pair.Value, pair.Key, before) || pair.Value.Kind == SymbolKind.Hidden || !seen.Add(pair.Value.Name)) continue;
                    TypeId t = last.Check != null && last.Check.Symbols.TryGetValue(pair.Value, out TypeId st) ? st : TypeId.None;
                    items.Add(Item(last.Check?.Table, pair.Value.Name, t, CompletionKind.Variable, SemanticOf(pair.Value),
                        new DeclaredAt(last.Tree.Source, pair.Key.Span, "")));
                }
            }
            var globals = new List<string>(compiler.Environment.Globals.Keys);
            globals.Sort(StringComparer.Ordinal);
            foreach (string g in globals)
                if (seen.Add(g))
                    items.Add(Item(compiler.Environment.Table, g, compiler.Environment.Globals[g], CompletionKind.Variable, SemanticKind.Global,
                        compiler.Environment.Origins?.FindGlobal(g)));
            return items;
        }

        private static readonly string[] Keywords =
        {
            "and", "break", "do", "else", "elseif", "end", "false", "for", "function", "global", "goto", "if", "in", "local", "nil", "not",
            "or", "repeat", "return", "then", "true", "until", "while", "class", "enum", "type", "interface", "export", "declare",
            "abstract", "as", "continue", "extends", "implements", "is", "match", "override", "private", "protected", "readonly", "static", "when",
        };

        private static SemanticKind SemanticOf(Symbol s) => s.Kind switch
        {
            SymbolKind.Parameter => s.Declaration == null && s.Name == "self" ? SemanticKind.Self : SemanticKind.Parameter,
            SymbolKind.VarargParameter => SemanticKind.Parameter,
            SymbolKind.ForVariable => SemanticKind.LoopVariable,
            SymbolKind.DeclaredGlobal => SemanticKind.DeclaredGlobal,
            _ => s.IsReadOnly ? SemanticKind.Constant : SemanticKind.Local,
        };

        /// <summary>Whether a variable of the file called <paramref name="name"/> is visible at <paramref name="before"/>.</summary>
        private static bool Declares(CompileResult last, string name, int before)
        {
            foreach (var pair in last.Binding!.Declarations)
                if (pair.Value.Name == name && Visible(pair.Value, pair.Key, before)) return true;
            return false;
        }

        private static CompletionItem Item(TypeTable? table, string name, TypeId t, CompletionKind kind, SemanticKind semantic, DeclaredAt? declared)
        {
            if (table == null || t.IsNone) return new CompletionItem(name, kind, "", semantic, declared);
            TypeKind k = table.KindOf(table.Behaviour(t));
            bool fn = k == TypeKind.Func || k == TypeKind.Function;
            if (fn && semantic == SemanticKind.Global) semantic = SemanticKind.GlobalFunction;
            else if (fn && semantic == SemanticKind.Local) semantic = SemanticKind.LocalFunction;
            return new CompletionItem(name, fn ? CompletionKind.Function : kind, table.Display(t), semantic, declared);
        }

        private static bool IsNameByte(byte b) => b == '_' || (b >= 'a' && b <= 'z') || (b >= 'A' && b <= 'Z') || (b >= '0' && b <= '9') || b >= 0x80;

        /// <summary>
        /// The names of <c>a.b.c</c> (or <c>a?.b.c</c>) ending at <paramref name="end"/> (exclusive), or null when it is not
        /// such a path.
        /// </summary>
        private static List<string>? PathBefore(byte[] bytes, int end)
        {
            var parts = new List<string>();
            int at = end;
            while (true)
            {
                int stop = at;
                while (at > 0 && IsNameByte(bytes[at - 1])) at--;
                if (at == stop || (bytes[at] >= '0' && bytes[at] <= '9')) return null;
                parts.Insert(0, System.Text.Encoding.UTF8.GetString(bytes, at, stop - at));
                if (at > 0 && bytes[at - 1] == (byte)'.' && !(at > 1 && bytes[at - 2] == (byte)'.'))
                {
                    at--;
                    if (at > 0 && bytes[at - 1] == (byte)'?') at--;
                    continue;
                }
                // 'a:b.', 'f().x.', 't[1].x.', '"s".x.': the root is not a variable
                if (at > 0 && (bytes[at - 1] == (byte)':' || bytes[at - 1] == (byte)')' || bytes[at - 1] == (byte)']' ||
                               bytes[at - 1] == (byte)'}' || bytes[at - 1] == (byte)'"' || bytes[at - 1] == (byte)'\''))
                    return null;
                return parts;
            }
        }

        private static TypeId RootType(LlunaCompiler compiler, CompileResult? last, string name, int before)
        {
            if (last?.Binding != null && last.Check != null)
            {
                NameNode? best = null;
                Symbol? sym = null;
                foreach (var pair in last.Binding.Declarations)
                    if (pair.Value.Name == name && Visible(pair.Value, pair.Key, before) && (best == null || pair.Key.Span.Start > best.Span.Start))
                    {
                        best = pair.Key;
                        sym = pair.Value;
                    }
                if (sym != null && last.Check.Symbols.TryGetValue(sym, out TypeId t)) return t;
            }
            return compiler.Environment.Globals.TryGetValue(name, out TypeId g) ? g : TypeId.None;
        }

        /// <summary>
        /// Maps an offset of the editor's text to the last good text: unchanged prefix and suffix map exactly, the edited
        /// part maps to where the edit starts.
        /// </summary>
        private static int ToLast(CompileResult? last, byte[] now, int offset)
        {
            if (last == null) return offset;
            ReadOnlySpan<byte> old = last.Tree.Source.Bytes;
            int prefix = 0, limit = Math.Min(old.Length, now.Length);
            while (prefix < limit && old[prefix] == now[prefix]) prefix++;
            int suffix = 0;
            while (suffix < limit - prefix && old[old.Length - 1 - suffix] == now[now.Length - 1 - suffix]) suffix++;
            if (offset <= prefix) return offset;
            if (offset >= now.Length - suffix) return offset - (now.Length - old.Length);
            return prefix;
        }

        /// <summary>Whether a name declared at <paramref name="declaration"/> is in scope at <paramref name="offset"/>.</summary>
        private static bool Visible(Symbol symbol, NameNode declaration, int offset) =>
            declaration.Span.Start < offset && offset <= symbol.ScopeEnd;

        internal static TypeId FieldType(TypeTable table, TypeId t, string name)
        {
            foreach (ShapeField f in Fields(table, t))
                if (f.Name == name) return f.Type;
            return TypeId.None;
        }

        /// <summary>Fields of a shape, a class instance (with its bases') or a union's non-nil part.</summary>
        internal static List<ShapeField> Fields(TypeTable table, TypeId t)
        {
            var list = new List<ShapeField>();
            t = table.RemoveNil(t);
            for (int guard = 0; guard < 32 && !t.IsNone; guard++)
            {
                TypeId shape = table.MergedShape(table.Behaviour(t));
                TypeInfo info = table.Info(shape);
                if (info.Kind == TypeKind.Shape) list.AddRange(info.Fields);
                t = table.IsClass(t) ? table.ClassBase(t) : TypeId.None;
            }
            list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            return list;
        }

        private static NameExpr? FindNameExpr(CompileResult r, NameNode name)
        {
            var finder = new Finder(n => n is NameExpr ne && ne.Name == name);
            finder.Walk(r.Tree.Root);
            return finder.Found as NameExpr;
        }

        private static FieldExpr? FindField(CompileResult r, int offset)
        {
            var finder = new Finder(n => n is FieldExpr f && Contains(f.Name.Span, offset));
            finder.Walk(r.Tree.Root);
            return finder.Found as FieldExpr;
        }

        private sealed class Finder : SyntaxWalker
        {
            private readonly Func<Node, bool> _match;

            public Finder(Func<Node, bool> match) => _match = match;

            public Node? Found;

            protected override bool Enter(Node node)
            {
                if (Found != null) return false;
                if (_match(node)) Found = node;
                return Found == null;
            }
        }
    }
}
