#nullable enable

using System.Collections.Generic;
using Lluna.Text;

namespace Lluna.Syntax
{
    // AST of a Lluna/Lua 5.5 chunk. Nodes are immutable; lists are never null (empty when absent).
    // Names keep their span: text is read back from the SourceText (no strings in the tree).

    /// <summary>Base of every node.</summary>
    public abstract class Node
    {
        protected Node(TextSpan span) => Span = span;

        /// <summary>Bytes the node covers in the source.</summary>
        public TextSpan Span { get; }
    }

    /// <summary>A name occurrence (identifier).</summary>
    public sealed class NameNode : Node
    {
        public NameNode(TextSpan span) : base(span) { }
    }

    /// <summary>A whole file.</summary>
    public sealed class Chunk : Node
    {
        public Chunk(TextSpan span, Block body) : base(span) => Body = body;
        public Block Body { get; }
    }

    /// <summary><c>{stat} [retstat]</c>.</summary>
    public sealed class Block : Node
    {
        public Block(TextSpan span, IReadOnlyList<Stat> statements, ReturnStat? ret) : base(span)
        {
            Statements = statements;
            Return = ret;
        }

        public IReadOnlyList<Stat> Statements { get; }
        public ReturnStat? Return { get; }
    }

    // ---------------------------------------------------------------- statements

    public abstract class Stat : Node
    {
        protected Stat(TextSpan span) : base(span) { }
    }

    public sealed class EmptyStat : Stat
    {
        public EmptyStat(TextSpan span) : base(span) { }
    }

    public sealed class AssignStat : Stat
    {
        public AssignStat(TextSpan span, IReadOnlyList<Expr> targets, IReadOnlyList<Expr> values) : base(span)
        {
            Targets = targets;
            Values = values;
        }

        public IReadOnlyList<Expr> Targets { get; }
        public IReadOnlyList<Expr> Values { get; }
    }

    /// <summary>
    /// Lluna compound assignment <c>x += e</c> (also <c>-= *= /= //= %= ^= ..=</c>): <see cref="Operation"/> is
    /// <c>x + e</c> with the target as its left operand (the same node), so checking reads it like Lua would.
    /// </summary>
    public sealed class CompoundAssignStat : Stat
    {
        public CompoundAssignStat(TextSpan span, BinaryExpr operation, TextSpan operatorSpan) : base(span)
        {
            Operation = operation;
            OperatorSpan = operatorSpan;
        }

        public BinaryExpr Operation { get; }

        /// <summary>The span of the <c>+=</c> token.</summary>
        public TextSpan OperatorSpan { get; }

        public Expr Target => Operation.Left;
        public Expr Value => Operation.Right;
    }

    public sealed class CallStat : Stat
    {
        public CallStat(TextSpan span, Expr call) : base(span) => Call = call;
        public Expr Call { get; }
    }

    public sealed class LabelStat : Stat
    {
        public LabelStat(TextSpan span, NameNode name) : base(span) => Name = name;
        public NameNode Name { get; }
    }

    public sealed class BreakStat : Stat
    {
        public BreakStat(TextSpan span) : base(span) { }
    }

    /// <summary>Lluna <c>continue</c>: the next iteration of the innermost loop (a contextual word at statement start).</summary>
    public sealed class ContinueStat : Stat
    {
        public ContinueStat(TextSpan span) : base(span) { }
    }

    public sealed class GotoStat : Stat
    {
        public GotoStat(TextSpan span, NameNode label) : base(span) => Label = label;
        public NameNode Label { get; }
    }

    public sealed class DoStat : Stat
    {
        public DoStat(TextSpan span, Block body) : base(span) => Body = body;
        public Block Body { get; }
    }

    public sealed class WhileStat : Stat
    {
        public WhileStat(TextSpan span, Expr condition, Block body) : base(span)
        {
            Condition = condition;
            Body = body;
        }

        public Expr Condition { get; }
        public Block Body { get; }
    }

    public sealed class RepeatStat : Stat
    {
        public RepeatStat(TextSpan span, Block body, Expr condition) : base(span)
        {
            Body = body;
            Condition = condition;
        }

        public Block Body { get; }
        public Expr Condition { get; }
    }

    /// <summary>One <c>if</c>/<c>elseif</c> arm.</summary>
    public sealed class IfClause : Node
    {
        public IfClause(TextSpan span, Expr condition, Block body) : base(span)
        {
            Condition = condition;
            Body = body;
        }

        public Expr Condition { get; }
        public Block Body { get; }
    }

    public sealed class IfStat : Stat
    {
        public IfStat(TextSpan span, IReadOnlyList<IfClause> clauses, Block? elseBody) : base(span)
        {
            Clauses = clauses;
            Else = elseBody;
        }

