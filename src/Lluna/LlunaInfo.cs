#nullable enable

namespace Lluna
{
    /// <summary>Version facts of the Lluna compiler.</summary>
    public static class LlunaInfo
    {
        /// <summary>Compiler version; equals <c>version</c> in <c>package.json</c> (a test checks it). Part of every cache key.</summary>
        public const string Version = "0.10.0";

        /// <summary>The only output dialect in v1: Lua 5.5 (<c>LUA_VERSION_NUM</c>).</summary>
        public const int TargetLuaVersionNum = 505;
    }
}
