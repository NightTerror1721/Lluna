#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using Lluna.Binding;
using Lluna.Checking;
using Lluna.Diagnostics;
using Lluna.Emit;
using Lluna.Lint;
using Lluna.Modules;
using Lluna.Syntax;
using Lluna.Text;

namespace Lluna
{
    /// <summary>Output of compiling one file.</summary>
    public sealed class CompileResult
    {
        public CompileResult(SyntaxTree tree, Directives directives, BindResult? binding, CheckResult? check, byte[]? output,
            DiagnosticBag diagnostics)
            : this(tree, directives, binding, check, output, diagnostics, Array.Empty<ModuleDependency>(), "")
        {
        }

        public CompileResult(SyntaxTree tree, Directives directives, BindResult? binding, CheckResult? check, byte[]? output,
            DiagnosticBag diagnostics, IReadOnlyList<ModuleDependency> dependencies, string cacheKey)
        {
            Dependencies = dependencies;
            CacheKey = cacheKey;
            Check = check;
            Binding = binding;
            Tree = tree;
            Directives = directives;
            Output = output;
            Diagnostics = diagnostics;
        }

        public SyntaxTree Tree { get; }

        public Directives Directives { get; }

        /// <summary>Name resolution; null for declaration files and when the file has syntax errors.</summary>
        public BindResult? Binding { get; }

        /// <summary>Types; null when the file was not type-checked (plain Lua, <c>--!nocheck</c>, syntax errors).</summary>
        public CheckResult? Check { get; }

        /// <summary>Lua 5.5 text; null for declaration files or when there are errors.</summary>
        public byte[]? Output { get; }

        public DiagnosticBag Diagnostics { get; }

        /// <summary>The files read through the resolver (required modules, directly or not), in the order first required.</summary>
        public IReadOnlyList<ModuleDependency> Dependencies { get; }

        /// <summary>
        /// Identifies this output (plan §5.7): <see cref="LlunaCompiler.CacheKey"/> of the compiler's fingerprint, the
        /// source and its dependencies. A cached output stays valid while the key computed from the current files matches.
        /// </summary>
        public string CacheKey { get; }
    }

    /// <summary>
    /// Compiler entry point: parse, bind, type check (L2) and erase. Declarations are read once per compiler and shared;
    /// <c>Compile</c> may run on several threads at once.
    /// </summary>
    public sealed class LlunaCompiler
    {
        private readonly List<SyntaxTree> _declarations = new List<SyntaxTree>();

        private readonly ISourceResolver? _resolver;

        public LlunaCompiler()
            : this(Array.Empty<SourceText>())
        {
        }

        /// <param name="declarations">Host declaration files (<c>.d.lluna</c>), e.g. the game API.</param>
        /// <param name="resolver">Finds required modules; without one, <c>require</c> of anything not in a <c>declare module</c> is untyped.</param>
        /// <param name="options">Checked mode, lints, host rules; read once, here.</param>
        public LlunaCompiler(IEnumerable<SourceText> declarations, ISourceResolver? resolver = null, LlunaOptions? options = null)
        {
            _resolver = resolver;
            _options = (options ?? new LlunaOptions()).Snapshot();
            ulong h = Hash(Encoding.UTF8.GetBytes(LlunaInfo.Version + "\n" + _options.Describe()));
            foreach (SourceText d in declarations)
            {
                SyntaxTree tree = Parser.Parse(d, SourceKind.Declarations, DeclarationDiagnostics);
                _declarations.Add(tree);
                h = Mix(h, Hash(d.Bytes));
            }
            Fingerprint = LlunaInfo.Version + "-" + Hex(h);
            _environment = GlobalEnvironment.Build(new Types.TypeTable(), new[] { LuaLibrary.Tree }, _declarations, DeclarationDiagnostics);
            _environment.Table.Freeze(); // shared read-only by every compilation
        }

        private readonly LlunaOptions _options;

        /// <summary>
        /// What makes this compiler's output what it is: the Lluna version, the options (with <see cref="LlunaOptions.HostKey"/>)
        /// and the declaration files. Part of every <see cref="CompileResult.CacheKey"/>.
        /// </summary>
        public string Fingerprint { get; }

        /// <summary>The attributes a file may use (<c>@record</c>), the host's included (v0.11).</summary>
        public IReadOnlyList<string> AttributeNames
        {
            get
            {
                var names = new List<string> { "deprecated", "flags", "record" };
                foreach (IAttributeHandler a in _options.Attributes)
                    if (!names.Contains(a.Name)) names.Add(a.Name);
                names.Sort(StringComparer.Ordinal);
                return names;
            }
        }