        public IReadOnlyList<IfClause> Clauses { get; }
        public Block? Else { get; }
    }

    /// <summary>One case of a <c>when</c>: a value compared with <c>==</c>, or <c>is T</c>.</summary>
    public sealed class MatchCase : Node
    {
        public MatchCase(TextSpan span, Expr? value, IsExpr? test) : base(span)
        {
            Value = value;
            Test = test;
        }

        public Expr? Value { get; }

        /// <summary><c>is T</c>: an <see cref="IsExpr"/> whose operand is the match's subject (the same node).</summary>
        public IsExpr? Test { get; }

        /// <summary>For a value: <c>subject == value</c> (built by the checker for narrowing).</summary>
        internal BinaryExpr? Equality { get; set; }
    }

    /// <summary><c>when A, B then body</c>.</summary>
    public sealed class MatchArm : Node
    {
        public MatchArm(TextSpan span, IReadOnlyList<MatchCase> cases, TextSpan head, Block body) : base(span)
        {
            Cases = cases;
            Head = head;
            Body = body;
        }

        public IReadOnlyList<MatchCase> Cases { get; }

        /// <summary>From <c>when</c> to the end of <c>then</c>.</summary>
        public TextSpan Head { get; }

        public Block Body { get; }
    }

    /// <summary>Lluna <c>match e when … then … else … end</c> (plan §12.6 D1).</summary>
    public sealed class MatchStat : Stat
    {
        public MatchStat(TextSpan span, Expr subject, IReadOnlyList<MatchArm> arms, Block? elseBody) : base(span)
        {
            Subject = subject;
            Arms = arms;
            Else = elseBody;
        }

        public Expr Subject { get; }
        public IReadOnlyList<MatchArm> Arms { get; }
        public Block? Else { get; }
    }

    /// <summary>A name with an optional type (for loops, typed name lists).</summary>
    public sealed class TypedName : Node
    {
        public TypedName(TextSpan span, NameNode name, TypeNode? type) : base(span)
        {
            Name = name;
            Type = type;
        }

        public NameNode Name { get; }
        public TypeNode? Type { get; }
    }

    public sealed class NumericForStat : Stat
    {
        public NumericForStat(TextSpan span, TypedName variable, Expr start, Expr limit, Expr? step, Block body) : base(span)
        {
            Variable = variable;
            Start = start;
            Limit = limit;
            Step = step;
            Body = body;
        }

        public TypedName Variable { get; }
        public Expr Start { get; }
        public Expr Limit { get; }
        public Expr? Step { get; }
        public Block Body { get; }
    }

    public sealed class GenericForStat : Stat
    {
        public GenericForStat(TextSpan span, IReadOnlyList<TypedName> variables, IReadOnlyList<Expr> values, Block body) : base(span)
        {
            Variables = variables;
            Values = values;
            Body = body;
        }

        public IReadOnlyList<TypedName> Variables { get; }
        public IReadOnlyList<Expr> Values { get; }
        public Block Body { get; }
    }

    /// <summary><c>function a.b.c:m() … end</c>.</summary>
    public sealed class FunctionStat : Stat
    {
        public FunctionStat(TextSpan span, IReadOnlyList<NameNode> path, NameNode? method, FunctionBody body) : base(span)
        {
            Path = path;
            Method = method;
            Body = body;
        }

        /// <summary><c>@name(args)</c> written before the statement (Lluna files).</summary>
        public IReadOnlyList<AttributeNode> Attributes { get; internal set; } = System.Array.Empty<AttributeNode>();

        public IReadOnlyList<NameNode> Path { get; }
        public NameNode? Method { get; }
        public FunctionBody Body { get; }
    }

    /// <summary><c>local function f</c> or <c>global function f</c>.</summary>
    public sealed class NamedFunctionStat : Stat
    {
        public NamedFunctionStat(TextSpan span, bool isGlobal, NameNode name, FunctionBody body) : base(span)
        {
            IsGlobal = isGlobal;
            Name = name;
            Body = body;
        }

        /// <summary><c>@name(args)</c> written before the statement (Lluna files).</summary>
        public IReadOnlyList<AttributeNode> Attributes { get; internal set; } = System.Array.Empty<AttributeNode>();

        public bool IsGlobal { get; }
        public NameNode Name { get; }
        public FunctionBody Body { get; }
    }

    /// <summary><c>&lt;const&gt;</c> / <c>&lt;close&gt;</c>.</summary>
    public sealed class AttribNode : Node
    {
        public AttribNode(TextSpan span, NameNode name) : base(span) => Name = name;
        public NameNode Name { get; }
    }

