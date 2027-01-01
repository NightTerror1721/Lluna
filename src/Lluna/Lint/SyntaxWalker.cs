#nullable enable

using System.Collections.Generic;
using Lluna.Syntax;

namespace Lluna.Lint
{
    /// <summary>
    /// Walks a syntax tree in source order: statements, expressions, function bodies, attributes and class members
    /// (type syntax is not visited). Override <see cref="Enter"/> to look at a node; return false to skip its children.
    /// </summary>
    public abstract class SyntaxWalker
    {
        /// <summary>Called before the children of <paramref name="node"/>; false skips them (and <see cref="Leave"/>).</summary>
        protected virtual bool Enter(Node node) => true;

        /// <summary>Called after the children of <paramref name="node"/>.</summary>
        protected virtual void Leave(Node node)
        {
        }

        public void Walk(Node? node)
        {
            if (node == null || !Enter(node)) return;
            switch (node)
            {
                case Chunk c:
                    Walk(c.Body);
                    break;
                case Block b:
                    All(b.Statements);
                    Walk(b.Return);
                    break;
                case AssignStat s:
                    All(s.Targets);
                    All(s.Values);
                    break;
                case CompoundAssignStat s:
                    Walk(s.Target);
                    Walk(s.Value);
                    break;
                case CallStat s:
                    Walk(s.Call);
                    break;
                case DoStat s:
                    Walk(s.Body);
                    break;
                case WhileStat s:
                    Walk(s.Condition);
                    Walk(s.Body);
                    break;
                case RepeatStat s:
                    Walk(s.Body);
                    Walk(s.Condition);
                    break;
                case IfStat s:
                    All(s.Clauses);
                    Walk(s.Else);
                    break;
                case IfClause c:
                    Walk(c.Condition);
                    Walk(c.Body);
                    break;
                case MatchStat s:
                    Walk(s.Subject);
                    All(s.Arms);
                    Walk(s.Else);
                    break;
                case MatchArm a:
                    foreach (MatchCase c in a.Cases) Walk(c.Value);
                    Walk(a.Body);
                    break;
                case NumericForStat s:
                    Walk(s.Start);
                    Walk(s.Limit);
                    Walk(s.Step);
                    Walk(s.Body);
                    break;
                case GenericForStat s:
                    All(s.Values);
                    Walk(s.Body);
                    break;
                case FunctionStat s:
                    All(s.Attributes);
                    Walk(s.Body);
                    break;
                case NamedFunctionStat s:
                    All(s.Attributes);
                    Walk(s.Body);
                    break;
                case VarDeclStat s:
                    All(s.Values);
                    break;
                case ReturnStat s:
                    All(s.Values);
                    break;
                case ClassDecl c:
                    All(c.Attributes);
                    All(c.Members);
                    break;
                case DeclStat d:
                    All(d.Attributes);
                    break;
                case MemberNode m:
                    All(m.Attributes);
                    Walk(m.DefaultValue);
                    if (m.Function != null) Walk(m.Function);
                    else Walk(m.Body);
                    break;
                case AttributeNode a:
                    All(a.Arguments);
                    break;
                case FunctionBody f:
                    Walk(f.Body);
                    break;
                case IndexExpr x:
                    Walk(x.Target);
                    Walk(x.Key);
                    break;
                case FieldExpr f:
                    Walk(f.Target);
                    break;
                case CallExpr c:
                    Walk(c.Callee);
                    All(c.Arguments);
                    break;
                case FunctionExpr f:
                    Walk(f.Body);
                    break;
                case TableExpr t:
                    All(t.Fields);
                    break;
                case TableField f:
                    Walk(f.Key);
                    Walk(f.Value);
                    break;
                case BinaryExpr b:
                    Walk(b.Left);
                    Walk(b.Right);
                    break;
                case UnaryExpr u:
                    Walk(u.Operand);
                    break;
                case ParenExpr p:
                    Walk(p.Inner);
                    break;
                case CastExpr c:
                    Walk(c.Operand);
                    break;
                case IsExpr i:
                    Walk(i.Operand);
                    break;
                case NonNilExpr n:
                    Walk(n.Operand);
                    break;
                case TemplateExpr t:
                    All(t.Values);
                    break;
            }
            Leave(node);
        }

        private void All<T>(IReadOnlyList<T> nodes) where T : Node
        {
            for (int i = 0; i < nodes.Count; i++) Walk(nodes[i]);
        }
    }
}
