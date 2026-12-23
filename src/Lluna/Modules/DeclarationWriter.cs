#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Lluna.Checking;
using Lluna.Diagnostics;
using Lluna.Syntax;
using Lluna.Text;
using Lluna.Types;

namespace Lluna.Modules
{
    /// <summary>
    /// Writes a module as a declaration file (plan §4.14 item 2, <c>lluna --declarations</c>): its exported types as
    /// <c>declare type/class/enum</c>, and the fields of its value as <c>declare function</c> / <c>declare global</c>.
    /// Requiring the <c>.d.lluna</c> gives the same types as requiring the module. Types that are not exported are
    /// written out structurally (a class becomes its shape, a distinct type its base, an enum member its literal).
    /// </summary>
    public static class DeclarationWriter
    {
        /// <summary>The <c>.d.lluna</c> text of a checked file, or null (reported) when its value is not a table.</summary>
        public static string? Write(CheckResult check, DiagnosticBag diagnostics)
        {
            var w = new Writer(check.Table, check.Module);
            return w.Run(diagnostics);
        }

        private sealed class Writer
        {
            private readonly TypeTable _t;
            private readonly ModuleInfo _m;
            private readonly Dictionary<int, string> _names = new Dictionary<int, string>();
            private readonly Dictionary<int, string> _classNames = new Dictionary<int, string>(); // class declaration node → exported name
            private readonly List<(string Name, HashSet<int> Members)> _enumSets = new List<(string, HashSet<int>)>();
            private readonly HashSet<int> _expanding = new HashSet<int>(); // structural expansions in progress (recursive types)
            private readonly StringBuilder _sb = new StringBuilder();

            public Writer(TypeTable table, ModuleInfo module)
            {
                _t = table;
                _m = module;
                foreach (string name in module.Order)
                {
                    TypeId alias = module.Types[name];
                    _names[alias.Index] = name;
                    TypeId target = _t.Resolve(alias);
                    TypeInfo ti = _t[target];
                    if (ti.Kind == TypeKind.Distinct && ti.Int == TypeTable.ClassMarker)
                    {
                        if (ti.Value.IsNone && ti.Text == name) _classNames[target.Index] = name; // 'export type S2 = Squad' is not the owner
                        continue;
                    }
                    if (ti.Kind == TypeKind.Distinct && ti.Int != 1)
                    {
                        if (ti.Text == name) _names[target.Index] = name;
                        continue;
                    }
                    if (_m.Enums.ContainsKey(name) && ti.Kind == TypeKind.Union)
                    {
                        var set = new HashSet<int>();
                        foreach (TypeId m in ti.Members) set.Add(m.Index);
                        _enumSets.Add((name, set));
                    }
                    bool composite = ti.Kind == TypeKind.Shape || ti.Kind == TypeKind.Map || ti.Kind == TypeKind.Array || ti.Kind == TypeKind.Tuple ||
                                     ti.Kind == TypeKind.Func || ti.Kind == TypeKind.Union || ti.Kind == TypeKind.Intersection;
                    if (composite && _t[alias].TypeParams.Length == 0 && !_names.ContainsKey(target.Index)) _names[target.Index] = name; // not 'integer'
                }
            }

            public string? Run(DiagnosticBag diagnostics)
            {
                _sb.Append("-- Declarations of '").Append(System.IO.Path.GetFileName(_m.Path)).Append("' (written by Lluna ")
                   .Append(LlunaInfo.Version).Append(").\n");
                foreach (string name in _m.Order) Type(name);
                TypeInfo value = _t.Info(_m.Value);
                if (value.Kind == TypeKind.Shape)
                {
                    foreach (ShapeField f in value.Fields) Value(f);
                }
                else if (value.Kind != TypeKind.BoolLiteral && value.Kind != TypeKind.Any && value.Kind != TypeKind.Error)
                {
                    diagnostics.Error(3013, new TextSpan(0, 0),
                        "Module '" + _m.Path + "' returns '" + _t.Display(_m.Value) + "': a declaration file can only describe a table (return one).");
                    return null;
                }
                return _sb.ToString();
            }

            // ---------------------------------------------------------- declarations