    /// <summary>One name of a <c>local</c>/<c>global</c> list: <c>name [&lt;attrib&gt;] [: type]</c>.</summary>
    public sealed class AttName : Node
    {
        public AttName(TextSpan span, NameNode name, AttribNode? attrib, TypeNode? type) : base(span)
        {
            Name = name;
            Attrib = attrib;
            Type = type;
        }

        public NameNode Name { get; }
        public AttribNode? Attrib { get; }
        public TypeNode? Type { get; }
    }

    /// <summary><c>local</c> or <c>global</c> variable declaration; <see cref="DefaultAttrib"/> is the prefix attribute.</summary>
    public sealed class VarDeclStat : Stat
    {
        public VarDeclStat(TextSpan span, bool isGlobal, AttribNode? defaultAttrib, IReadOnlyList<AttName> names,
            IReadOnlyList<Expr> values, bool hasAssign) : base(span)
        {
            IsGlobal = isGlobal;
            DefaultAttrib = defaultAttrib;
            Names = names;
            Values = values;
            HasAssign = hasAssign;
        }

        public bool IsGlobal { get; }
        public AttribNode? DefaultAttrib { get; }
        public IReadOnlyList<AttName> Names { get; }
        public IReadOnlyList<Expr> Values { get; }
        public bool HasAssign { get; }

        /// <summary>
        /// <c>local { x, z } = e</c> (v0.10): each name is the field of that name of the single value; the span of the
        /// pattern's braces.
        /// </summary>
        public TextSpan Pattern { get; internal set; }
        public bool IsPattern => Pattern.Length > 0;
    }

    /// <summary><c>global [attrib] *</c>.</summary>
    public sealed class GlobalAllStat : Stat
    {
        public GlobalAllStat(TextSpan span, AttribNode? attrib) : base(span) => Attrib = attrib;
        public AttribNode? Attrib { get; }
    }

    public sealed class ReturnStat : Stat
    {
        public ReturnStat(TextSpan span, IReadOnlyList<Expr> values) : base(span) => Values = values;
        public IReadOnlyList<Expr> Values { get; }
    }

    // ---------------------------------------------------------------- Lluna declarations

    /// <summary><c>@name(args)</c>.</summary>
    public sealed class AttributeNode : Node
    {
        public AttributeNode(TextSpan span, NameNode name, IReadOnlyList<Expr> arguments) : base(span)
        {
            Name = name;
            Arguments = arguments;
        }

        public NameNode Name { get; }
        public IReadOnlyList<Expr> Arguments { get; }
    }

    public enum ExportMode : byte
    {
        Default = 0,
        Local = 1,
        Export = 2,
    }

    /// <summary>Base of Lluna declarations (type, interface, class, enum, declare).</summary>
    public abstract class DeclStat : Stat
    {
        protected DeclStat(TextSpan span, IReadOnlyList<AttributeNode> attributes, ExportMode export, NameNode name) : base(span)
        {
            Attributes = attributes;
            Export = export;
            Name = name;
        }

        public IReadOnlyList<AttributeNode> Attributes { get; }
        public ExportMode Export { get; }
        public NameNode Name { get; }
    }

    public sealed class TypeParam : Node
    {
        public TypeParam(TextSpan span, NameNode name, Variance variance, TypeNode? constraint, TypeNode? defaultType) : base(span)
        {
            Name = name;
            Variance = variance;
            Constraint = constraint;
            Default = defaultType;
        }

        public NameNode Name { get; }
        public Variance Variance { get; }
        public TypeNode? Constraint { get; }
        public TypeNode? Default { get; }
    }

    public enum Variance : byte
    {
        Inferred = 0,
        In = 1,
        Out = 2,
    }

    public sealed class TypeAliasDecl : DeclStat
    {
        public TypeAliasDecl(TextSpan span, IReadOnlyList<AttributeNode> attributes, ExportMode export, NameNode name,
            IReadOnlyList<TypeParam> typeParams, TypeNode type) : base(span, attributes, export, name)
        {
            TypeParams = typeParams;
            Type = type;
        }

        public IReadOnlyList<TypeParam> TypeParams { get; }
        public TypeNode Type { get; }
    }

    public enum MemberKind : byte
    {
        Field,
        Method,
        CallSignature,
        IndexSignature,
        Constructor,
        Getter,
        Setter,
    }

    [System.Flags]
    public enum Modifiers : ushort
    {
        None = 0,
        Private = 1,
        Protected = 2,
        Public = 4,
        Static = 8,
        Readonly = 16,
        Override = 32,
        Abstract = 64,
    }

