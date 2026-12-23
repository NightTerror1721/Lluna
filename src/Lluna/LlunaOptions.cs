#nullable enable

using System;
using System.Collections.Generic;
using Lluna.Lint;

namespace Lluna
{
    /// <summary>
    /// How a <see cref="LlunaCompiler"/> compiles (plan §5.3, §5.9, §6.3, §6.4). Set it up once and give it to the
    /// compiler, which reads it then: changes after that are not seen.
    /// </summary>
    public sealed class LlunaOptions
    {
        /// <summary>
        /// Checked mode (development, plan §6.4): run-time checks of annotated parameter types at function entry,
        /// <c>e!</c> fails on nil, <c>assertNever</c> raises an error. Never for release builds or replays.
        /// </summary>
        public bool CheckedMode { get; set; }

        /// <summary>
        /// Give <see cref="CompileResult.Output"/> also when the file has errors, as long as each of them
        /// could be suppressed with <c>--@lluna-ignore</c> (type errors, unknown fields, host rules…; not syntax or binding
        /// errors, LN4008, LN5004, LN4108, LN4109, nor LN4016/LN4017, whose constructs are then written incompletely) and
        /// the output parses and binds as Lua 5.5: types are erased, so it runs as written. For hosts that must play a file
        /// whatever its types say (a published level) and show the errors elsewhere. Off by default.
        /// </summary>
        public bool EmitWithTypeErrors { get; set; }

        /// <summary>The generic lints LN5001–LN5003 (<c>pairs</c> over an array, a value compared with itself, unreachable code).</summary>
        public bool GenericLints { get; set; }

        /// <summary>
        /// LN5005: exported functions (fields of the table the file returns, globals) and public methods of exported
        /// classes must write their results (plan §12.1); for libraries whose signatures are their documentation.
        /// </summary>
        public bool WrittenResults { get; set; }

        /// <summary>
        /// Standard names the host removes (a sandbox): <c>io</c>, <c>os</c>, <c>math.random</c>… Reading one is LN5004
        /// (a whole library, <c>io</c>, covers its fields), which a script cannot suppress. It is an early warning: the
        /// host's run-time sandbox must still remove them (a value copied to a local is not followed).
        /// </summary>
        public ICollection<string> RemovedGlobals { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Metamethods the host forbids (<c>__gc</c>, <c>__mode</c>, <c>__close</c>): defining one is LN4008, which a script cannot suppress.</summary>
        public ICollection<string> ForbiddenMetamethods { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Host lint rules, run on every compiled <c>.lluna</c> file (plain <c>.lua</c> files pass through).</summary>
        public IList<ILintRule> LintRules { get; } = new List<ILintRule>();

        /// <summary>Host attributes (<c>@hook</c>, <c>@budget</c>).</summary>
        public IList<IAttributeHandler> Attributes { get; } = new List<IAttributeHandler>();

        /// <summary>
        /// Keep the type of every expression in <see cref="Checking.CheckResult.ExpressionTypes"/> (editors: hover, completion).
        /// It does not change the output.
        /// </summary>
        public bool RecordTypes { get; set; }

        /// <summary>
        /// What the host's rules and attributes are, for <see cref="LlunaCompiler.Fingerprint"/> (rules are code, so the
        /// compiler cannot tell two versions apart): change it whenever they change, e.g. the host's version.
        /// </summary>
        public string HostKey { get; set; } = "";

        /// <summary>A copy that later changes to this one do not reach.</summary>
        internal LlunaOptions Snapshot()
        {
            var o = new LlunaOptions { CheckedMode = CheckedMode, GenericLints = GenericLints, WrittenResults = WrittenResults, HostKey = HostKey, RecordTypes = RecordTypes, EmitWithTypeErrors = EmitWithTypeErrors };
            foreach (string s in RemovedGlobals) o.RemovedGlobals.Add(s);
            foreach (string s in ForbiddenMetamethods) o.ForbiddenMetamethods.Add(s);
            foreach (ILintRule r in LintRules) o.LintRules.Add(r);
            foreach (IAttributeHandler a in Attributes) o.Attributes.Add(a);
            return o;
        }

        /// <summary>The options as text, for the compiler's fingerprint.</summary>
        internal string Describe()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("checked=").Append(CheckedMode ? 1 : 0).Append(" lints=").Append(GenericLints ? 1 : 0).Append(" results=").Append(WrittenResults ? 1 : 0);
            if (EmitWithTypeErrors) sb.Append(" emit=1");
            sb.Append(" removed=").Append(Sorted(RemovedGlobals)).Append(" metamethods=").Append(Sorted(ForbiddenMetamethods));
            sb.Append(" rules=").Append(LintRules.Count).Append(" attributes=");
            var names = new List<string>();
            foreach (IAttributeHandler a in Attributes) names.Add(a.Name);
            sb.Append(Sorted(names)).Append(" host=").Append(HostKey);
            return sb.ToString();
        }

        private static string Sorted(ICollection<string> items)
        {
            var list = new List<string>(items);
            list.Sort(StringComparer.Ordinal);
            return string.Join(",", list);
        }
    }
}
