#nullable enable

using System.Collections.Generic;
using System.Text;
using Lluna.Syntax;

namespace Lluna.Emit
{
    /// <summary>
    /// Classes (plan §4.8) lower to the hand-written Lua idiom: the class is a table that is its instances' metatable
    /// (<c>C.__index = C</c>); a base class is reached through the class table's own metatable. The constructor body
    /// becomes <c>C.__init(self, …)</c> and <c>C.new(…)</c> makes the instance (with its final metatable, so methods
    /// called while a base initialises already dispatch to the subclass) and calls it; <c>super.new(…)</c> calls the
    /// base's <c>__init</c>. Properties (<c>get</c>/<c>set</c>) add a lookup function for <c>__index</c>/<c>__newindex</c>,
    /// only in classes that have them (or whose bases do).
    /// </summary>
    internal sealed partial class Lowering
    {
        private sealed class ClassCtx
        {
            public ClassCtx(ClassDecl decl, string name, string? baseName)
            {
                Decl = decl;
                Name = name;
                BaseName = baseName;
            }

            public ClassDecl Decl { get; }
            public string Name { get; }
            public string? BaseName { get; }
            public string Defaults = "";

            /// <summary>The instance fields' defaults, lowered (name → value), in declaration order.</summary>
            public readonly List<KeyValuePair<string, string>> DefaultValues = new List<KeyValuePair<string, string>>();
        }

        private ClassCtx? _class;
        private HashSet<NameNode>? _supers;
        private MemberNode? _ctor; // the constructor being walked
        private bool _inNested;    // inside a function nested in a member body

        private readonly Dictionary<string, ClassDecl> _classesInFile = new Dictionary<string, ClassDecl>();

        private void IndexClasses()
        {
            foreach (Stat s in _tree.Root.Body.Statements)
                if (s is ClassDecl c && !c.IsDeclared) _classesInFile[Text(c.Name)] = c;
        }

        /// <summary>The Lua expression of a base class: its name path without type arguments (<c>Pool&lt;T&gt;</c> → <c>Pool</c>).</summary>
        private IReadOnlyDictionary<ClassDecl, string>? _baseExpressions;

        private string? BaseExpr(ClassDecl c)
        {
            if (_baseExpressions != null && _baseExpressions.TryGetValue(c, out string? foreign)) return foreign; // 'squads.Squad'
            if (!(c.Extends is NamedType n)) return null;
            var sb = new StringBuilder();
            for (int i = 0; i < n.Path.Count; i++) sb.Append(i > 0 ? "." : "").Append(Text(n.Path[i]));
            return sb.ToString();
        }

        private static bool HasProperties(ClassDecl c)
        {
            foreach (MemberNode m in c.Members)
                if (m.Kind == MemberKind.Getter || m.Kind == MemberKind.Setter) return true;
            return false;
        }

        /// <summary>Whether a class or one of its bases in this file has properties; null when a base is outside the file.</summary>
        private bool? PropertiesInChain(ClassDecl c)
        {
            var seen = new HashSet<ClassDecl>();
            for (ClassDecl? at = c; at != null && seen.Add(at);)
            {
                if (HasProperties(at)) return true;
                string? b = BaseExpr(at);
                if (b == null) return false;
                if (!_classesInFile.TryGetValue(b, out at)) return null;
            }
            return false;
        }

        private void ClassBodies(ClassDecl c)
        {
            string name = Text(c.Name);
            var ctx = new ClassCtx(c, name, BaseExpr(c));
            ClassCtx? outer = _class;
            _class = ctx;
            try
            {
                ctx.Defaults = Defaults(c, ctx.DefaultValues);
                Header(c, ctx);
                MemberNode? ctor = null;
                foreach (MemberNode m in c.Members)
                {
                    if (m.Kind == MemberKind.Constructor && ctor == null) ctor = m;
                    Member(m, ctx, m == ctor);
                }
                // the class's 'end': the default constructor when none is written
                Replace(c.Span.End - 3, c.Span.End, ctor != null ? ";" : IsRecord(c) ? RecordConstructor(ctx) : DefaultConstructor(ctx));
            }
            finally
            {
                _class = outer;
            }
        }