    /// <summary>Member of an interface, class or declared class.</summary>
    public sealed class MemberNode : Node
    {
        public MemberNode(TextSpan span, MemberKind kind, Modifiers modifiers, NameNode? name, bool optional,
            IReadOnlyList<TypeParam> typeParams, IReadOnlyList<Param> parameters, TypeNode? type, TypeNode? key,
            Expr? defaultValue, Block? body, ReturnType? returns = null) : base(span)
        {
            Returns = returns;
            Kind = kind;
            Modifiers = modifiers;
            Name = name;
            Optional = optional;
            TypeParams = typeParams;
            Parameters = parameters;
            Type = type;
            Key = key;
            DefaultValue = defaultValue;
            Body = body;
        }

        public MemberKind Kind { get; }
        public Modifiers Modifiers { get; }
        public NameNode? Name { get; }
        public bool Optional { get; }
        public IReadOnlyList<TypeParam> TypeParams { get; }
        public IReadOnlyList<Param> Parameters { get; }
        /// <summary>Field type; for a class getter its type; for a signature member its <see cref="FunctionType"/>.</summary>
        public TypeNode? Type { get; }

        /// <summary>Declared results of a class method or constructor (null when not written).</summary>
        public ReturnType? Returns { get; }
        /// <summary>Key type of an index signature.</summary>
        public TypeNode? Key { get; }
        public Expr? DefaultValue { get; }
        public Block? Body { get; }

        /// <summary><c>@name(args)</c> written before the member (<c>@deprecated("use x")</c>).</summary>
        public IReadOnlyList<AttributeNode> Attributes { get; internal set; } = System.Array.Empty<AttributeNode>();

        /// <summary>A class method, constructor, getter or setter with a body, as a function (parameters without <c>self</c>).</summary>
        public FunctionBody? Function { get; internal set; }

        /// <summary>Position of the <c>(</c> of a class method-like member (-1 otherwise).</summary>
        public int OpenParen { get; internal set; } = -1;

        /// <summary>Position just after the <c>)</c> of a class method-like member (-1 otherwise).</summary>
        public int CloseParen { get; internal set; } = -1;
    }

    public sealed class InterfaceDecl : DeclStat
    {
        public InterfaceDecl(TextSpan span, IReadOnlyList<AttributeNode> attributes, ExportMode export, NameNode name,
            IReadOnlyList<TypeParam> typeParams, IReadOnlyList<TypeNode> extends, IReadOnlyList<MemberNode> members)
            : base(span, attributes, export, name)
        {
            TypeParams = typeParams;
            Extends = extends;
            Members = members;
        }

        public IReadOnlyList<TypeParam> TypeParams { get; }
        public IReadOnlyList<TypeNode> Extends { get; }
        public IReadOnlyList<MemberNode> Members { get; }
    }

    public sealed class ClassDecl : DeclStat
    {
        public ClassDecl(TextSpan span, IReadOnlyList<AttributeNode> attributes, ExportMode export, NameNode name,
            bool isAbstract, bool isDeclared, IReadOnlyList<TypeParam> typeParams, TypeNode? extends,
            IReadOnlyList<TypeNode> implements, IReadOnlyList<MemberNode> members) : base(span, attributes, export, name)
        {
            IsAbstract = isAbstract;
            IsDeclared = isDeclared;
            TypeParams = typeParams;
            Extends = extends;
            Implements = implements;
            Members = members;
        }

        public bool IsAbstract { get; }
        /// <summary><c>declare class</c>: a host type, no code.</summary>
        public bool IsDeclared { get; }
        public IReadOnlyList<TypeParam> TypeParams { get; }
        public TypeNode? Extends { get; }
        public IReadOnlyList<TypeNode> Implements { get; }
        public IReadOnlyList<MemberNode> Members { get; }

        /// <summary>Position just after the header (<c>class Name&lt;T&gt; extends B implements I</c>).</summary>
        public int HeaderEnd { get; internal set; }
    }

    public sealed class EnumItem : Node
    {
        public EnumItem(TextSpan span, NameNode name, Expr? value) : base(span)
        {
            Name = name;
            Value = value;
        }

        public NameNode Name { get; }
        public Expr? Value { get; }
    }

    public sealed class EnumDecl : DeclStat
    {
        public EnumDecl(TextSpan span, IReadOnlyList<AttributeNode> attributes, ExportMode export, NameNode name,
            bool isDeclared, NameNode? baseType, IReadOnlyList<EnumItem> items) : base(span, attributes, export, name)
        {
            IsDeclared = isDeclared;
            BaseType = baseType;
            Items = items;
        }

        public bool IsDeclared { get; }
        public NameNode? BaseType { get; }
        public IReadOnlyList<EnumItem> Items { get; }
    }

    /// <summary><c>declare global name: T</c>.</summary>
    public sealed class DeclareGlobalDecl : DeclStat
    {
        public DeclareGlobalDecl(TextSpan span, IReadOnlyList<AttributeNode> attributes, NameNode name, TypeNode type)
            : base(span, attributes, ExportMode.Default, name) => Type = type;