            private void Type(string name)
            {
                TypeId alias = _m.Types[name];
                TypeInfo a = _t[alias];
                TypeId target = _t.Resolve(alias);
                TypeInfo info = _t[target];
                if (_m.Enums.TryGetValue(name, out EnumLayout? layout))
                {
                    if (layout.IsFlags) _sb.Append("@flags\n");
                    _sb.Append("declare enum ").Append(name).Append(layout.IsString ? "" : ": integer").Append('\n');
                    for (int i = 0; i < layout.Members.Count; i++)
                        _sb.Append(i == 0 ? "  " : ", ").Append(layout.Members[i].Name).Append(" = ").Append(Literal(layout.Members[i]));
                    _sb.Append(layout.Members.Count > 0 ? "\nend\n" : "end\n");
                    return;
                }
                if (info.Kind == TypeKind.Distinct && info.Int == TypeTable.ClassMarker && _classNames.TryGetValue(target.Index, out string? owner) && owner == name)
                {
                    Class(name, target, info);
                    return;
                }
                _sb.Append("declare type ").Append(name).Append(TypeParams(a.TypeParams)).Append(" = ");
                if (info.Kind == TypeKind.Distinct && info.Int == 0 && info.Text == name)
                    _sb.Append(info.Bool ? "distinct opaque " : "distinct ").Append(Text(info.Element));
                else
                    _sb.Append(Text(target, top: !_names.TryGetValue(target.Index, out string? other) || other == name)); // 'Id2 = Id' names Id
                _sb.Append('\n');
            }

            private static string Literal(EnumMember m) =>
                m.IsString ? EnumLayout.Quote(m.Text!) : m.Integer.ToString(CultureInfo.InvariantCulture);

            private void Class(string name, TypeId instance, TypeInfo info)
            {
                _sb.Append("declare class ").Append(name).Append(TypeParams(info.TypeParams));
                ShapeField[] inherited = Array.Empty<ShapeField>();
                if (!info.Key.IsNone)
                {
                    _sb.Append(" extends ").Append(Text(info.Key));
                    TypeInfo b = _t.Info(info.Key);
                    if (b.Kind == TypeKind.Shape) inherited = b.Fields;
                }
                _sb.Append('\n');
                _m.Classes.TryGetValue(name, out ModuleInfo.ClassFacts? facts);
                TypeInfo shape = _t[info.Element];
                if (shape.Kind == TypeKind.Shape)
                    foreach (ShapeField f in shape.Fields)
                    {
                        if (facts != null && facts.Hidden.Contains(f.Name)) continue; // private and protected members stay inside
                        if (!Literals.IsName(f.Name))
                        {
                            _sb.Append("  -- left out '").Append(f.Name).Append("': not a Lua name\n");
                            continue;
                        }
                        bool same = false;
                        foreach (ShapeField g in inherited) if (g.Name == f.Name && g.Type == f.Type) same = true;
                        if (same) continue;
                        TypeInfo ft = _t[f.Type];
                        if (ft.Kind == TypeKind.Func && ft.Params.Length > 0 && ft.Params[0].Name == "self")
                            _sb.Append("  ").Append(f.Name).Append(Signature(ft, 1)).Append('\n');
                        else
                            _sb.Append("  ").Append(f.Readonly ? "readonly " : "").Append(f.Name).Append(f.Optional ? "?: " : ": ").Append(Text(f.Type)).Append('\n');
                    }
                _sb.Append("end\n");
            }

            private void Value(ShapeField f)
            {
                if (_m.Enums.ContainsKey(f.Name)) return; // its 'declare enum' gives the module that field
                if (!Literals.IsName(f.Name))
                {
                    _sb.Append("-- left out '").Append(f.Name).Append("': not a Lua name\n");
                    return;
                }
                foreach (var pair in _m.Classes)
                {
                    if (_t.Resolve(f.Type) != _t.Resolve(pair.Value.Value)) continue;
                    // a class's table: 'new' (unless abstract), statics and methods, without private and protected ones
                    TypeInfo v = _t.Info(pair.Value.Value);
                    var sb = new StringBuilder("{ ");
                    int n = 0;
                    if (v.Kind == TypeKind.Shape)
                        foreach (ShapeField g in v.Fields)
                        {
                            if (pair.Value.Hidden.Contains(g.Name) || (g.Name == "new" && pair.Value.IsAbstract) || !Literals.IsName(g.Name)) continue;
                            // a method's 'self' type is its receiver outside the class: 'fun(self: Exp, o: Exp): Exp'
                            TypeId type = g.Type;
                            TypeInfo gi = _t[type];
                            if (gi.Kind == TypeKind.Func && gi.Params.Length > 0 && gi.Params[0].Name == "self" && _t.MentionsSelf(type))
                                type = _t.SubstituteSelf(type, gi.Params[0].Type);
                            sb.Append(n++ > 0 ? ", " : "").Append(g.Readonly ? "readonly " : "").Append(g.Name).Append(g.Optional ? "?: " : ": ").Append(Text(type));
                        }
                    _sb.Append("declare global ").Append(f.Name).Append(": ").Append(n > 0 ? sb.Append(" }").ToString() : "{}").Append('\n');
                    return;
                }
                TypeInfo ft = _t[f.Type];
                if (ft.Kind == TypeKind.Func)
                {
                    _sb.Append("declare function ").Append(f.Name).Append(Signature(ft, 0)).Append('\n');
                    return;
                }
                if (ft.Kind == TypeKind.Intersection)
                {
                    bool allFunctions = true;
                    foreach (TypeId m in ft.Members) if (_t[m].Kind != TypeKind.Func) allFunctions = false;
                    if (allFunctions)
                    {
                        foreach (TypeId m in ft.Members) _sb.Append("declare function ").Append(f.Name).Append(Signature(_t[m], 0)).Append('\n');
                        return;
                    }
                }
                _sb.Append("declare global ").Append(f.Name).Append(": ").Append(Text(f.Type, top: true)).Append('\n');
            }

