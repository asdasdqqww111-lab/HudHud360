namespace HudHud360.Core.Expressions;

public abstract record ExprNode;
public sealed record LiteralNode(object? Value) : ExprNode;
public sealed record VariableNode(string Name) : ExprNode;
public sealed record UnaryNode(string Op, ExprNode Operand) : ExprNode;
public sealed record BinaryNode(string Op, ExprNode Left, ExprNode Right) : ExprNode;
public sealed record CallNode(string Name, IReadOnlyList<ExprNode> Args) : ExprNode;
