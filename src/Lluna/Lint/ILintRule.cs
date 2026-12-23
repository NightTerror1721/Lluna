#nullable enable

namespace Lluna.Lint
{
    /// <summary>
    /// A host lint rule (plan §5.9, §6.3), run on every compiled Lluna file after type checking. One instance serves
    /// every compilation, possibly on several threads at once: keep no per-file state in the rule (use a
    /// <see cref="SyntaxWalker"/> created in <see cref="Check"/>). Report with the host's own prefix (<c>POP0001</c>).
    /// </summary>
    public interface ILintRule
    {
        void Check(LintContext context);
    }

    /// <summary>
    /// A host attribute (<c>@hook("OnTick")</c>, <c>@budget(20000)</c>; plan §4.15): checks its uses. Lluna knows only
    /// its own attributes; any other name without a handler is LN3015. Shared between threads like <see cref="ILintRule"/>.
    /// </summary>
    public interface IAttributeHandler
    {
        /// <summary>The attribute name, without <c>@</c>.</summary>
        string Name { get; }

        void Check(AttributeContext context);
    }
}