        public TypeNode Type { get; }
    }

    /// <summary><c>declare function a.b:c&lt;T&gt;(…): R</c>; <see cref="DeclStat.Name"/> is the last name.</summary>
    public sealed class DeclareFunctionDecl : DeclStat
    {
        public DeclareFunctionDecl(TextSpan span, IReadOnlyList<AttributeNode> attributes, IReadOnlyList<NameNode> path,
            NameNode? method, FunctionType signature)
            : base(span, attributes, ExportMode.Default, method ?? path[path.Count - 1])
        {
            Path = path;
            Method = method;
            Signature = signature;
        }

        public IReadOnlyList<NameNode> Path { get; }
        public NameNode? Method { get; }
        public FunctionType Signature { get; }
    }

    /// <summary><c>declare extension T … end</c>; <see cref="DeclStat.Name"/> is the first name of the target.</summary>
    public sealed class DeclareExtensionDecl : DeclStat
    {
        public DeclareExtensionDecl(TextSpan span, IReadOnlyList<AttributeNode> attributes, NamedType target,
            IReadOnlyList<MemberNode> members) : base(span, attributes, ExportMode.Default, target.Path[0])
        {
            Target = target;
            Members = members;
        }

        public NamedType Target { get; }
        public IReadOnlyList<MemberNode> Members { get; }
    }

    /// <summary><c>declare module "name" … end</c>; <see cref="DeclStat.Name"/> spans the string.</summary>
    public sealed class DeclareModuleDecl : DeclStat
    {
        public DeclareModuleDecl(TextSpan span, IReadOnlyList<AttributeNode> attributes, NameNode name,
            IReadOnlyList<Stat> declarations) : base(span, attributes, ExportMode.Default, name) => Declarations = declarations;

        public IReadOnlyList<Stat> Declarations { get; }
    }

    // ---------------------------------------------------------------- functions

    public sealed class Param : Node
    {
        public Param(TextSpan span, NameNode? name, bool isVararg, bool optional, TypeNode? type, Expr? defaultValue = null) : base(span)
        {
            Name = name;
            IsVararg = isVararg;
            Optional = optional;
            Type = type;
            Default = defaultValue;
        }

        /// <summary>Lluna <c>n: integer = 1</c>: callers may omit the argument; inside, a nil argument becomes this value.</summary>
        public Expr? Default { get; }

        /// <summary>Null for an anonymous <c>...</c>.</summary>
        public NameNode? Name { get; }
        public bool IsVararg { get; }
        public bool Optional { get; }
        public TypeNode? Type { get; }
    }

    public sealed class FunctionBody : Node
    {
        public FunctionBody(TextSpan span, IReadOnlyList<TypeParam> typeParams, IReadOnlyList<Param> parameters,
            ReturnType? returns, Block body) : base(span)
        {
            TypeParams = typeParams;
            Parameters = parameters;
            Returns = returns;
            Body = body;
        }

        public IReadOnlyList<TypeParam> TypeParams { get; }
        public IReadOnlyList<Param> Parameters { get; }
        public ReturnType? Returns { get; }
        public Block Body { get; }
        public bool IsVararg => Parameters.Count > 0 && Parameters[Parameters.Count - 1].IsVararg;

        /// <summary>Position just after the <c>)</c> and the result annotation: where the body's code starts.</summary>
        public int HeaderEnd { get; internal set; } = -1;
    }

    // ---------------------------------------------------------------- expressions

    public abstract class Expr : Node
    {
        protected Expr(TextSpan span) : base(span) { }
    }

    public enum LiteralKind : byte
    {
        Nil,
        True,
        False,
        Number,
        String,
        Vararg,
    }

    public sealed class LiteralExpr : Expr
    {
        public LiteralExpr(TextSpan span, LiteralKind kind) : base(span) => Kind = kind;
        public LiteralKind Kind { get; }
    }

    public sealed class NameExpr : Expr
    {
        public NameExpr(NameNode name) : base(name.Span) => Name = name;
        public NameNode Name { get; }
    }

    /// <summary><c>obj[key]</c>.</summary>
    public sealed class IndexExpr : Expr
    {
        public IndexExpr(TextSpan span, Expr target, Expr key) : base(span)
        {
            Target = target;
            Key = key;
        }

        public Expr Target { get; }
        public Expr Key { get; }

        /// <summary>Position of the <c>?</c> of <c>obj?.[key]</c> (v0.10 optional chain); -1 for a plain index.</summary>
        public int OptionalAt { get; internal set; } = -1;
        public bool Optional => OptionalAt >= 0;
    }

