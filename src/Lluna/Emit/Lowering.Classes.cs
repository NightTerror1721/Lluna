#nullable enable

using Lluna.Syntax;

namespace Lluna.Emit
{
    internal sealed partial class Lowering
    {
        /// <summary>Walks the expressions inside a class (defaults and member bodies).</summary>
        private void ClassBodies(ClassDecl c)
        {
            foreach (MemberNode m in c.Members)
            {
                Expr(m.DefaultValue);
                if (m.Function != null) Block(m.Function.Body);
            }
        }
    }
}