            private string TypeParams(TypeId[] ps)
            {
                if (ps.Length == 0) return "";
                var sb = new StringBuilder("<");
                for (int i = 0; i < ps.Length; i++)
                {
                    TypeInfo p = _t[ps[i]];
                    sb.Append(i > 0 ? ", " : "").Append(p.Text);
                    if (!p.Element.IsNone) sb.Append(": ").Append(Text(p.Element));
                    if (!p.Value.IsNone) sb.Append(" = ").Append(Text(p.Value));
                }
                return sb.Append('>').ToString();
            }

            /// <summary><c>&lt;T&gt;(a: A, ...: V): R</c>, without the first <paramref name="skip"/> parameters (<c>self</c>).</summary>
            private string Signature(TypeInfo fn, int skip)
            {
                var sb = new StringBuilder(TypeParams(fn.TypeParams)).Append('(');
                for (int i = skip; i < fn.Params.Length; i++)
                {
                    FuncParam p = fn.Params[i];
                    sb.Append(i > skip ? ", " : "").Append(p.Name ?? "_" + i.ToString(CultureInfo.InvariantCulture)).Append(p.Optional ? "?: " : ": ").Append(Text(p.Type));
                }
                if (!fn.VarargParam.IsNone) sb.Append(fn.Params.Length > skip ? ", " : "").Append("...: ").Append(Text(fn.VarargParam));
                return sb.Append("): ").Append(Pack(fn.Results)).ToString();
            }

            private string Pack(TypePack pack)
            {
                if (pack.Alternatives != null)
                {
                    var alts = new StringBuilder();
                    foreach (TypePack alt in pack.Alternatives)
                    {
                        if (alts.Length > 0) alts.Append(" | ");
                        string one = alt.Count == 0 && !alt.HasTail ? "()" : Pack(alt);
                        alts.Append(alt.Count == 1 && !alt.HasTail ? "(" + one + ")" : one);
                    }
                    return alts.ToString();
                }
                if (pack.Count == 0 && !pack.HasTail) return "void";
                if (pack.Count == 1 && !pack.HasTail) return Text(pack.Types[0]);
                var sb = new StringBuilder("(");
                for (int i = 0; i < pack.Count; i++) sb.Append(i > 0 ? ", " : "").Append(Text(pack.Types[i]));
                if (pack.HasTail) sb.Append(pack.Count > 0 ? ", " : "").Append("...: ").Append(Text(pack.Tail));
                return sb.Append(')').ToString();
            }

            // ---------------------------------------------------------- types

