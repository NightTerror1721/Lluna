#nullable enable

using System;
using System.Collections.Generic;
using Lluna.Modules;
using Lluna.Syntax;
using Lluna.Types;

namespace Lluna.Checking
{
    /// <summary>Modules (plan §4.12): <c>require</c>, exported types and the file's own module type.</summary>
    public sealed partial class Checker
    {
        /// <summary>The string of <c>require("x")</c> (one string literal argument, <c>require</c> not shadowed), or null.</summary>
        private string? RequiredName(CallExpr c)
        {
            if (c.Method != null || !(c.Callee is NameExpr n) || Text(n.Name) != "require" || c.Arguments.Count != 1) return null;
            if (!(c.Arguments[0] is LiteralExpr l) || l.Kind != LiteralKind.String) return null;
            if (!_bind.References.TryGetValue(n.Name, out Binding.Reference r) || r.Symbol.Kind != Binding.SymbolKind.FreeGlobal) return null;
            return Literals.DecodeString(_src.Slice(l.Span));
        }

        /// <summary>The module of a <c>require("x")</c> call (resolved once); null when the call is not one or nothing resolves modules.</summary>
        private ModuleInfo? Required(CallExpr c)
        {
            if (_modules == null) return null;
            if (_required.TryGetValue(c, out ModuleInfo? done)) return done;
            string? name = RequiredName(c);
            ModuleInfo? info = name == null ? null : _modules.Require(name, _src.Path, c.Arguments[0].Span, _diagnostics);
            _required[c] = info;
            return info;
        }

        /// <summary>
        /// <c>local squads = require("lib/squads")</c> at the top level: <c>squads.Squad</c> names an exported type of the
        /// module in type positions (resolved before the file's own types).
        /// </summary>
        private void RequireNamespaces(Block root)
        {
            if (_modules == null) return;
            foreach (Stat s in root.Statements)
            {
                if (!(s is VarDeclStat v) || v.IsGlobal || v.IsPattern || v.Names.Count != 1 || v.Values.Count != 1 || !(v.Values[0] is CallExpr c)) continue;
                ModuleInfo? info = Required(c);
                if (info == null) continue;
                _resolver.Modules[Text(v.Names[0].Name)] = info;
                if (_bind.Declarations.TryGetValue(v.Names[0].Name, out Binding.Symbol? symbol)) _namespaceSymbols[Text(v.Names[0].Name)] = symbol;
            }
        }

        /// <summary>
        /// The Lua expression of a class of another module: the field of that module's value that holds the class
        /// (<c>squads.Squad</c>), through the top-level local bound to <c>require</c>; null (LN3014) when there is none.
        /// </summary>
        private string? ForeignClass(ClassInfo ci, Text.TextSpan span)
        {
            TypeId value = _t.Resolve(ci.Value);
            string? reason = null;
            foreach (var pair in _resolver.Modules)
            {
                TypeInfo v = _t.Info(pair.Value.Value);
                if (v.Kind != TypeKind.Shape) continue;
                foreach (ShapeField f in v.Fields)
                {
                    if (_t.Resolve(f.Type) != value) continue;
                    if (!_namespaceSymbols.TryGetValue(pair.Key, out Binding.Symbol? ns) || _reassigned.Contains(ns) || Shadowed(ns))
                    {
                        reason = "'" + pair.Key + "' is assigned or shadowed in this file";
                        continue;
                    }
                    if (!Literals.IsName(f.Name)) continue;
                    if (span.Length > 0 && ns.Declaration != null && span.Start < ns.Declaration.Span.Start)
                    {
                        reason = "'" + pair.Key + "' is declared after this use";
                        continue;
                    }
                    return pair.Key + "." + f.Name;
                }
            }
            Error(3014, span, "Class '" + ci.Name + "' of another module is not reachable at run time: " +
                (reason ?? "it is not in the table its module returns") + ".");
            return null;
        }

        private bool Shadowed(Binding.Symbol ns)
        {
            foreach (Binding.Symbol s in _bind.Declarations.Values)
                if (!ReferenceEquals(s, ns) && s.Name == ns.Name) return true;
            return false;
        }

        /// <summary>This file as a module: its value (the final <c>return</c>, <c>true</c> without one) and its exports.</summary>
        private ModuleInfo ModuleOf()
        {
            TypeId value;
            if (_fn.Returns.Count == 0) value = _t.True; // require gives true when the chunk returns nothing
            else
            {
                var parts = new List<TypeId>();
                foreach (TypePack p in _fn.Returns)
                {
                    TypeId r = p.Count > 0 ? p.Types[0] : p.HasTail ? p.Tail : _t.Nil;
                    if (_t.ContainsNil(r)) // require gives true for nil
                    {
                        foreach (TypeId m in _t.MembersOf(r)) parts.Add(_t.KindOf(_t.Resolve(m)) == TypeKind.Nil ? _t.True : m);
                    }
                    else parts.Add(r);
                }
                value = _t.Union(parts);
            }
            var types = new Dictionary<string, TypeId>(StringComparer.Ordinal);
            var info = new ModuleInfo(_src.Path, value, types);
            foreach (Stat s in _tree.Root.Body.Statements)
            {
                if (!(s is DeclStat d) || d.Export != ExportMode.Export) continue;
                string name = Text(d.Name);
                if (types.ContainsKey(name) || !_resolver.Names.TryGetValue(name, out TypeId t)) continue;
                types[name] = t;
                info._order.Add(name);
                if (d is EnumDecl e) info.Enums[name] = EnumLayout.Read(e, _src, null);
                if (d is ClassDecl cd && _classByDecl.TryGetValue(cd, out ClassInfo? ci))
                {
                    var hidden = new HashSet<string>(StringComparer.Ordinal);
                    for (ClassInfo? at = ci; at != null; at = at.Base)
                        foreach (ClassMember m in at.Members.Values)
                            if (m.Visibility != Modifiers.None) hidden.Add(m.Name);
                    info.Classes[name] = new ModuleInfo.ClassFacts(ci.Value, ci.IsAbstract, hidden);
                }
            }
            if (_origins != null && _tree.Root.Body.Statements.Count > 0 &&
                _tree.Root.Body.Statements[_tree.Root.Body.Statements.Count - 1] is ReturnStat last && last.Values.Count == 1)
                RecordMembers(info, last.Values[0]);
            return info;
        }

        private void RecordMembers(ModuleInfo info, Expr returned)
        {
            if (returned is TableExpr table)
            {
                foreach (TableField f in table.Fields)
                    if (f.Name != null) info.Members[Text(f.Name)] = new DeclaredAt(_src, DeclarationOf(f).Span, "");
            }
            else if (returned is NameExpr n && _bind.References.TryGetValue(n.Name, out Binding.Reference r))
            {
                foreach (var pair in _fieldNames)
                    if (pair.Key.Item1 == r.Symbol) info.Members[pair.Key.Item2] = new DeclaredAt(_src, pair.Value.Span, "");
            }
        }
    }
}