        private readonly GlobalEnvironment _environment;

        /// <summary>Global names and types of the library and host declarations (tools: completion).</summary>
        internal GlobalEnvironment Environment => _environment;

        /// <summary>Problems found in the declaration files given to the constructor.</summary>
        public DiagnosticBag DeclarationDiagnostics { get; } = new DiagnosticBag();

        public CompileResult Compile(SourceText source, SourceKind kind) => Compile(source, kind, null);

        /// <summary>
        /// Compiles a file whose final <c>return</c> the host expects to be a <paramref name="moduleType"/> (a type of the
        /// host declarations, e.g. a script's hook table <c>LevelScript</c>): the returned table is checked against it, so
        /// a misspelt hook is an error (LN2007), and a file that returns nothing is LN2017. Only for checked files.
        /// </summary>
        /// <exception cref="ArgumentException"><paramref name="moduleType"/> is not a type of the host declarations.</exception>
        public CompileResult Compile(SourceText source, SourceKind kind, string? moduleType)
        {
            Types.TypeId? expected = null;
            if (moduleType != null)
            {
                if (!_environment.Types.TryGetValue(moduleType, out Types.TypeId t))
                    throw new ArgumentException("'" + moduleType + "' is not a type of the host declarations.", nameof(moduleType));
                expected = t;
            }
            var diagnostics = new DiagnosticBag();
            SyntaxTree tree = Parser.Parse(source, kind, diagnostics);
            Directives directives = Directives.Read(tree, diagnostics);
            if (kind == SourceKind.Declarations && !diagnostics.HasErrors)
                GlobalEnvironment.CheckFile(_environment.Fork(), tree, diagnostics); // unknown types, conflicts...
            BindResult? binding = diagnostics.HasErrors || kind == SourceKind.Declarations ? null : Binder.Bind(tree, diagnostics);
            CheckResult? check = null;
            Strictness strictness = kind == SourceKind.Lluna ? directives.Strictness ?? Strictness.Strict : Strictness.NoCheck;
            IReadOnlyList<ModuleDependency> dependencies = Array.Empty<ModuleDependency>();
            if (binding != null && !diagnostics.HasErrors && strictness != Strictness.NoCheck)
            {
                GlobalEnvironment env = _environment.Fork();
                if (!_options.RecordTypes) env.Origins = null;
                var graph = new ModuleGraph(_resolver, env, source.Path, diagnostics);
                check = Checker.Check(tree, binding, env, strictness, directives.StrictIndex, diagnostics, graph,
                    recordExpressions: _options.GenericLints || _options.LintRules.Count > 0 || _options.Attributes.Count > 0 ||
                                       _options.RecordTypes, moduleType: expected);
                dependencies = graph.Dependencies;
            }
            if (binding != null && kind == SourceKind.Lluna)
                BuiltinLints.Run(new LintContext(tree, binding, check, _options, diagnostics));
            byte[]? output = Emitter.Emit(tree, binding, check, diagnostics, _environment.Enums, _options.CheckedMode);
            directives.ApplySuppressions(source, diagnostics);
            diagnostics.SortByPosition();
            if (diagnostics.HasErrors && !(_options.EmitWithTypeErrors && Erasable(tree, diagnostics) && Runs(source, output)))
                output = null;
            return new CompileResult(tree, directives, binding, check, output, diagnostics, dependencies,
                CacheKey(Fingerprint, source, kind, dependencies, moduleType));
        }

        /// <summary>
        /// Whether every error is one that <c>--@lluna-ignore</c> could suppress (so the output means what the file says,
        /// whatever its types), but for the constructs that are then written incompletely (LN4016 a field default, LN4017
        /// an <c>is</c> test) and errors in a class's <c>extends</c> (the base is code: <c>extends Nope</c>). Syntax and
        /// binding errors, the host's sandbox rules and unwritable constructs never are.
        /// </summary>
        private static bool Erasable(SyntaxTree tree, DiagnosticBag diagnostics)
        {
            List<TextSpan>? bases = null;
            foreach (Diagnostic d in diagnostics.Items)
            {
                if (d.Severity != Severity.Error || !d.IsLluna) continue;
                if (!Directives.IsSuppressible(d.Code) || d.Code == 4016 || d.Code == 4017) return false;
                if (bases == null)
                {
                    var walker = new BaseFinder();
                    walker.Walk(tree.Root);
                    bases = walker.Bases;
                }
                foreach (TextSpan b in bases)
                    if (d.Span.Start < b.End && b.Start < d.Span.End) return false;
            }
            return true;
        }

