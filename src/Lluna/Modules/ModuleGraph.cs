#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using Lluna.Binding;
using Lluna.Checking;
using Lluna.Diagnostics;
using Lluna.Syntax;
using Lluna.Text;

namespace Lluna.Modules
{
    /// <summary>
    /// The <c>require</c> graph of one compilation (plan §4.12, §5.2): each required module is checked once, in the
    /// compilation's type table, so its types are the requiring file's types. Problems inside a required module are
    /// reported when that module is compiled itself, not here.
    /// </summary>
    internal sealed class ModuleGraph
    {
        private readonly ISourceResolver? _resolver;
        private readonly GlobalEnvironment _env;
        private static readonly bool IgnoreCase = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows) ||
                                                  System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX);
        private readonly Dictionary<string, ModuleInfo> _done = new Dictionary<string, ModuleInfo>(StringComparer.Ordinal);
        private readonly List<string> _stack = new List<string>();
        private readonly List<string> _stackNames = new List<string>(); // file names as written, for messages

        private readonly DiagnosticBag _root;
        private TextSpan _rootSpan; // the root file's require being followed
        private bool _rootCycle;

        public ModuleGraph(ISourceResolver? resolver, GlobalEnvironment env, string rootPath, DiagnosticBag rootDiagnostics)
        {
            _root = rootDiagnostics;
            _resolver = resolver;
            _env = env;
            _stack.Add(Key(rootPath));
            _stackNames.Add(System.IO.Path.GetFileName(rootPath));
        }

        /// <summary>One module per file: the full path, without case where the file system ignores it.</summary>
        private static string Key(string path)
        {
            string full;
            try
            {
                full = System.IO.Path.GetFullPath(path);
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is System.IO.PathTooLongException ||
                                      e is System.Security.SecurityException)
            {
                full = path;
            }
            return IgnoreCase ? full.ToUpperInvariant() : full;
        }

        private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<ModuleDependency> _dependencies = new List<ModuleDependency>();

        /// <summary>Every require followed (directly or not; also those not found), in the order first made.</summary>
        public IReadOnlyList<ModuleDependency> Dependencies => _dependencies;

        /// <summary>Classes of every checked module (a class may extend one from another module).</summary>
        internal readonly Checker.ClassRegistry Classes = new Checker.ClassRegistry();

        /// <summary>Whether <c>require</c> of an unknown name is an error (only when files can be looked for).</summary>
        public bool Resolves => _resolver != null;

        /// <summary>
        /// The module behind <c>require(request)</c>: a <c>declare module</c>, a file, or null when there is no resolver
        /// (then <c>require</c> keeps its library type). Not found and cycles are reported and give an erroneous module.
        /// </summary>
        public ModuleInfo? Require(string request, string fromPath, TextSpan span, DiagnosticBag diagnostics)
        {
            if (_env.Modules.TryGetValue(request, out ModuleInfo? declared)) return declared;
            if (_resolver == null) return null;
            bool found = _resolver.TryResolve(request, fromPath, out SourceText source, out SourceKind kind);
            if (_seen.Add(request + "\n" + Key(fromPath)))
                _dependencies.Add(found
                    ? new ModuleDependency(request, fromPath, source.Path, kind, LlunaCompiler.Hash(source.Bytes))
                    : new ModuleDependency(request, fromPath, "", SourceKind.Lua, 0));
            if (!found)
            {
                diagnostics.Error(3004, span, "Module '" + request + "' not found.");
                return Failed(request);
            }
            string key = Key(source.Path);
            if (_stack.Count == 1) _rootSpan = span;
            int at = _stack.IndexOf(key);
            if (at >= 0)
            {
                var sb = new StringBuilder();
                for (int i = at; i < _stack.Count; i++) sb.Append(_stackNames[i]).Append(" -> ");
                string message = "Circular require: " + sb.Append(System.IO.Path.GetFileName(source.Path)).Append('.');
                diagnostics.Error(3005, span, message);
                if (at == 0 && !ReferenceEquals(diagnostics, _root) && !_rootCycle)
                {
                    _rootCycle = true; // the file being compiled is in the cycle: say so where it starts
                    _root.Error(3005, _rootSpan, message);
                }
                return Failed(key);
            }
            if (_done.TryGetValue(key, out ModuleInfo? done)) return done;
            _stack.Add(key);
            _stackNames.Add(System.IO.Path.GetFileName(source.Path));
            ModuleInfo info;
            try
            {
                info = Load(source, kind);
            }
            finally
            {
                _stack.RemoveAt(_stack.Count - 1);
                _stackNames.RemoveAt(_stackNames.Count - 1);
            }
            if (_env.Origins != null) info.Start = new DeclaredAt(source, new TextSpan(0, 0), "");
            _done[key] = info;
            return info;
        }

        private ModuleInfo Failed(string path) =>
            new ModuleInfo(path, _env.Table.Error, new Dictionary<string, Types.TypeId>(StringComparer.Ordinal));

        private ModuleInfo Load(SourceText source, SourceKind kind)
        {
            var diagnostics = new DiagnosticBag(); // the module's own problems: reported when it is compiled
            SyntaxTree tree = Parser.Parse(source, kind, diagnostics);
            if (kind == SourceKind.Declarations)
                return GlobalEnvironment.ReadModule(_env, source.Path, new GlobalEnvironment.Unit(source, tree.Root.Body.Statements, false), diagnostics);
            if (kind != SourceKind.Lluna || diagnostics.HasErrors) return ModuleInfo.Untyped(source.Path, _env.Table);
            Directives directives = Directives.Read(tree, diagnostics);
            Strictness strictness = directives.Strictness ?? Strictness.Strict;
            if (strictness == Strictness.NoCheck) return ModuleInfo.Untyped(source.Path, _env.Table);
            BindResult binding = Binder.Bind(tree, diagnostics);
            if (diagnostics.HasErrors) return ModuleInfo.Untyped(source.Path, _env.Table);
            return Checker.Check(tree, binding, _env, strictness, directives.StrictIndex, diagnostics, this).Module;
        }
    }
}
