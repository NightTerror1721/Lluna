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
                if (!(s is VarDeclStat v) || v.IsGlobal || v.Names.Count != 1 || v.Values.Count != 1 || !(v.Values[0] is CallExpr c)) continue;
                ModuleInfo? info = Required(c);
                if (info != null) _resolver.Modules[Text(v.Names[0].Name)] = info;
            }
        }

        /// <summary>This file as a module: its value (the final <c>return</c>, <c>true</c> without one) and its exports.</summary>
        private ModuleInfo ModuleOf()
        {
            TypeId value;
            if (_fn.Returns.Count == 0) value = _t.True; // require gives true when the chunk returns nothing
            else
            {
                var parts = new List<TypeId>();
                foreach (TypePack p in _fn.Returns) parts.Add(p.Count > 0 ? p.Types[0] : p.HasTail ? p.Tail : _t.Nil);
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
            }
            return info;
        }
    }
}
