using System.Globalization;
using HudHud360.Core.Common;

namespace HudHud360.Core.Expressions;

/// <summary>Recursive-descent parser. Produces an AST; never compiles to code or SQL.</summary>
public static class ExpressionParser
{
    public const int MaxLength = 4000;
    public const int MaxDepth = 64;

    public static ExprNode Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new HudHudException(ErrorCategory.Expression, "المعادلة فارغة.");
        if (text.Length > MaxLength) throw new HudHudException(ErrorCategory.Expression, "المعادلة أطول من الحد المسموح.");
        var p = new State(Lexer.Tokenize(text.TrimStart('=')));
        var node = p.ParseOr(0);
        if (p.Peek.Kind != TokenKind.End) throw Lexer.Error($"رمز زائد «{p.Peek.Text}»", p.Peek.Position);
        // Even a flat chain of operators can build a deeply left-nested tree.
        ValidateDepth(node, 0);
        return node;
    }

    private static void ValidateDepth(ExprNode node, int depth)
    {
        if (depth > MaxDepth) throw new HudHudException(ErrorCategory.Expression, "المعادلة متداخلة بشكل مفرط.");
        switch (node)
        {
            case UnaryNode u: ValidateDepth(u.Operand, depth + 1); break;
            case BinaryNode b: ValidateDepth(b.Left, depth + 1); ValidateDepth(b.Right, depth + 1); break;
            case CallNode c: foreach (var arg in c.Args) ValidateDepth(arg, depth + 1); break;
        }
    }

    public static bool TryParse(string text, out ExprNode? node, out string? error)
    {
        try { node = Parse(text); error = null; return true; }
        catch (HudHudException ex) { node = null; error = ex.UserMessage; return false; }
    }

    private sealed class State(List<Token> tokens)
    {
        private int _pos;
        public Token Peek => tokens[_pos];
        private Token Next() => tokens[_pos++];
        private bool IsOp(params string[] ops) => Peek.Kind == TokenKind.Operator && ops.Contains(Peek.Text)
            || Peek.Kind == TokenKind.Identifier && ops.Contains(Peek.Text.ToLowerInvariant());

        private static void Depth(int d) { if (d > MaxDepth) throw new HudHudException(ErrorCategory.Expression, "المعادلة متداخلة بشكل مفرط."); }

        public ExprNode ParseOr(int d)
        {
            Depth(d);
            var left = ParseAnd(d);
            while (IsOp("||", "or", "xor"))
            {
                var op = Next().Text.Equals("xor", StringComparison.OrdinalIgnoreCase) ? "xor" : "or";
                left = new BinaryNode(op, left, ParseAnd(d));
            }
            return left;
        }
        private ExprNode ParseAnd(int d)
        {
            var left = ParseNot(d);
            while (IsOp("&&", "and")) { Next(); left = new BinaryNode("and", left, ParseNot(d)); }
            return left;
        }
        private ExprNode ParseNot(int d)
        {
            Depth(d);
            if (IsOp("!", "not")) { Next(); return new UnaryNode("not", ParseNot(d + 1)); }
            return ParseComparison(d);
        }
        private ExprNode ParseComparison(int d)
        {
            var left = ParseConcat(d);
            while (IsOp("=", "==", "!=", "<>", ">", "<", ">=", "<="))
            {
                var op = Next().Text switch { "==" => "=", "<>" => "!=", var o => o };
                left = new BinaryNode(op, left, ParseConcat(d));
            }
            return left;
        }
        private ExprNode ParseConcat(int d)
        {
            var left = ParseAdditive(d);
            while (IsOp("&")) { Next(); left = new BinaryNode("&", left, ParseAdditive(d)); }
            return left;
        }
        private ExprNode ParseAdditive(int d)
        {
            var left = ParseMultiplicative(d);
            while (IsOp("+", "-")) { var op = Next().Text; left = new BinaryNode(op, left, ParseMultiplicative(d)); }
            return left;
        }
        private ExprNode ParseMultiplicative(int d)
        {
            var left = ParseUnary(d);
            while (IsOp("*", "/", "%")) { var op = Next().Text; left = new BinaryNode(op, left, ParseUnary(d)); }
            return left;
        }
        private ExprNode ParseUnary(int d)
        {
            Depth(d);
            if (IsOp("-")) { Next(); return new UnaryNode("-", ParseUnary(d + 1)); }
            if (IsOp("+")) { Next(); return new UnaryNode("+", ParseUnary(d + 1)); }
            var left = ParsePrimary(d);
            if (!IsOp("^")) return left;
            Next();
            return new BinaryNode("^", left, ParseUnary(d + 1));
        }
        private ExprNode ParsePrimary(int d)
        {
            Depth(d);
            var t = Next();
            switch (t.Kind)
            {
                case TokenKind.Number: return new LiteralNode(decimal.Parse(t.Text, CultureInfo.InvariantCulture));
                case TokenKind.String: return new LiteralNode(t.Text);
                case TokenKind.LParen:
                    var inner = ParseOr(d + 1);
                    if (Next().Kind != TokenKind.RParen) throw Lexer.Error("قوس ) مفقود", t.Position);
                    return inner;
                case TokenKind.Field: return new VariableNode(t.Text);
                case TokenKind.Identifier:
                    var lower = t.Text.ToLowerInvariant();
                    if (lower is "true" or "صح") return new LiteralNode(true);
                    if (lower is "false" or "خطأ") return new LiteralNode(false);
                    if (lower == "null") return new LiteralNode(null);
                    if (Peek.Kind == TokenKind.LParen)
                    {
                        Next();
                        var args = new List<ExprNode>();
                        if (Peek.Kind != TokenKind.RParen)
                        {
                            do { args.Add(ParseOr(d + 1)); } while (Peek.Kind == TokenKind.Comma && Next().Kind == TokenKind.Comma);
                        }
                        if (Next().Kind != TokenKind.RParen) throw Lexer.Error("قوس ) مفقود بعد معاملات الدالة", t.Position);
                        if (!ExpressionFunctions.IsKnown(t.Text)) throw Lexer.Error($"دالة غير معروفة «{t.Text}»", t.Position);
                        return new CallNode(t.Text.ToUpperInvariant(), args.AsReadOnly());
                    }
                    return new VariableNode(t.Text);
                default:
                    throw Lexer.Error(t.Kind == TokenKind.End ? "نهاية غير متوقعة للمعادلة" : $"رمز غير متوقع «{t.Text}»", t.Position);
            }
        }
    }
}
