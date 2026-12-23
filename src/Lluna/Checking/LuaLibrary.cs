#nullable enable

using Lluna.Diagnostics;
using Lluna.Syntax;
using Lluna.Text;

namespace Lluna.Checking
{
    /// <summary>
    /// Declarations of the Lua 5.5 standard library (the part a sandboxed host usually keeps). Functions marked
    /// <c>@intrinsic</c> are typed by the checker itself (their types depend on the arguments' kinds). <c>assertNever</c> is
    /// Lluna's exhaustiveness check: it erases to nothing.
    /// </summary>
    public static class LuaLibrary
    {
        public const string Path = "lua55.d.lluna";

        public const string Text = @"-- Lua 5.5 standard library (bundled with Lluna)
@intrinsic declare function assert(v: any, message?: any, ...: any): (...: any)
@intrinsic declare function assertNever(x: never): never
declare function error(message?: any, level?: integer): never
@intrinsic declare function ipairs(t: table): (function, table, integer)
@intrinsic declare function pairs(t: table): (function, table, nil)
@intrinsic declare function next(t: table, index?: any): (any, any)
@intrinsic declare function select(n: integer | ""#"", ...: any): (...: any)
@intrinsic declare function setmetatable(t: table, mt: table?): table
declare function getmetatable(v: any): table?
declare function tostring(v: any): string
declare function tonumber(v: any, base?: integer): number?
declare function type(v: any): ""nil"" | ""number"" | ""string"" | ""boolean"" | ""table"" | ""function"" | ""thread"" | ""userdata""
declare function print(...: any): ()
declare function rawequal(a: any, b: any): boolean
declare function rawget<K, V>(t: readonly {[K]: V}, k: K): V?
declare function rawset(t: table, k: any, v: any): table
declare function rawlen(v: table | string): integer
declare function pcall(f: function, ...: any): (boolean, ...: any)
declare function xpcall(f: function, handler: function, ...: any): (boolean, ...: any)
declare function collectgarbage(opt?: string, ...: any): any
declare function load(chunk: string | function, chunkname?: string, mode?: string, env?: table): (function?, string?)
declare function loadfile(filename?: string, mode?: string, env?: table): (function?, string?)
declare function dofile(filename?: string): (...: any)
declare function require(name: string): any
declare global _G: table
declare global _VERSION: string

declare function string.byte(s: string, i?: integer, j?: integer): (...: integer)
declare function string.char(...: integer): string
declare function string.dump(f: function, strip?: boolean): string
declare function string.find(s: string, pattern: string, init?: integer, plain?: boolean): (integer?, integer?, ...: string)
declare function string.format(format: string, ...: any): string
declare function string.gmatch(s: string, pattern: string, init?: integer): fun(): (string?, ...: string)
declare function string.gsub(s: string, pattern: string, repl: string | table | function, n?: integer): (string, integer)
declare function string.len(s: string): integer
declare function string.lower(s: string): string
declare function string.match(s: string, pattern: string, init?: integer): (string?, ...: string)
declare function string.pack(format: string, ...: any): string
declare function string.packsize(format: string): integer
declare function string.rep(s: string, n: integer, sep?: string): string
declare function string.reverse(s: string): string
declare function string.sub(s: string, i: integer, j?: integer): string
declare function string.unpack(format: string, s: string, pos?: integer): (...: any)
declare function string.upper(s: string): string

declare function table.create(nseq: integer, nrec?: integer): table
declare function table.concat(t: table, sep?: string, i?: integer, j?: integer): string
@intrinsic declare function table.insert(t: table, ...: any): ()
declare function table.move<T>(a1: T[], f: integer, e: integer, t: integer, a2?: T[]): T[]
declare function table.pack(...: any): { n: integer, [integer]: any }
@intrinsic declare function table.remove(t: table, pos?: integer): any
declare function table.sort<T>(t: T[], comp?: fun(a: T, b: T): boolean): ()
@intrinsic declare function table.unpack(t: table, i?: integer, j?: integer): (...: any)

declare global math: { readonly pi: float, readonly huge: float, readonly maxinteger: integer, readonly mininteger: integer }
declare function math.abs(x: integer): integer
declare function math.abs(x: float): float
declare function math.abs(x: number): number
declare function math.ceil(x: number): integer
declare function math.deg(x: number): float
declare function math.rad(x: number): float
declare function math.floor(x: number): integer
declare function math.fmod(x: integer, y: integer): integer
declare function math.fmod(x: float, y: number): float
declare function math.fmod(x: number, y: number): number
declare function math.max(x: integer, ...: integer): integer
declare function math.max(x: float, ...: float): float
declare function math.max(x: number, ...: number): number
declare function math.min(x: integer, ...: integer): integer
declare function math.min(x: float, ...: float): float
declare function math.min(x: number, ...: number): number
declare function math.modf(x: number): (float, float)
declare function math.sqrt(x: number): float
declare function math.exp(x: number): float
declare function math.log(x: number, base?: number): float
declare function math.sin(x: number): float
declare function math.cos(x: number): float
declare function math.tan(x: number): float
declare function math.asin(x: number): float
declare function math.acos(x: number): float
declare function math.atan(y: number, x?: number): float
declare function math.tointeger(x: any): integer?
declare function math.type(x: any): (""integer"" | ""float"")?
declare function math.ult(m: integer, n: integer): boolean
declare function math.random(): float
declare function math.random(m: integer, n?: integer): integer
declare function math.randomseed(x?: integer, y?: integer): (integer, integer)

declare global utf8: { readonly charpattern: string }
declare function utf8.char(...: integer): string
declare function utf8.codepoint(s: string, i?: integer, j?: integer, lax?: boolean): (...: integer)
declare function utf8.codes(s: string, lax?: boolean): (fun(s: string, i: integer): (integer?, integer), string, integer)
declare function utf8.len(s: string, i?: integer, j?: integer, lax?: boolean): (integer?, integer?)
declare function utf8.offset(s: string, n: integer, i?: integer): (integer?, integer?)

declare function os.clock(): float
declare function os.date(format?: string, time?: integer): any
declare function os.difftime(t2: integer, t1?: integer): float
declare function os.exit(code?: boolean | integer, close?: boolean): never
declare function os.getenv(name: string): string?
declare function os.remove(filename: string): (boolean?, string?)
declare function os.setlocale(locale?: string, category?: string): string?
declare function os.execute(command?: string): (boolean?, string, integer)
declare function os.rename(oldname: string, newname: string): (boolean?, string?)
declare function os.time(t?: table): integer
declare function os.tmpname(): string

-- file handles are userdata with methods: 'any' until declare class (L5)
declare global io: { stdin: any, stdout: any, stderr: any }
declare function io.write(...: string | number): any
declare function io.read(...: any): any
declare function io.lines(filename?: string, ...: any): function
declare function io.open(filename: string, mode?: string): (any, string?)
declare function io.close(file?: any): any
declare function io.flush(): any
declare function io.input(file?: any): any
declare function io.output(file?: any): any
declare function io.popen(prog: string, mode?: string): (any, string?)
declare function io.tmpfile(): any
declare function io.type(obj: any): (""file"" | ""closed file"")?

declare function coroutine.close(co: thread): (boolean, any)
declare function coroutine.create(f: function): thread
declare function coroutine.isyieldable(co?: thread): boolean
declare function coroutine.resume(co: thread, ...: any): (boolean, ...: any)
declare function coroutine.running(): (thread, boolean)
declare function coroutine.status(co: thread): ""running"" | ""suspended"" | ""normal"" | ""dead""
declare function coroutine.wrap(f: function): function
declare function coroutine.yield(...: any): (...: any)

declare global debug: { [string]: any }
declare function debug.traceback(...: any): string
declare function debug.getinfo(...: any): any
";

        private static SyntaxTree? _tree;

        /// <summary>The parsed library (parsed once; syntax trees are immutable).</summary>
        public static SyntaxTree Tree
        {
            get
            {
                if (_tree == null)
                {
                    var diagnostics = new DiagnosticBag();
                    SyntaxTree tree = Parser.Parse(SourceText.FromString(Path, Text), SourceKind.Declarations, diagnostics);
                    DiagnosticBag.Require(!diagnostics.HasErrors, "the bundled Lua library does not parse: " +
                        (diagnostics.Count > 0 ? diagnostics[0].ToString() : ""));
                    _tree = tree;
                }
                return _tree;
            }
        }
    }
}
