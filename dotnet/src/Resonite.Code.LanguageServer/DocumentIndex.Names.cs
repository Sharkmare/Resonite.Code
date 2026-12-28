using Resonite.Code.Syntax;

namespace Resonite.Code.LanguageServer;

public sealed partial class DocumentIndex
{
    private void VariablePath(Token token, bool declaration)
    {
        var span = source.Span(token);
        var quoted = token.Kind == TokenKind.String;
        var nameSpan = quoted ? new SourceSpan(span.Line, span.Column + 1, Math.Max(0, span.Length - 2)) : span;
        var symbol = new NameSymbol(NameKind.Variable, "variables", token.Text);
        names.Add(new NameOccurrence(symbol, nameSpan, declaration, quoted));
        if (declaration)
            declared.Add(symbol);
        Semantic(span, quoted ? SemanticKind.String : SemanticKind.Variable, declaration);
    }

    private void DeclareGraphName(Token name, Block block, bool isInput)
    {
        var span = source.Span(name);
        var scope = block.GraphScope ?? "";
        Declare(new NameSymbol(NameKind.GraphName, scope, name.Text), span);
        if (isInput)
            graphInputs.Add((scope, name.Text));
        Semantic(span, SemanticKind.Variable, true);
    }

    private void PendingBare(Token name, Block block)
    {
        var semanticIndex = Semantic(source.Span(name), SemanticKind.Variable, false);
        pending.Add(new PendingName(name.Text, source.Span(name), false, block.ObjectScope, block.GraphScope, semanticIndex));
    }

    // `as <id>` anywhere in the statement declares an id in scope, or names a graph at the top of a file.
    private void DeclareAs(List<Token> statement, string? scope, NameKind kind)
    {
        var asAt = AsIndex(statement);
        if (asAt < 0)
            return;
        Keyword(statement[asAt]);
        if (asAt + 1 >= statement.Count || statement[asAt + 1].Kind != TokenKind.Identifier)
            return;
        var span = source.Span(statement[asAt + 1]);
        if (scope is not null)
            Declare(new NameSymbol(kind, scope, statement[asAt + 1].Text), span);
        Semantic(span, SemanticKind.Variable, true);
    }

    private void Declare(NameSymbol symbol, SourceSpan span)
    {
        names.Add(new NameOccurrence(symbol, span, true));
        declared.Add(symbol);
    }

    private void ResolvePending()
    {
        foreach (var name in pending)
        {
            NameSymbol? symbol = null;
            if (name.GraphScope is { } graphScope && (!name.At || graphInputs.Contains((graphScope, name.Name))))
            {
                var candidate = new NameSymbol(NameKind.GraphName, graphScope, name.Name);
                if (declared.Contains(candidate))
                    symbol = candidate;
            }

            if (symbol is null && name.At && name.ObjectScope is { } objectScope)
            {
                var candidate = new NameSymbol(NameKind.ObjectId, objectScope, name.Name);
                if (declared.Contains(candidate))
                    symbol = candidate;
            }

            if (symbol is not null)
                names.Add(new NameOccurrence(symbol, name.Span, false));
            else if (!name.At)
                semantics[name.SemanticIndex] = semantics[name.SemanticIndex] with { Kind = SemanticKind.EnumMember };
        }
    }
}
