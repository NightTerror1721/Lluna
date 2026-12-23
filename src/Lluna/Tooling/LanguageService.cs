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
        {
            Label = label;
            Kind = kind;
            Detail = detail;
        }

        public string Label { get; }
        public CompletionKind Kind { get; }

        /// <summary>The type, as Lluna writes it ("" for keywords).</summary>
        public string Detail { get; }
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
            return false;
        }

        private static bool Contains(TextSpan span, int offset) => offset >= span.Start && offset <= span.End;

        /// <summary>A line about what is at <paramref name="offset"/> (<c>local hp: integer</c>), or null.</summary>
        public static string? Hover(CompileResult r, int offset)
        {
            CheckResult? check = r.Check;
            if (TrySymbolAt(r, offset, out Symbol symbol, out NameNode name))
            {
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
            return null;
        }

        /// <summary>Where the variable at <paramref name="offset"/> is declared in this file, or null (globals, parameters of the library).</summary>
        public static TextSpan? Definition(CompileResult r, int offset)
        {
            if (!TrySymbolAt(r, offset, out Symbol symbol, out _) || symbol.Declaration == null) return null;
            return symbol.Declaration.Span;
        }

        /// <summary>Every name of the variable at <paramref name="offset"/> in this file, its declaration first; empty for a free global.</summary>
        public static IReadOnlyList<TextSpan> References(CompileResult r, int offset)
        {
            var spans = new List<TextSpan>();
            if (!TrySymbolAt(r, offset, out Symbol symbol, out _) || symbol.Kind == SymbolKind.FreeGlobal) return spans;
            if (symbol.Declaration != null) spans.Add(symbol.Declaration.Span);
            foreach (var pair in r.Binding!.References)
                if (pair.Value.Symbol == symbol && (symbol.Declaration == null || pair.Key != symbol.Declaration)) spans.Add(pair.Key.Span);
            spans.Sort((a, b) => a.Start.CompareTo(b.Start));
            if (symbol.Declaration != null) // declaration first
            {
                spans.Remove(symbol.Declaration.Span);
                spans.Insert(0, symbol.Declaration.Span);
            }
            return spans;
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
            if (start > 0 && (bytes[start - 1] == (byte)'.' || bytes[start - 1] == (byte)':'))
            {
                bool method = bytes[start - 1] == (byte)':';
                List<string>? path = PathBefore(bytes, start - 1);
                if (path == null) return items;
                TypeTable? table = last?.Check?.Table ?? compiler.Environment.Table;
                TypeId t = RootType(compiler, last, path[0], start);
                for (int i = 1; i < path.Count && !t.IsNone; i++) t = FieldType(table, t, path[i]);
                if (t.IsNone) return items;
                foreach (ShapeField f in Fields(table, t))
                {
                    if (!seen.Add(f.Name)) continue;
                    TypeKind k = table.KindOf(table.Behaviour(f.Type));
                    bool fn = k == TypeKind.Func || k == TypeKind.Function;
                    if (method && !fn) continue;
                    items.Add(new CompletionItem(f.Name, fn ? (method ? CompletionKind.Method : CompletionKind.Function) : CompletionKind.Field,
                        table.Display(f.Type)));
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
                    if (pair.Key.Span.Start >= start || pair.Value.Kind == SymbolKind.Hidden || !seen.Add(pair.Value.Name)) continue;
                    TypeId t = last.Check != null && last.Check.Symbols.TryGetValue(pair.Value, out TypeId st) ? st : TypeId.None;
                    items.Add(Item(last.Check?.Table, pair.Value.Name, t, CompletionKind.Variable));
                }
            }
            var globals = new List<string>(compiler.Environment.Globals.Keys);
            globals.Sort(StringComparer.Ordinal);
            foreach (string g in globals)
                if (seen.Add(g)) items.Add(Item(compiler.Environment.Table, g, compiler.Environment.Globals[g], CompletionKind.Variable));
            return items;
        }

        private static readonly string[] Keywords =
        {
            "and", "break", "do", "else", "elseif", "end", "false", "for", "function", "global", "goto", "if", "in", "local", "nil", "not",
            "or", "repeat", "return", "then", "true", "until", "while", "class", "enum", "type", "interface", "export", "declare",
        };

        private static CompletionItem Item(TypeTable? table, string name, TypeId t, CompletionKind kind)
        {
            if (table == null || t.IsNone) return new CompletionItem(name, kind, "");
            TypeKind k = table.KindOf(table.Behaviour(t));
            return new CompletionItem(name, k == TypeKind.Func || k == TypeKind.Function ? CompletionKind.Function : kind, table.Display(t));
        }

        private static bool IsNameByte(byte b) => b == '_' || (b >= 'a' && b <= 'z') || (b >= 'A' && b <= 'Z') || (b >= '0' && b <= '9') || b >= 0x80;

        /// <summary>The names of <c>a.b.c</c> ending at <paramref name="end"/> (exclusive), or null when it is not such a path.</summary>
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
                    continue;
                }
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
                    if (pair.Value.Name == name && pair.Key.Span.Start < before && (best == null || pair.Key.Span.Start > best.Span.Start))
                    {
                        best = pair.Key;
                        sym = pair.Value;
                    }
                if (sym != null && last.Check.Symbols.TryGetValue(sym, out TypeId t)) return t;
            }
            return compiler.Environment.Globals.TryGetValue(name, out TypeId g) ? g : TypeId.None;
        }

        private static TypeId FieldType(TypeTable table, TypeId t, string name)
        {
            foreach (ShapeField f in Fields(table, t))
                if (f.Name == name) return f.Type;
            return TypeId.None;
        }

        /// <summary>Fields of a shape, a class instance (with its bases') or a union's non-nil part.</summary>
        private static List<ShapeField> Fields(TypeTable table, TypeId t)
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
