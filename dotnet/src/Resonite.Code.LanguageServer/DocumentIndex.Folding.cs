using Resonite.Code.Syntax;

namespace Resonite.Code.LanguageServer;

public sealed partial class DocumentIndex
{
    private void FoldGroups(List<Token> statement)
    {
        var opens = new Stack<Token>();
        foreach (var token in statement)
        {
            if (token.IsSymbol("(") || token.IsSymbol("["))
                opens.Push(token);
            else if ((token.IsSymbol(")") || token.IsSymbol("]")) && opens.Count > 0)
            {
                var open = opens.Pop();
                if (token.Position.Line - 1 > open.Position.Line)
                    folds.Add(new FoldRange(open.Position.Line, token.Position.Line - 1, false));
            }
        }
    }

    private void FoldComments()
    {
        var runStart = 0;
        var runEnd = 0;
        foreach (var comment in source.Comments())
        {
            var whole = source.Line(comment.Line)[..(comment.Column - 1)].Trim().Length == 0;
            if (!whole)
                continue;
            if (runEnd == comment.Line - 1 && runStart > 0)
                runEnd = comment.Line;
            else
            {
                AddCommentFold(runStart, runEnd);
                runStart = runEnd = comment.Line;
            }

            Semantic(comment, SemanticKind.Comment, false);
        }

        AddCommentFold(runStart, runEnd);
        foreach (var comment in source.Comments())
            if (source.Line(comment.Line)[..(comment.Column - 1)].Trim().Length > 0)
                Semantic(comment, SemanticKind.Comment, false);
    }

    private void AddCommentFold(int start, int end)
    {
        if (start > 0 && end > start)
            folds.Add(new FoldRange(start, end, true));
    }
}
