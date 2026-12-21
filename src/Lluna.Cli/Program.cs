#nullable enable

using System;

namespace Lluna.Cli
{
    /// <summary>Command-line entry point. Commands arrive with the compiler stages (check and build in L1-L2, lsp in L7).</summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            if (args.Length == 1 && (args[0] == "--version" || args[0] == "-v"))
            {
                Console.WriteLine("lluna " + LlunaInfo.Version + " (target Lua " + LlunaInfo.TargetLuaVersionNum / 100 + "." + LlunaInfo.TargetLuaVersionNum % 100 + ")");
                return 0;
            }
            Console.WriteLine("usage: lluna --version");
            return args.Length == 0 ? 0 : 2;
        }
    }
}