        /// <summary>Field defaults as assignments (<c> self.hp = 0</c>), in declaration order, lowered.</summary>
        private string Defaults(ClassDecl c, List<KeyValuePair<string, string>> values)
        {
            var sb = new StringBuilder();
            foreach (MemberNode m in c.Members)
            {
                if (m.Kind != MemberKind.Field || m.DefaultValue == null || (m.Modifiers & Modifiers.Static) != 0) continue;
                string value = LoweredText(m.DefaultValue);
                if (value.IndexOf('\n') >= 0 || value.IndexOf('\r') >= 0)
                {
                    _diagnostics.Error(4016, m.DefaultValue.Span,
                        "The default of field '" + Text(m.Name!) + "' must fit on one line (it is copied into 'new').");
                    continue;
                }
                sb.Append(" self.").Append(Text(m.Name!)).Append(" = ").Append(value.Trim());
                values.Add(new KeyValuePair<string, string>(Text(m.Name!), value.Trim()));
            }
            return sb.ToString();
        }

        private void Header(ClassDecl c, ClassCtx ctx)
        {
            string n = ctx.Name;
            var sb = new StringBuilder("local ").Append(n);
            if (ctx.BaseName == null)
                sb.Append(" = {} ").Append(n).Append(".__index = ").Append(n);
            else
            {
                sb.Append(" = ").Append(G("setmetatable")).Append("({}, { __index = ").Append(ctx.BaseName).Append(" }) ").Append(n).Append(".__index = ").Append(n);
                if (_classesInFile.TryGetValue(ctx.BaseName, out ClassDecl? b))
                {
                    // metamethods are looked up raw in the metatable: a subclass copies its bases'
                    foreach (string mm in InheritedMetamethods(b))
                        sb.Append(' ').Append(n).Append('.').Append(mm).Append(" = ").Append(ctx.BaseName).Append('.').Append(mm);
                }
                else
                {
                    sb.Append(" for k, v in ").Append(G("pairs")).Append('(').Append(ctx.BaseName).Append(") do if ").Append(G("type"))
                      .Append("(k) == \"string\" and k:sub(1, 2) == \"__\" and k ~= \"__index\" and k ~= \"__newindex\" and k ~= \"__get\" and ")
                      .Append("k ~= \"__set\" and k ~= \"__init\" and ").Append(G("rawget")).Append('(').Append(n).Append(", k) == nil then ")
                      .Append(G("rawset")).Append('(').Append(n).Append(", k, v) end end");
                }
            }
            bool? props = PropertiesInChain(c);
            if (props != false)
            {
                string body = PropertyTables(ctx);
                if (props == null) sb.Append(" if ").Append(G("rawget")).Append('(').Append(ctx.BaseName).Append(", \"__get\") ~= nil then").Append(body).Append(" end");
                else sb.Append(body);
            }
            Replace(c.Span.Start, c.HeaderEnd, sb.Append(';').ToString());
        }

        /// <summary>Getter/setter tables (chained to the base's) and the <c>__index</c>/<c>__newindex</c> functions that use them.</summary>
        private string PropertyTables(ClassCtx ctx)
        {
            string n = ctx.Name, set = G("setmetatable"), raw = G("rawset");
            string get = ctx.BaseName == null ? "{}" : set + "({}, { __index = " + ctx.BaseName + ".__get })";
            string put = ctx.BaseName == null ? "{}" : set + "({}, { __index = " + ctx.BaseName + ".__set })";
            return " " + n + ".__get = " + get + " " + n + ".__set = " + put +
                   " " + n + ".__index = function(t, k) local g = " + n + ".__get[k] if g ~= nil then return g(t) end return " + n + "[k] end" +
                   " " + n + ".__newindex = function(t, k, v) local s = " + n + ".__set[k] if s ~= nil then s(t, v) else " + raw + "(t, k, v) end end";
        }

