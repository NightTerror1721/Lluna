#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Lluna.Text;

namespace Lluna.Modules
{
    /// <summary>
    /// Resolves <c>require("a.b")</c> or <c>require("a/b")</c> under root folders, in order, the way Lua's
    /// <c>package.path</c> does with <c>?.lluna;?.d.lluna;?.lua;?/init.lluna;?/init.lua</c>.
    /// </summary>
    public sealed class DirectorySourceResolver : ISourceResolver
    {
        private static readonly string[] Patterns = { ".lluna", ".d.lluna", ".lua", "/init.lluna", "/init.lua" };
        private readonly string[] _roots;

        public DirectorySourceResolver(params string[] roots)
        {
            _roots = roots ?? throw new ArgumentNullException(nameof(roots));
        }

        public IReadOnlyList<string> Roots => _roots;

        public bool TryResolve(string requirePath, string fromPath, out SourceText source, out SourceKind kind)
        {
            source = null!;
            kind = SourceKind.Lua;
            if (string.IsNullOrEmpty(requirePath) || requirePath.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                Path.IsPathRooted(requirePath))
                return false; // stays inside the roots
            string relative = requirePath.Replace('.', '/');
            foreach (string root in _roots)
                foreach (string pattern in Patterns)
                {
                    string path = Path.Combine(root, (relative + pattern).Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(path)) continue;
                    source = new SourceText(path, File.ReadAllBytes(path));
                    kind = LlunaCompiler.KindOf(path);
                    return true;
                }
            return false;
        }
    }
}