    /// <summary><c>obj.name</c>.</summary>
    public sealed class FieldExpr : Expr
    {
        public FieldExpr(TextSpan span, Expr target, NameNode name) : base(span)
        {
            Target = target;
            Name = name;
        }

        public Expr Target { get; }
        public NameNode Name { get; }

        /// <summary>Position of the <c>.</c> (or of the <c>?</c> of <c>?.</c>).</summary>
        public int DotAt { get; internal set; } = -1;

        /// <summary>Position of the <c>?</c> of <c>obj?.name</c> (v0.10 optional chain); -1 for a plain field.</summary>
        public int OptionalAt { get; internal set; } = -1;
        public bool Optional => OptionalAt >= 0;
    }

    /// <summary><c>f::&lt;T&gt;(args)</c> or <c>obj:m::&lt;T&gt;(args)</c> (<see cref="Method"/> set).</summary>
    public sealed class CallExpr : Expr
    {
        public CallExpr(TextSpan span, Expr callee, NameNode? method, IReadOnlyList<TypeNode> typeArgs,
            IReadOnlyList<Expr> arguments) : base(span)
        {
            Callee = callee;
            Method = method;
            TypeArgs = typeArgs;
            Arguments = arguments;
        }

        public Expr Callee { get; }
        public NameNode? Method { get; }
        public IReadOnlyList<TypeNode> TypeArgs { get; }
        public IReadOnlyList<Expr> Arguments { get; }

        /// <summary>Position of the <c>:</c> of a method call (or of the <c>?</c> of <c>?:</c>); -1 otherwise.</summary>
        public int ColonAt { get; internal set; } = -1;

        /// <summary>Position of the <c>?</c> of <c>obj?:m()</c> (v0.10 optional chain); -1 otherwise.</summary>
        public int OptionalAt { get; internal set; } = -1;
        public bool Optional => OptionalAt >= 0;

        /// <summary>Span of the arguments: <c>(…)</c>, a string or a table constructor.</summary>
        public TextSpan ArgsSpan { get; internal set; }
    }

    public sealed class FunctionExpr : Expr
    {
        public FunctionExpr(TextSpan span, FunctionBody body) : base(span) => Body = body;
        public FunctionBody Body { get; }

        /// <summary>Position of the <c>=&gt;</c> of a short function <c>(x) =&gt; e</c> (v0.10); -1 for <c>function … end</c>.</summary>
        public int ArrowAt { get; internal set; } = -1;
        public bool IsArrow => ArrowAt >= 0;
    }

    /// <summary>Optional chains (v0.10): <c>a?.b.c</c> is one chain of links (fields, indexes, calls) on <c>a</c>.</summary>
    public static class OptionalChain
    {
        /// <summary>The expression a link applies to (null when <paramref name="e"/> is not a link).</summary>
        public static Expr? TargetOf(Expr e) =>
            e is FieldExpr f ? f.Target : e is IndexExpr x ? x.Target : e is CallExpr c ? c.Callee : null;

        /// <summary>Whether <paramref name="e"/> or a link below it (down to the chain's base) is optional.</summary>
        public static bool Has(Expr e)
        {
            for (Expr? x = e; x != null; x = TargetOf(x))
                if (x is FieldExpr f && f.Optional || x is IndexExpr i && i.Optional || x is CallExpr c && c.Optional) return true;
            return false;
        }

        public static bool IsOptional(Expr e) => e is FieldExpr f && f.Optional || e is IndexExpr i && i.Optional || e is CallExpr c && c.Optional;
    }