        private List<string> InheritedMetamethods(ClassDecl b)
        {
            var names = new List<string>();
            var seen = new HashSet<ClassDecl>();
            for (ClassDecl? at = b; at != null && seen.Add(at);)
            {
                foreach (MemberNode m in at.Members)
                    if (m.Kind == MemberKind.Method && m.Name != null && Text(m.Name).StartsWith("__", System.StringComparison.Ordinal) &&
                        (m.Modifiers & Modifiers.Static) == 0 && !names.Contains(Text(m.Name)))
                        names.Add(Text(m.Name));
                string? next = BaseExpr(at);
                at = next != null && _classesInFile.TryGetValue(next, out ClassDecl? nb) ? nb : null;
            }
            return names;
        }

        /// <summary><c>function C.new(...)</c>: the instance with its final metatable, initialised by <c>C.__init</c>.</summary>
        private string NewFunction(ClassCtx ctx) =>
            "function " + ctx.Name + ".new(...) local self = " + G("setmetatable") + "({}, " + ctx.Name + ") " + ctx.Name + ".__init(self, ...) return self end";

        private bool IsRecord(ClassDecl c)
        {
            foreach (AttributeNode a in c.Attributes)
                if (Text(a.Name) == "record") return true;
            return false;
        }

        /// <summary>
        /// A <c>@record</c> class's <c>new(fields)</c> (plan §12.6 D7): each instance field from the table, its default when
        /// the table has none; a base record initialises its own fields from the same table.
        /// </summary>
        private string RecordConstructor(ClassCtx ctx)
        {
            string n = ctx.Name;
            const string t = "__lluna_t"; // not 't': the defaults may use the file's own names
            var sb = new StringBuilder("function ").Append(n).Append(".__init(self, ").Append(t).Append(") if ").Append(t).Append(" == nil then ")
                .Append(t).Append(" = {} end");
            if (ctx.BaseName != null) sb.Append(' ').Append(ctx.BaseName).Append(".__init(self, ").Append(t).Append(')');
            foreach (MemberNode m in ctx.Decl.Members)
            {
                if (m.Kind != MemberKind.Field || (m.Modifiers & Modifiers.Static) != 0 || m.Name == null) continue;
                string name = Text(m.Name);
                string key = TokenKinds.IsReservedWord(name) ? KeywordKey(name) : "." + name;
                string? value = null;
                foreach (var d in ctx.DefaultValues)
                    if (d.Key == name) value = d.Value;
                if (value == null) sb.Append(" self").Append(key).Append(" = ").Append(t).Append(key);
                else sb.Append(" if ").Append(t).Append(key).Append(" == nil then self").Append(key).Append(" = ").Append(value)
                       .Append(" else self").Append(key).Append(" = ").Append(t).Append(key).Append(" end");
            }
            return sb.Append(" end ").Append(NewFunction(ctx)).ToString();
        }


        private string DefaultConstructor(ClassCtx ctx)
        {
            string n = ctx.Name;
            string init = ctx.BaseName == null
                ? "function " + n + ".__init(self)" + ctx.Defaults + " end"
                : "function " + n + ".__init(self, ...) " + ctx.BaseName + ".__init(self, ...)" + ctx.Defaults + " end";
            return init + " " + NewFunction(ctx);
        }

        private void Member(MemberNode m, ClassCtx ctx, bool isCtor)
        {
            string n = ctx.Name;
            bool isStatic = (m.Modifiers & Modifiers.Static) != 0;
            switch (m.Kind)
            {
                case MemberKind.Field:
                    if (isStatic && m.DefaultValue != null)
                    {
                        Replace(m.Span.Start, m.Name!.Span.Start, n + ".");
                        Replace(m.Name.Span.End, m.DefaultValue.Span.Start, " = ");
                        Expr(m.DefaultValue);
                        Replace(m.DefaultValue.Span.End, m.DefaultValue.Span.End, ";");
                    }
                    else
                    {
                        Replace(m.Span, ""); // instance fields live in the instances (defaults are set by 'new')
                    }
                    return;
                case MemberKind.Constructor:
                {
                    if (!isCtor) { Replace(m.Span, ""); return; } // a second 'new' (reported)
                    bool hasParams = m.Parameters.Count > 0;
                    Replace(m.Span.Start, m.OpenParen + 1, "function " + n + ".__init(self" + (hasParams ? ", " : ""));
                    Replace(m.CloseParen, m.CloseParen, ctx.BaseName == null ? ctx.Defaults + ";" : ";");
                    ParamChecks(m.Function!, n + ".new");
                    Body(m, ctor: true);
                    Replace(m.Span.End, m.Span.End, " " + NewFunction(ctx));
                    return;
                }
                case MemberKind.Method:
                    if (m.Function == null)
                    {
                        Replace(m.Span, ""); // abstract: nothing at run time
                        return;
                    }
                    Replace(m.Span.Start, m.Name!.Span.Start, "function " + n + (isStatic ? "." : ":"));
                    ParamChecks(m.Function, n + (isStatic ? "." : ":") + Text(m.Name));
                    Body(m, ctor: false);
                    return;
                case MemberKind.Getter:
                    Replace(m.Span.Start, m.CloseParen, n + ".__get." + Text(m.Name!) + " = function(self)");
                    Body(m, ctor: false);
                    return;
                case MemberKind.Setter:
                    Replace(m.Span.Start, m.OpenParen + 1, n + ".__set." + Text(m.Name!) + " = function(self, ");
                    ParamChecks(m.Function!, n + "." + Text(m.Name!));
                    Body(m, ctor: false);
                    return;
            }
        }

