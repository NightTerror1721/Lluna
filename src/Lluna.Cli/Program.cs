#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Lluna.Diagnostics;
using Lluna.Text;

namespace Lluna.Cli
{
    /// <summary>
    /// <c>lluna check [--kind lua|lluna|d] files…</c>: report diagnostics.
    /// <c>lluna build [--kind …] file [-o out.lua]</c>: write Lua 5.5 (default: same name with .lua).
    /// Exit codes: 0 ok, 1 errors in the sources, 2 bad usage or I/O error.
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            if (args.Length == 1 && (args[0] == "--version" || args[0] == "-v"))
            {
                Console.WriteLine("lluna " + LlunaInfo.Version + " (target Lua " + LlunaInfo.TargetLuaVersionNum / 100 + "." +
                                  LlunaInfo.TargetLuaVersionNum % 100 + ")");
                return 0;
            }
            if (args.Length == 0)
                return Usage();
            string command = args[0];
            SourceKind? kind = null;
            string? output = null;
            var files = new List<string>();
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i] == "--kind" && i + 1 < args.Length)
                {
                    string k = args[++i];
                    kind = k == "lua" ? SourceKind.Lua : k == "lluna" ? SourceKind.Lluna : k == "d" ? SourceKind.Declarations : (SourceKind?)null;
                    if (kind == null) return Usage();
                }
                else if (args[i] == "-o" && i + 1 < args.Length)
                {
                    output = args[++i];
                }
                else
                {
                    files.Add(args[i]);
                }
            }
            if (files.Count == 0 || (command != "check" && command != "build") || (command == "build" && files.Count != 1) ||
                (command == "check" && output != null))
                return Usage();

            var compiler = new LlunaCompiler();
            bool errors = false;
            foreach (string file in files)
            {
                byte[] bytes;
                try
                {
                    bytes = File.ReadAllBytes(file);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Console.Error.WriteLine(file + ": " + e.Message);
                    return 2;
                }
                var source = new SourceText(file, bytes);
                CompileResult result = compiler.Compile(source, kind ?? LlunaCompiler.KindOf(file));
                foreach (Diagnostic d in result.Diagnostics.Items)
                    Console.Error.WriteLine(d.Format(source));
                errors |= result.Diagnostics.HasErrors;
                if (command == "build" && result.Output != null)
                {
                    string target = output ?? Path.ChangeExtension(file, ".lua");
                    StringComparison paths = Path.DirectorySeparatorChar == '\\' || OperatingSystem.IsMacOS()
                        ? StringComparison.OrdinalIgnoreCase
                        : StringComparison.Ordinal;
                    if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(file), paths))
                    {
                        Console.Error.WriteLine(file + ": refusing to overwrite the source; use -o.");
                        return 2;
                    }
                    try
                    {
                        File.WriteAllBytes(target, result.Output);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        Console.Error.WriteLine(target + ": " + e.Message);
                        return 2;
                    }
                }
            }
            return errors ? 1 : 0;
        }

        private static int Usage()
        {
            Console.Error.WriteLine("usage: lluna --version | lluna check [--kind lua|lluna|d] files... | lluna build [--kind lua|lluna|d] file [-o out.lua]");
            return 2;
        }
    }
}