    /// <summary>Expressions the generated code may read twice, or read early (v0.10 <c>?.</c>, <c>??</c>, <c>local { }</c>).</summary>
    public static class SimpleExpr
    {
        /// <summary>
        /// A name, a literal, or fields and indexes (with a literal or name key) of one, possibly in parentheses, cast or
        /// asserted non-nil: reading it again calls nothing (but <c>__index</c>) and gives the same value.
        /// </summary>
        public static bool Is(Expr e)
        {
            for (int depth = 0; depth < 64; depth++)
            {
                switch (e)
                {
                    case NameExpr _:
                    case LiteralExpr _:
                        return true;
                    case FieldExpr f:
                        e = f.Target;
                        continue;
                    case IndexExpr x:
                        if (!(x.Key is LiteralExpr || x.Key is NameExpr)) return false;
                        e = x.Target;
                        continue;
                    case ParenExpr p:
                        e = p.Inner;
                        continue;
                    case CastExpr c:
                        e = c.Operand;
                        continue;
                    case NonNilExpr n:
                        e = n.Operand;
                        continue;
                    case UnaryExpr u when u.Op == TokenKind.Not:
                        e = u.Operand;
                        continue;
                    case UnaryExpr u when u.Op == TokenKind.Minus && u.Operand is LiteralExpr:
                        return true; // a negative number
                    default:
                        return false;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// <c>`text{e}text`</c> (v0.10): <see cref="Pieces"/> are the string's tokens (one for a string without expressions,
    /// else head, middles and tail), <see cref="Values"/> the embedded expressions between them.
    /// </summary>
    public sealed class TemplateExpr : Expr
    {
        public TemplateExpr(TextSpan span, IReadOnlyList<TextSpan> pieces, IReadOnlyList<Expr> values) : base(span)
        {
            Pieces = pieces;
            Values = values;
        }

        public IReadOnlyList<TextSpan> Pieces { get; }
        public IReadOnlyList<Expr> Values { get; }
    }

    public enum TableFieldKind : byte
    {
        /// <summary><c>[k] = v</c></summary>
        Keyed,
        /// <summary><c>name = v</c></summary>
        Named,
        /// <summary><c>v</c></summary>
        Positional,
    }

    public sealed class TableField : Node
    {
        public TableField(TextSpan span, TableFieldKind kind, Expr? key, NameNode? name, Expr value) : base(span)
        {
            Kind = kind;
            Key = key;
            Name = name;
            Value = value;
        }

        public TableFieldKind Kind { get; }
        public Expr? Key { get; }
        public NameNode? Name { get; }
        public Expr Value { get; }
    }

    public sealed class TableExpr : Expr
    {
        public TableExpr(TextSpan span, IReadOnlyList<TableField> fields) : base(span) => Fields = fields;
        public IReadOnlyList<TableField> Fields { get; }
    }

    public sealed class BinaryExpr : Expr
    {
        public BinaryExpr(TextSpan span, TokenKind op, Expr left, Expr right) : base(span)
        {
            Op = op;
            Left = left;
            Right = right;
        }

        public TokenKind Op { get; }
        public Expr Left { get; }
        public Expr Right { get; }
    }

    public sealed class UnaryExpr : Expr
    {
        public UnaryExpr(TextSpan span, TokenKind op, Expr operand) : base(span)
        {
            Op = op;
            Operand = operand;
        }

        public TokenKind Op { get; }
        public Expr Operand { get; }
    }

    public sealed class ParenExpr : Expr
    {
        public ParenExpr(TextSpan span, Expr inner) : base(span) => Inner = inner;
        public Expr Inner { get; }
    }

    /// <summary><c>e as T</c> (erased).</summary>
    public sealed class CastExpr : Expr
    {
        public CastExpr(TextSpan span, Expr operand, TypeNode type) : base(span)
        {
            Operand = operand;
            Type = type;
        }

        public Expr Operand { get; }
        public TypeNode Type { get; }
    }

    /// <summary><c>e is T</c> (lowered to a runtime test).</summary>
    public sealed class IsExpr : Expr
    {
        public IsExpr(TextSpan span, Expr operand, TypeNode type) : base(span)
        {
            Operand = operand;
            Type = type;
        }

        public Expr Operand { get; }
        public TypeNode Type { get; }
    }

    /// <summary><c>e!</c> (erased).</summary>
    public sealed class NonNilExpr : Expr
    {
        public NonNilExpr(TextSpan span, Expr operand) : base(span) => Operand = operand;
        public Expr Operand { get; }
    }

    /// <summary>Placeholder after a syntax error, so later stages always get a tree.</summary>
    public sealed class ErrorExpr : Expr
    {
        public ErrorExpr(TextSpan span) : base(span) { }
    }

    // ---------------------------------------------------------------- types

    public abstract class TypeNode : Node
    {
        protected TypeNode(TextSpan span) : base(span) { }
    }

    /// <summary><c>a.b.C&lt;Args&gt;</c>; also the built-ins (<c>integer</c>, <c>any</c>…), resolved by the binder.</summary>
    public sealed class NamedType : TypeNode
    {
        public NamedType(TextSpan span, IReadOnlyList<NameNode> path, IReadOnlyList<TypeNode> typeArgs) : base(span)
        {
            Path = path;
            TypeArgs = typeArgs;
        }

        public IReadOnlyList<NameNode> Path { get; }
        public IReadOnlyList<TypeNode> TypeArgs { get; }
    }

    /// <summary><c>nil</c>, <c>true</c>, <c>false</c>, a number (maybe negative) or a string.</summary>
    public sealed class LiteralType : TypeNode
    {
        public LiteralType(TextSpan span, LiteralKind kind) : base(span) => Kind = kind;
        public LiteralKind Kind { get; }
    }

    /// <summary><c>integer range 0 .. 255</c> (plan §12.6): a base type and two literal bounds.</summary>
    public sealed class RangeType : TypeNode
    {
        public RangeType(TextSpan span, TypeNode element, LiteralType low, LiteralType high) : base(span)
        {
            Element = element;
            Low = low;
            High = high;
        }

        public TypeNode Element { get; }
        public LiteralType Low { get; }
        public LiteralType High { get; }
    }

    public sealed class ArrayType : TypeNode
    {
        public ArrayType(TextSpan span, TypeNode element) : base(span) => Element = element;
        public TypeNode Element { get; }
    }

    public sealed class OptionalType : TypeNode
    {
        public OptionalType(TextSpan span, TypeNode inner) : base(span) => Inner = inner;
        public TypeNode Inner { get; }
    }

    public sealed class IndexedAccessType : TypeNode
    {
        public IndexedAccessType(TextSpan span, TypeNode target, TypeNode key) : base(span)
        {
            Target = target;
            Key = key;
        }

        public TypeNode Target { get; }
        public TypeNode Key { get; }
    }

    public sealed class UnionType : TypeNode
    {
        public UnionType(TextSpan span, IReadOnlyList<TypeNode> members) : base(span) => Members = members;
        public IReadOnlyList<TypeNode> Members { get; }
    }

    public sealed class IntersectionType : TypeNode
    {
        public IntersectionType(TextSpan span, IReadOnlyList<TypeNode> members) : base(span) => Members = members;
        public IReadOnlyList<TypeNode> Members { get; }
    }

    public enum TypeOperator : byte
    {
        Readonly,
        Distinct,
        DistinctOpaque,
        Keyof,
    }

    public sealed class OperatorType : TypeNode
    {
        public OperatorType(TextSpan span, TypeOperator op, TypeNode operand) : base(span)
        {
            Op = op;
            Operand = operand;
        }

        public TypeOperator Op { get; }
        public TypeNode Operand { get; }
    }

    /// <summary><c>typeof a.b</c>.</summary>
    public sealed class TypeofType : TypeNode
    {
        public TypeofType(TextSpan span, IReadOnlyList<NameNode> path) : base(span) => Path = path;
        public IReadOnlyList<NameNode> Path { get; }
    }

    /// <summary>Returned values: one type, or a list in parentheses (<c>()</c> = none), with an optional variadic tail.</summary>
    public sealed class ReturnType : Node
    {
        public ReturnType(TextSpan span, IReadOnlyList<TypeNode> types, TypeNode? varargType, bool hasVararg) : base(span)
        {
            Types = types;
            VarargType = varargType;
            HasVararg = hasVararg;
        }

        /// <summary>Linked results <c>(true) | (false, Refusal)</c> (plan §12.3): <see cref="Types"/> is empty.</summary>
        public ReturnType(TextSpan span, IReadOnlyList<ReturnType> alternatives) : base(span)
        {
            Types = System.Array.Empty<TypeNode>();
            Alternatives = alternatives;
        }

        public IReadOnlyList<ReturnType>? Alternatives { get; }

        public IReadOnlyList<TypeNode> Types { get; }
        public TypeNode? VarargType { get; }
        public bool HasVararg { get; }
    }

    /// <summary><c>fun&lt;T&gt;(a: A, ...: B): R</c>.</summary>
    public sealed class FunctionType : TypeNode
    {
        public FunctionType(TextSpan span, IReadOnlyList<TypeParam> typeParams, IReadOnlyList<Param> parameters,
            ReturnType? returns) : base(span)
        {
            TypeParams = typeParams;
            Parameters = parameters;
            Returns = returns;
        }

        public IReadOnlyList<TypeParam> TypeParams { get; }
        public IReadOnlyList<Param> Parameters { get; }
        public ReturnType? Returns { get; }
    }

    /// <summary><c>{ a: T, [K]: V }</c>.</summary>
    public sealed class ShapeType : TypeNode
    {
        public ShapeType(TextSpan span, IReadOnlyList<MemberNode> members) : base(span) => Members = members;
        public IReadOnlyList<MemberNode> Members { get; }
    }

    public sealed class TupleType : TypeNode
    {
        public TupleType(TextSpan span, IReadOnlyList<TypeNode> elements) : base(span) => Elements = elements;
        public IReadOnlyList<TypeNode> Elements { get; }
    }

    /// <summary><c>( T )</c> or <c>()</c> (<see cref="Inner"/> null: no values).</summary>
    public sealed class ParenType : TypeNode
    {
        public ParenType(TextSpan span, TypeNode? inner) : base(span) => Inner = inner;
        public TypeNode? Inner { get; }
    }

    public sealed class ErrorType : TypeNode
    {
        public ErrorType(TextSpan span) : base(span) { }
    }
}