        private void Body(MemberNode m, bool ctor)
        {
            MemberNode? outerCtor = _ctor;
            bool outerNested = _inNested;
            _ctor = ctor ? m : null;
            _inNested = false;
            _loopLabels.Add(0);
            try { Block(m.Function!.Body); }
            finally
            {
                _loopLabels.RemoveAt(_loopLabels.Count - 1);
                _ctor = outerCtor;
                _inNested = outerNested;
            }
        }

        /// <summary>
        /// <c>super.new(a)</c> (the first statement of a constructor) → <c>B.__init(self, a)</c> plus the field defaults;
        /// <c>super.m(self, a)</c> → <c>B.m(self, a)</c>; <c>super:m(a)</c> → <c>B.m(self, a)</c>.
        /// </summary>
        private bool SuperCall(CallExpr c, bool statement)
        {
            if (_class?.BaseName == null) return false;
            string b = _class.BaseName;
            if (c.Method == null && c.Callee is FieldExpr f && f.Target is NameExpr n && IsSuper(n))
            {
                if (Text(f.Name) == "new" && statement && _ctor != null && !_inNested)
                {
                    CallWithSelf(c, f.Span.End, b + ".__init");
                    Replace(c.Span.End, c.Span.End, _class.Defaults + ";");
                    return true;
                }
                Replace(n.Span, b);
                Exprs(c.Arguments);
                return true;
            }
            if (c.Method != null && c.Callee is NameExpr sn && IsSuper(sn))
            {
                CallWithSelf(c, c.TypeArgs.Count > 0 ? c.TypeArgs[c.TypeArgs.Count - 1].Span.End : c.Method.Span.End, b + "." + Text(c.Method));
                return true;
            }
            return false;
        }

        /// <summary>Rewrites the call so that it calls <paramref name="function"/> with <c>self</c> first (<c>f"x"</c> and <c>f{}</c> too).</summary>
        private void CallWithSelf(CallExpr c, int afterCallee, string function)
        {
            System.ReadOnlySpan<byte> src = _src.Bytes;
            int at = afterCallee;
            int argsStart = c.Arguments.Count > 0 ? c.Arguments[0].Span.Start : c.Span.End;
            while (at < argsStart && src[at] != (byte)'(') at++; // past blanks and the '>' of '::<...>'
            if (at < argsStart || (c.Arguments.Count == 0 && at < c.Span.End && src[at] == (byte)'('))
            {
                Replace(c.Span.Start, at + 1, function + "(self" + (c.Arguments.Count > 0 ? ", " : ""));
                Exprs(c.Arguments);
                return;
            }
            // a string or table argument without parentheses
            Replace(c.Span.Start, argsStart, function + "(self, ");
            Exprs(c.Arguments);
            Replace(c.Span.End, c.Span.End, ")");
        }

        private bool IsSuper(NameExpr n)
        {
            _supers ??= new HashSet<NameNode>(_bind.Supers);
            return _supers.Contains(n.Name);
        }
    }
}
