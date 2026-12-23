#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Lluna.Diagnostics;
using Lluna.Modules;
using Lluna.Text;

namespace Lluna.Cli
{
    /// <summary>
    /// <c>lluna check [--kind lua|lluna|d] files…</c>: report diagnostics.
    /// <c>lluna build [--kind …] file [-o out.lua] [--declarations]</c>: write Lua 5.5 (default: same name with .lua), and
    /// with <c>--declarations</c> the module's <c>.d.lluna</c> next to it.
    /// Both take <c>--path dir</c> (where <c>require</c> looks, repeatable) and <c>--decl file.d.lluna</c> (host declarations, repeatable).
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
            var roots = new List<string>();
            var declarationFiles = new List<string>();
            bool declarations = false;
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
                else if (args[i] == "--path" && i + 1 < args.Length)
                {
                    roots.Add(args[++i]);
                }
                else if (args[i] == "--decl" && i + 1 < args.Length)
                {
                    declarationFiles.Add(args[++i]);
                }
                else if (args[i] == "--declarations")
                {
                    declarations = true;
                }
                else
                {
                    files.Add(args[i]);
                }
            }
            if (files.Count == 0 || (command != "check" && command != "build") || (command == "build" && files.Count != 1) ||
                (command == "check" && (output != null || declarations)))
                return Usage();

            var hostDeclarations = new List<SourceText>();
            foreach (string d in declarationFiles)
            {
                try
                {
                    hostDeclarations.Add(new SourceText(d, File.ReadAllBytes(d)));
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Console.Error.WriteLine(d + ": " + e.Message);
                    return 2;
                }
            }
            var compiler = new LlunaCompiler(hostDeclarations, roots.Count > 0 ? new DirectorySourceResolver(roots.ToArray()) : null);
            foreach (Diagnostic d in compiler.DeclarationDiagnostics.Items) Console.Error.WriteLine(d.ToString());
            if (compiler.DeclarationDiagnostics.HasErrors) return 1;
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
                        if (declarations)
                        {
                            string? text = LlunaCompiler.WriteDeclarations(result);
                            if (text == null)
                            {
                                foreach (Diagnostic d in result.Diagnostics.Items) if (d.Code == 3013) Console.Error.WriteLine(d.Format(source));
                                return 1;
                            }
                            string name = Path.GetFileName(file);
                            int dot = name.IndexOf('.');
                            File.WriteAllText(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target)) ?? ".", (dot > 0 ? name.Substring(0, dot) : name) + ".d.lluna"), text);
                        }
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
            Console.Error.WriteLine("usage: lluna --version | lluna check [options] files... | lluna build [options] file [-o out.lua] [--declarations]\n" +
                                    "options: --kind lua|lluna|d, --path dir (require roots), --decl file.d.lluna (host declarations)");
            return 2;
        }
    }
}