        private sealed class BaseFinder : SyntaxWalker
        {
            public readonly List<TextSpan> Bases = new List<TextSpan>();

            protected override bool Enter(Syntax.Node node)
            {
                if (node is ClassDecl c && c.Extends != null) Bases.Add(c.Extends.Span);
                return true;
            }
        }

        /// <summary>Whether <paramref name="output"/> parses and binds as plain Lua 5.5 (<see cref="LlunaOptions.EmitWithTypeErrors"/>).</summary>
        private static bool Runs(SourceText source, byte[]? output)
        {
            if (output == null) return false;
            var bag = new DiagnosticBag();
            SyntaxTree lua = Parser.Parse(new SourceText(source.Path, output), SourceKind.Lua, bag);
            if (!bag.HasErrors) Binder.Bind(lua, bag);
            return !bag.HasErrors;
        }

        // ------------------------------------------------------------------ caching (plan §5.7)

        /// <summary>
        /// The key of a compiled file: the compiler's <paramref name="fingerprint"/>, the file (path, kind, bytes) and the
        /// requires it followed (and the <c>moduleType</c> it was compiled with). A host keeps an output with its key and
        /// dependencies, and reuses it while <see cref="CurrentCacheKey"/> gives the same key.
        /// </summary>
        public static string CacheKey(string fingerprint, SourceText source, SourceKind kind, IReadOnlyList<ModuleDependency> dependencies,
            string? moduleType = null)
        {
            ulong h = Hash(Encoding.UTF8.GetBytes(fingerprint + "\n" + source.Path + "\n" + (int)kind + "\n" + moduleType));
            h = Mix(h, Hash(source.Bytes));
            for (int i = 0; i < dependencies.Count; i++)
            {
                ModuleDependency d = dependencies[i];
                h = Mix(h, Mix(Hash(Encoding.UTF8.GetBytes(d.Request + "\n" + d.From + "\n" + d.Path + "\n" + (int)d.Kind)), d.Hash));
            }
            return Hex(h);
        }

        /// <summary>
        /// The key a file compiled earlier with <paramref name="recorded"/> dependencies would have now: each of its
        /// requires is resolved again (a new file that shadows a module, or one that was missing, changes it) and hashed
        /// afresh. A host reuses its cached output while this equals the key it stored.
        /// </summary>
        public string CurrentCacheKey(SourceText source, SourceKind kind, IReadOnlyList<ModuleDependency> recorded, string? moduleType = null)
        {
            var now = new List<ModuleDependency>(recorded.Count);
            foreach (ModuleDependency d in recorded)
            {
                if (_resolver != null && _resolver.TryResolve(d.Request, d.From, out SourceText found, out SourceKind foundKind))
                    now.Add(new ModuleDependency(d.Request, d.From, found.Path, foundKind, Hash(found.Bytes)));
                else
                    now.Add(new ModuleDependency(d.Request, d.From, "", SourceKind.Lua, 0));
            }
            return CacheKey(Fingerprint, source, kind, now, moduleType);
        }

        /// <summary>64-bit FNV-1a of <paramref name="bytes"/> (not a cryptographic hash: it tells versions of a file apart).</summary>
        public static ulong Hash(ReadOnlySpan<byte> bytes)
        {
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < bytes.Length; i++)
            {
                h ^= bytes[i];
                h *= 1099511628211UL;
            }
            return h;
        }

        private static ulong Mix(ulong a, ulong b)
        {
            ulong h = a;
            for (int i = 0; i < 8; i++)
            {
                h ^= (b >> (i * 8)) & 0xFF;
                h *= 1099511628211UL;
            }
            return h;
        }

        private static string Hex(ulong h) => h.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// The declaration file (<c>.d.lluna</c>) of a compiled module: its exported types and the fields of its value
        /// (plan §4.14). Null when the file was not checked or its value is not a table (reported in its diagnostics).
        /// </summary>
        public static string? WriteDeclarations(CompileResult result)
        {
            if (result.Check == null) return null;
            return DeclarationWriter.Write(result.Check, result.Diagnostics);
        }

        public static SourceKind KindOf(string path)
        {
            if (path.EndsWith(".d.lluna", StringComparison.OrdinalIgnoreCase)) return SourceKind.Declarations;
            if (path.EndsWith(".lluna", StringComparison.OrdinalIgnoreCase)) return SourceKind.Lluna;
            return SourceKind.Lua;
        }
    }
}
