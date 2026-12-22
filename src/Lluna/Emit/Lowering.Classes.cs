#nullable enable

using System.Collections.Generic;
using System.Text;
using Lluna.Syntax;

namespace Lluna.Emit
{
    /// <summary>
    /// Classes (plan §4.8) lower to the hand-written Lua idiom: the class is a table that is its instances' metatable
    /// (<c>C.__index = C</c>); a base class is reached through the class table's own metatable. Properties
    /// (<c>get</c>/<c>set</c>) add a lookup function for <c>__index</c>/<c>__newindex</c>, only in classes that have them.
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
        }

        private ClassCtx? _class;
        private HashSet<NameNode>? _supers;
        private MemberNode? _ctor; // the constructor being walked (its 'return's give self back)
        private bool _inNested;    // inside a function nested in a member body

        private readonly Dictionary<string, ClassDecl> _classesInFile = new Dictionary<string, ClassDecl>();

        private void IndexClasses()
        {
            foreach (Stat s in _tree.Root.Body.Statements)
                if (s is ClassDecl c && !c.IsDeclared) _classesInFile[Text(c.Name)] = c;
        }

        /// <summary>The Lua expression of a base class: its name path without type arguments (<c>Pool&lt;T&gt;</c> → <c>Pool</c>).</summary>
        private string? BaseExpr(ClassDecl c)
        {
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
            string? baseName = BaseExpr(c);
            var ctx = new ClassCtx(c, name, baseName);
            ClassCtx? outer = _class;
            _class = ctx;
            try
            {
                if (c.Export == ExportMode.Export)
                    _diagnostics.Error(9004, c.Name.Span, "'export class' is not supported yet by this compiler version (modules arrive in L5).");
                ctx.Defaults = Defaults(c);
                Header(c, ctx);
                MemberNode? ctor = null;
                foreach (MemberNode m in c.Members)
                {
                    Member(m, ctx);
                    if (m.Kind == MemberKind.Constructor && ctor == null) ctor = m;
                }
                // the class's 'end': the default constructor when none is written
                int endStart = c.Span.End - 3;
                Replace(endStart, c.Span.End, ctor == null ? DefaultConstructor(ctx) : "");
            }
            finally
            {
                _class = outer;
            }
        }

        /// <summary>Field defaults as assignments (<c> self.hp = 0</c>), in declaration order; their text keeps its erasures.</summary>
        private string Defaults(ClassDecl c)
        {
            var sb = new StringBuilder();
            foreach (MemberNode m in c.Members)
            {
                if (m.Kind != MemberKind.Field || m.DefaultValue == null || (m.Modifiers & Modifiers.Static) != 0) continue;
                string value = Erased(m.DefaultValue.Span);
                if (value.IndexOf('\n') >= 0 || value.IndexOf('\r') >= 0 || value.Contains("--"))
                {
                    _diagnostics.Error(4014, m.DefaultValue.Span,
                        "The default of field '" + Text(m.Name!) + "' must fit on one line without comments (it is copied into 'new').");
                    continue;
                }
                sb.Append(" self.").Append(Text(m.Name!)).Append(" = ").Append(value.Trim());
            }
            return sb.ToString();
        }

        /// <summary>The source text of <paramref name="span"/> with its type syntax erased (no lowering inside: defaults are plain values).</summary>
        private string Erased(Text.TextSpan span)
        {
            byte[] bytes = _src.Bytes.Slice(span.Start, span.Length).ToArray();
            foreach (Text.TextSpan e in _tree.Erasures)
            {
                int from = System.Math.Max(e.Start, span.Start), to = System.Math.Min(e.End, span.End);
                for (int i = from; i < to; i++)
                    if (bytes[i - span.Start] != (byte)'\n' && bytes[i - span.Start] != (byte)'\r') bytes[i - span.Start] = (byte)' ';
            }
            return Encoding.UTF8.GetString(bytes);
        }

        private void Header(ClassDecl c, ClassCtx ctx)
        {
            string n = ctx.Name;
            var sb = new StringBuilder("local ").Append(n);
            if (ctx.BaseName == null)
                sb.Append(" = {} ").Append(n).Append(".__index = ").Append(n);
            else
            {
                sb.Append(" = setmetatable({}, { __index = ").Append(ctx.BaseName).Append(" }) ").Append(n).Append(".__index = ").Append(n);
                if (_classesInFile.TryGetValue(ctx.BaseName, out ClassDecl? b))
                {
                    // metamethods are looked up raw in the metatable: a subclass copies its bases'
                    foreach (string mm in InheritedMetamethods(b))
                        sb.Append(' ').Append(n).Append('.').Append(mm).Append(" = ").Append(ctx.BaseName).Append('.').Append(mm);
                }
                else
                {
                    sb.Append(" for k, v in pairs(").Append(ctx.BaseName).Append(") do if type(k) == \"string\" and k:sub(1, 2) == \"__\" and ")
                      .Append("k ~= \"__index\" and k ~= \"__newindex\" and k ~= \"__get\" and k ~= \"__set\" and rawget(").Append(n)
                      .Append(", k) == nil then rawset(").Append(n).Append(", k, v) end end");
                }
            }
            bool? props = PropertiesInChain(c);
            if (props != false)
            {
                string body = PropertyTables(ctx);
                if (props == null) sb.Append(" if rawget(").Append(ctx.BaseName).Append(", \"__get\") ~= nil then").Append(body).Append(" end");
                else sb.Append(body);
            }
            Replace(c.Span.Start, c.HeaderEnd, sb.ToString());
        }

        /// <summary>Getter/setter tables (chained to the base's) and the <c>__index</c>/<c>__newindex</c> functions that use them.</summary>
        private static string PropertyTables(ClassCtx ctx)
        {
            string n = ctx.Name;
            string get = ctx.BaseName == null ? "{}" : "setmetatable({}, { __index = " + ctx.BaseName + ".__get })";
            string set = ctx.BaseName == null ? "{}" : "setmetatable({}, { __index = " + ctx.BaseName + ".__set })";
            return " " + n + ".__get = " + get + " " + n + ".__set = " + set +
                   " " + n + ".__index = function(t, k) local g = " + n + ".__get[k] if g ~= nil then return g(t) end return " + n + "[k] end" +
                   " " + n + ".__newindex = function(t, k, v) local s = " + n + ".__set[k] if s ~= nil then s(t, v) else rawset(t, k, v) end end";
        }

        private List<string> InheritedMetamethods(ClassDecl b)
        {
            var names = new List<string>();
            var seen = new HashSet<ClassDecl>();
            for (ClassDecl? at = b; at != null && seen.Add(at);)
            {
                foreach (MemberNode m in at.Members)
                    if (m.Kind == MemberKind.Method && m.Name != null && Text(m.Name).StartsWith("__", System.StringComparison.Ordinal) &&
                        !names.Contains(Text(m.Name)))
                        names.Add(Text(m.Name));
                string? next = BaseExpr(at);
                at = next != null && _classesInFile.TryGetValue(next, out ClassDecl? nb) ? nb : null;
            }
            return names;
        }

        private string DefaultConstructor(ClassCtx ctx)
        {
            string n = ctx.Name;
            return ctx.BaseName == null
                ? "function " + n + ".new() local self = setmetatable({}, " + n + ")" + ctx.Defaults + " return self end"
                : "function " + n + ".new(...) local self = setmetatable(" + ctx.BaseName + ".new(...), " + n + ")" + ctx.Defaults + " return self end";
        }

        private void Member(MemberNode m, ClassCtx ctx)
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
                    }
                    else
                    {
                        Replace(m.Span, ""); // instance fields live in the instances (defaults are set by 'new')
                    }
                    return;
                case MemberKind.Constructor:
                {
                    Replace(m.Span.Start, m.OpenParen, "function " + n + ".new");
                    string start = ctx.BaseName == null ? " local self = setmetatable({}, " + n + ")" + ctx.Defaults : " local self";
                    Replace(m.CloseParen, m.CloseParen, start);
                    Body(m, ctor: true);
                    Block body = m.Function!.Body;
                    bool endsInReturn = body.Return != null;
                    Replace(m.Span.End - 3, m.Span.End - 3, endsInReturn ? "" : "return self ");
                    return;
                }
                case MemberKind.Method:
                    if (m.Function == null)
                    {
                        Replace(m.Span, ""); // abstract: nothing at run time
                        return;
                    }
                    Replace(m.Span.Start, m.Name!.Span.Start, "function " + n + (isStatic ? "." : ":"));
                    Body(m, ctor: false);
                    return;
                case MemberKind.Getter:
                    Replace(m.Span.Start, m.CloseParen, n + ".__get." + Text(m.Name!) + " = function(self)");
                    Body(m, ctor: false);
                    return;
                case MemberKind.Setter:
                    Replace(m.Span.Start, m.OpenParen + 1, n + ".__set." + Text(m.Name!) + " = function(self, ");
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
            try { Block(m.Function!.Body); }
            finally
            {
                _ctor = outerCtor;
                _inNested = outerNested;
            }
        }

        /// <summary>Inside a constructor, <c>return</c> gives the instance back.</summary>
        private void ConstructorReturn(ReturnStat r)
        {
            if (_ctor != null && !_inNested && r.Values.Count == 0) Replace(r.Span, "return self");
        }

        /// <summary>
        /// <c>super.new(a)</c> (a statement in a constructor) → <c>self = setmetatable(B.new(a), C)</c> plus the
        /// field defaults; <c>super.m(self, a)</c> → <c>B.m(self, a)</c>; <c>super:m(a)</c> → <c>B.m(self, a)</c>.
        /// </summary>
        private bool SuperCall(CallExpr c, bool statement)
        {
            if (_class?.BaseName == null) return false;
            string b = _class.BaseName;
            if (c.Method == null && c.Callee is FieldExpr f && f.Target is NameExpr n && IsSuper(n))
            {
                if (Text(f.Name) == "new" && statement && _ctor != null && !_inNested)
                {
                    Replace(f.Span, "self = setmetatable(" + b + ".new");
                    Replace(c.Span.End, c.Span.End, ", " + _class.Name + ")" + _class.Defaults);
                }
                else
                {
                    Replace(n.Span, b);
                }
                Exprs(c.Arguments);
                return true;
            }
            if (c.Method != null && c.Callee is NameExpr sn && IsSuper(sn))
            {
                // super:m(a) → B.m(self, a)
                int open = OpenParenOf(c);
                if (open >= c.Span.End)
                {
                    _diagnostics.Error(9004, c.Span, "'super:" + Text(c.Method) + "' needs parentheses around its arguments.");
                    return true;
                }
                Replace(c.Span.Start, open + 1, b + "." + Text(c.Method) + "(self" + (c.Arguments.Count > 0 ? ", " : ""));
                Exprs(c.Arguments);
                return true;
            }
            return false;
        }

        private bool IsSuper(NameExpr n)
        {
            _supers ??= new HashSet<NameNode>(_bind.Supers);
            return _supers.Contains(n.Name);
        }

        /// <summary>The '(' of a method call's arguments (after the method name and any '::&lt;...&gt;').</summary>
        private int OpenParenOf(CallExpr c)
        {
            int at = c.Method!.Span.End;
            System.ReadOnlySpan<byte> src = _src.Bytes;
            while (at < c.Span.End && src[at] != (byte)'(') at++;
            return at;
        }
    }
}
