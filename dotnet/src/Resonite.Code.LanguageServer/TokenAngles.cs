using Resonite.Code.Syntax;

namespace Resonite.Code.LanguageServer;

internal static class TokenAngles
{
    public static int MatchingOpen(List<Token> tokens, int close)
    {
        var depth = 0;
        for (var index = close; index >= 0; index--)
        {
            if (tokens[index].IsSymbol(">"))
                depth++;
            else if (tokens[index].IsSymbol("<") && --depth == 0)
                return index;
        }

        return -1;
    }

    public static int MatchingClose(List<Token> tokens, int open, int end)
    {
        var depth = 0;
        for (var index = open; index < end; index++)
        {
            if (tokens[index].IsSymbol("<"))
                depth++;
            else if (tokens[index].IsSymbol(">") && --depth == 0)
                return index;
        }

        return -1;
    }
}