            private string Text(TypeId t, bool top = false, int depth = 0)
            {
                if (t.IsNone) return "any";
                if (depth > 64) return "any";
                if (!top && _names.TryGetValue(t.Index, out string? named)) return named;
                TypeInfo info = _t[t];
                switch (info.Kind)
                {
                    case TypeKind.Any: case TypeKind.Error: return "any";
                    case TypeKind.Unknown: return "unknown";
                    case TypeKind.Never: return "never";
                    case TypeKind.Nil: return "nil";
                    case TypeKind.Boolean: return "boolean";
                    case TypeKind.Integer: return "integer";
                    case TypeKind.Float: return "float";
                    case TypeKind.Number: return "number";
                    case TypeKind.String: return "string";
                    case TypeKind.Table: return "table";
                    case TypeKind.Function: return "function";
                    case TypeKind.Thread: return "thread";
                    case TypeKind.Userdata: return "userdata";
                    case TypeKind.BoolLiteral: return info.Bool ? "true" : "false";
                    case TypeKind.IntLiteral: return info.Int.ToString(CultureInfo.InvariantCulture);
                    case TypeKind.FloatLiteral: return TypeTable.FormatFloat(info.Float);
                    case TypeKind.StringLiteral: return EnumLayout.Quote(info.Text!);
                    case TypeKind.TypeParam: return info.Text ?? "any";
                    case TypeKind.Range: return Text(info.Element, false, depth + 1) + " range " + Text(info.Members[0], false, depth + 1) + " .. " + Text(info.Members[1], false, depth + 1);
                    case TypeKind.Alias:
                        if (!info.Key.IsNone && info.Members.Length > 0 && _names.TryGetValue(info.Key.Index, out string? generic))
                            return generic + "<" + List(info.Members, depth) + ">";
                        return Expand(t, _t.Resolve(t), depth);
                    case TypeKind.Distinct:
                        switch (info.Int)
                        {
                            case TypeTable.ClassMarker:
                                if (!info.Value.IsNone && _classNames.TryGetValue(info.Value.Index, out string? cls))
                                    return cls + "<" + List(info.Members, depth) + ">";
                                if (info.Value.IsNone && _classNames.TryGetValue(t.Index, out string? own))
                                    return info.TypeParams.Length == 0 ? own : own + "<" + List(info.TypeParams, depth) + ">";
                                return info.Element.IsNone ? "any" : Expand(t, info.Element, depth); // not exported: its shape
                            case 2: return "integer"; // a flags enum that is not exported
                            default: return Text(info.Element, false, depth + 1); // enum member or distinct: its base
                        }
                    case TypeKind.Array:
                        return (info.Readonly ? "readonly " : "") + Wrap(info.Element, depth) + "[]";
                    case TypeKind.Map:
                        return (info.Readonly ? "readonly " : "") + "{[" + Text(info.Key, false, depth + 1) + "]: " + Text(info.Element, false, depth + 1) + "}";
                    case TypeKind.Tuple:
                        return (info.Readonly ? "readonly [" : "[") + List(info.Members, depth) + "]";
                    case TypeKind.Shape:
                    {
                        var sb = new StringBuilder("{ ");
                        int written = 0;
                        for (int i = 0; i < info.Fields.Length; i++)
                        {
                            ShapeField f = info.Fields[i];
                            if (!Literals.IsName(f.Name)) continue; // a key that is not a name cannot be written as a field
                            sb.Append(written++ > 0 ? ", " : "").Append(f.Readonly ? "readonly " : "").Append(f.Name).Append(f.Optional ? "?: " : ": ")
                              .Append(Text(f.Type, false, depth + 1));
                        }
                        if (!info.Key.IsNone)
                            sb.Append(written++ > 0 ? ", " : "").Append('[').Append(Text(info.Key, false, depth + 1)).Append("]: ")
                              .Append(Text(info.Value, false, depth + 1));
                        return sb.Append(written == 0 ? "}" : " }").ToString();
                    }
                    case TypeKind.Func:
                        return "fun" + Signature(info, 0);
                    case TypeKind.Union:
                    case TypeKind.Intersection:
                    {
                        var parts = new List<string>();
                        bool optional = false;
                        var members = new List<TypeId>(info.Members);
                        if (info.Kind == TypeKind.Union)
                            foreach (var (name, set) in _enumSets)
                            {
                                // 'Stance?' = the members of Stance and nil: write the enum's name, not its literals
                                int found = 0;
                                foreach (TypeId m in members) if (set.Contains(m.Index)) found++;
                                if (found != set.Count || set.Count == 0) continue;
                                members.RemoveAll(m => set.Contains(m.Index));
                                parts.Add(name);
                            }
                        foreach (TypeId m in members)
                        {
                            if (info.Kind == TypeKind.Union && _t[m].Kind == TypeKind.Nil) { optional = true; continue; }
                            parts.Add(Wrap(m, depth));
                        }
                        string body = string.Join(info.Kind == TypeKind.Union ? " | " : " & ", parts);
                        if (!optional) return body;
                        return parts.Count == 1 ? body + "?" : "(" + body + ")?";
                    }
                    default:
                        return _t.Display(t); // keyof, indexed access...
                }
            }

            /// <summary>A type written out structurally; a type met again inside itself (recursive, not exported) becomes <c>any</c>.</summary>
            private string Expand(TypeId node, TypeId inner, int depth)
            {
                if (!_expanding.Add(node.Index)) return "any";
                try
                {
                    return Text(inner, false, depth + 1);
                }
                finally
                {
                    _expanding.Remove(node.Index);
                }
            }

            private string List(TypeId[] types, int depth)
            {
                var sb = new StringBuilder();
                for (int i = 0; i < types.Length; i++) sb.Append(i > 0 ? ", " : "").Append(Text(types[i], false, depth + 1));
                return sb.ToString();
            }

            private string Wrap(TypeId t, int depth)
            {
                string s = Text(t, false, depth + 1);
                if (_names.ContainsKey(t.Index)) return s;
                TypeKind k = _t[_t.Resolve(t)].Kind;
                return k == TypeKind.Union || k == TypeKind.Intersection || k == TypeKind.Func || k == TypeKind.Range ? "(" + s + ")" : s;
            }
        }
    }
}
