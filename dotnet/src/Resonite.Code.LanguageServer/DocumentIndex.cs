using Resonite.Code.Syntax;

namespace Resonite.Code.LanguageServer;

/// <summary>What a name in the text stands for.</summary>
public enum NameKind
{
    ObjectId,
    GraphName,
    Module,
    Variable,
}

public sealed record NameSymbol(NameKind Kind, string Scope, string Name)
{
    public const string ModuleScopePrefix = "module:";

    /// <summary>A module and its ports are one name in every open document, unlike anything else.</summary>
    public bool SharedAcrossDocuments => Kind == NameKind.Module || Scope.StartsWith(ModuleScopePrefix, StringComparison.Ordinal);
}

/// <summary>One place a name is written, where a Quoted Span covers only the characters inside the quotes.</summary>
public sealed record NameOccurrence(NameSymbol Symbol, SourceSpan Span, bool IsDeclaration, bool Quoted = false);

/// <summary>A possible module or port name, left to the server since modules come from every open document.</summary>
public sealed record ModuleUse(string Module, string? Port, SourceSpan Span);

public sealed record ModulePort(string Name, string? Type, bool HasDefault);

public sealed record ModuleInfo(string Name, SourceSpan NameSpan, List<ModulePort> Inputs);

/// <summary>The LSP SymbolKind values the outline uses.</summary>
public enum OutlineKind
{
    Module = 2,
    Namespace = 3,
    Package = 4,
    Class = 5,
    Method = 6,
    Property = 7,
    Field = 8,
    Function = 12,
    Variable = 13,
    Constant = 14,
    Key = 20,
    Event = 24,
    Operator = 25,
}

public sealed class OutlineSymbol(string name, string? detail, OutlineKind kind, SourcePosition start, SourceSpan selection)
{
    public string Name { get; } = name;

    public string? Detail { get; } = detail;

    public OutlineKind Kind { get; } = kind;

    public SourcePosition Start { get; } = start;

    public SourcePosition End { get; set; } = new(selection.Line, selection.EndColumn);

    public SourceSpan Selection { get; } = selection;

    public List<OutlineSymbol> Children { get; } = [];
}

public sealed record FoldRange(int StartLine, int EndLine, bool IsComment);

/// <summary>A graph or module block, kept so the runner fix can write under its opening brace.</summary>
public sealed record GraphBlock(string Name, bool IsModule, SourcePosition Header, SourcePosition Open, int CloseLine);

/// <summary>A type written in a type place, nullable when a question mark follows it.</summary>
public sealed record TypeSpan(SourceSpan Span, string Name, int ArgumentCount, bool Nullable);

/// <summary>A literal with the type its shape gives it, or the element type of the value constructor around it.</summary>
public sealed record LiteralSpan(SourceSpan Span, string Type);

/// <summary>LSP semantic token types, in the order of the legend the server sends.</summary>
public enum SemanticKind
{
    Namespace,
    Type,
    Function,
    Parameter,
    Variable,
    Property,
    EnumMember,
    Keyword,
    String,
    Number,
    Operator,
    Comment,
}

public sealed record SemanticToken(SourceSpan Span, SemanticKind Kind, bool Declaration);

/// <summary>A document's structure from keywords and braces, so answers hold while the text does not parse.</summary>
public sealed partial class DocumentIndex
{
    private static readonly HashSet<string> ContinuingSymbols =
        ["+", "-", "*", "/", "%", "<", "<=", ">=", "==", "!=", "&&", "||", "?", ":", "=", ":=", ","];

    private static readonly HashSet<string> OperatorSymbols =
        ["+", "-", "*", "/", "%", "<", ">", "<=", ">=", "==", "!=", "&&", "||", "?", ":", "=", ":=", "!", "|"];

    private static readonly HashSet<string> StatementKeywords =
        ["object", "slot", "graph", "module", "external", "space", "var", "in", "out", "let", "when", "runs", "drive", "fire", "emit", "if", "else"];

    private const int OutlineLabelLimit = 64;

    private readonly SourceText source;
    private readonly List<OutlineSymbol> outline = [];
    private readonly List<FoldRange> folds = [];
    private readonly List<NameOccurrence> names = [];
    private readonly List<ModuleUse> moduleUses = [];
    private readonly List<ModuleInfo> modules = [];
    private readonly List<GraphBlock> graphs = [];
    private readonly List<TypeSpan> types = [];
    private readonly List<LiteralSpan> literals = [];
    private readonly List<SemanticToken> semantics = [];
    private readonly HashSet<NameSymbol> declared = [];
    private readonly HashSet<(string Scope, string Name)> graphInputs = [];
    private readonly List<PendingName> pending = [];

    private enum BlockKind
    {
        File,
        Object,
        Slot,
        Component,
        Graph,
        Module,
        Steps,
        Other,
    }

    private sealed record Block(BlockKind Kind, string? ObjectScope, string? GraphScope, List<OutlineSymbol> Children, Token? Open,
        OutlineSymbol? Symbol, GraphBlock? Graph, ModuleInfo? Module)
    {
        public bool InGraph => Kind is BlockKind.Graph or BlockKind.Module or BlockKind.Steps;
    }

    // An @id resolves to the graph's inputs before the object's ids, once every declaration is known.
    private sealed record PendingName(string Name, SourceSpan Span, bool At, string? ObjectScope, string? GraphScope, int SemanticIndex);

    private sealed record Group(string? Call, bool ValueConstructor, string? ElementType);

    public DocumentIndex(string text)
    {
        source = new SourceText(text);
        Scan();
        ResolvePending();
        FoldComments();
    }

    public SourceText Source => source;

    public IReadOnlyList<OutlineSymbol> Outline => outline;

    public IReadOnlyList<FoldRange> Folds => folds;

    public IReadOnlyList<NameOccurrence> Names => names;

    public IReadOnlyList<ModuleUse> ModuleUses => moduleUses;

    public IReadOnlyList<ModuleInfo> Modules => modules;

    public IReadOnlyList<GraphBlock> Graphs => graphs;

    public IReadOnlyList<TypeSpan> Types => types;

    public IReadOnlyList<LiteralSpan> Literals => literals;

    public IReadOnlyList<SemanticToken> Semantics => semantics;

    public bool Declares(NameSymbol symbol) => declared.Contains(symbol);

    private void Scan()
    {
        var file = new Block(BlockKind.File, null, null, outline, null, null, null, null);
        var blocks = new Stack<Block>([file]);
        var statement = new List<Token>();
        var tokens = source.Tokens;
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Kind == TokenKind.LineEnd)
            {
                if (token.Text == "\n" && Continues(statement) && !StartsStatement(tokens, index + 1))
                    continue;
                Statement(statement, blocks.Peek(), false);
                statement.Clear();
                continue;
            }

            if (token.IsSymbol("{"))
            {
                var symbol = Statement(statement, blocks.Peek(), true);
                blocks.Push(Open(statement, blocks.Peek(), token, symbol));
                statement.Clear();
                continue;
            }

            if (token.IsSymbol("}"))
            {
                Statement(statement, blocks.Peek(), false);
                statement.Clear();
                if (blocks.Count > 1)
                    Close(blocks.Pop(), token.Position.Line, new SourcePosition(token.Position.Line, token.Position.Column + 1));
                continue;
            }

            statement.Add(token);
        }

        Statement(statement, blocks.Peek(), false);
        var lastLine = source.LineCount;
        var end = new SourcePosition(lastLine, source.Line(lastLine).Length + 1);
        while (blocks.Count > 1)
            Close(blocks.Pop(), lastLine + 1, end);
    }

    /// <summary>A break after an operator, `=` or `,` continues a statement, unless it closes type arguments.</summary>
    private static bool Continues(List<Token> statement)
    {
        if (statement.Count == 0)
            return false;
        var last = statement[^1];
        if (last.Kind != TokenKind.Symbol)
            return false;
        if (last.Text == ">")
            return OpenAngles(statement) < 0;
        return ContinuingSymbols.Contains(last.Text);
    }

    // A statement-only keyword ends a line hanging on `=`, so a half-typed line keeps off the next item.
    private static bool StartsStatement(IReadOnlyList<Token> tokens, int from)
    {
        var next = tokens.Skip(from).FirstOrDefault(token => token.Kind != TokenKind.LineEnd);
        return next is not null && (next.Kind == TokenKind.Keyword && StatementKeywords.Contains(next.Text) || next.IsSymbol("}"));
    }

    private static int OpenAngles(List<Token> statement)
    {
        var depth = 0;
        foreach (var token in statement)
        {
            if (token.IsSymbol("<"))
                depth++;
            else if (token.IsSymbol(">"))
                depth--;
        }

        return depth;
    }

    private Block Open(List<Token> statement, Block outer, Token brace, OutlineSymbol? symbol)
    {
        var children = symbol?.Children ?? outer.Children;
        var first = statement.FirstOrDefault();
        if (first is null)
            return outer.InGraph ? outer with { Kind = BlockKind.Steps, Open = brace, Symbol = null, Graph = null, Module = null }
                : new Block(BlockKind.Other, outer.ObjectScope, outer.GraphScope, children, brace, symbol, null, null);
        if (first.IsKeyword("object"))
            return new Block(BlockKind.Object, ScopeKey("object", first), null, children, brace, symbol, null, null);
        if (first.IsKeyword("slot"))
            return new Block(BlockKind.Slot, outer.ObjectScope, null, children, brace, symbol, null, null);
        if (first.IsKeyword("graph"))
        {
            var graph = new GraphBlock(NameText(statement, 1) ?? "", false, first.Position, brace.Position, 0);
            return new Block(BlockKind.Graph, outer.ObjectScope, ScopeKey("graph", first), children, brace, symbol, graph, null);
        }

        if (first.IsKeyword("module"))
        {
            var name = NameText(statement, 1) ?? "";
            var module = modules.LastOrDefault(info => info.NameSpan.Line == first.Position.Line);
            var graph = new GraphBlock(name, true, first.Position, brace.Position, 0);
            return new Block(BlockKind.Module, null, NameSymbol.ModuleScopePrefix + name, children, brace, symbol, graph, module);
        }

        if (outer.InGraph)
            return outer with { Kind = BlockKind.Steps, Children = children, Open = brace, Symbol = symbol, Graph = null, Module = null };
        if (outer.Kind is BlockKind.Object or BlockKind.Slot && first.Kind == TokenKind.Identifier)
            return new Block(BlockKind.Component, outer.ObjectScope, null, children, brace, symbol, null, null);
        return new Block(BlockKind.Other, outer.ObjectScope, outer.GraphScope, children, brace, symbol, null, null);
    }

    private void Close(Block block, int closeLine, SourcePosition end)
    {
        if (block.Symbol is not null)
            block.Symbol.End = end;
        if (block.Open is { } open && closeLine - 1 > open.Position.Line)
            folds.Add(new FoldRange(open.Position.Line, closeLine - 1, false));
        if (block.Graph is { } graph)
            graphs.Add(graph with { CloseLine = closeLine });
    }

    private static string ScopeKey(string kind, Token first) => $"{kind}@{first.Position.Line}:{first.Position.Column}";

    private static string? NameText(List<Token> statement, int at) =>
        at < statement.Count && statement[at].Kind is TokenKind.Identifier or TokenKind.String or TokenKind.Path ? statement[at].Text : null;

    private OutlineSymbol? Statement(List<Token> statement, Block block, bool opensBlock)
    {
        if (statement.Count == 0)
            return null;
        FoldGroups(statement);
        return block.Kind switch
        {
            BlockKind.File => FileItem(statement, block),
            BlockKind.Object or BlockKind.Slot => SlotItem(statement, block),
            BlockKind.Component => ComponentItem(statement, block),
            BlockKind.Graph or BlockKind.Module => GraphItem(statement, block, opensBlock),
            BlockKind.Steps => StepItem(statement, block, opensBlock),
            _ => Expression(statement, 0, statement.Count, block),
        };
    }

    private OutlineSymbol? FileItem(List<Token> statement, Block block)
    {
        var first = statement[0];
        if (first.IsKeyword("object"))
        {
            Keyword(first);
            var scope = ScopeKey("object", first);
            NameToken(statement, 1, SemanticKind.Namespace);
            DeclareAs(statement, scope, NameKind.ObjectId);
            return Add(block, statement, OutlineKind.Class, 1);
        }

        if (first.IsKeyword("graph"))
        {
            Keyword(first);
            NameToken(statement, 1, SemanticKind.Function);
            DeclareAs(statement, null, NameKind.ObjectId);
            return Add(block, statement, OutlineKind.Function, 1);
        }

        if (first.IsKeyword("module"))
        {
            Keyword(first);
            if (statement.Count > 1 && statement[1].Kind == TokenKind.Identifier)
            {
                var span = source.Span(statement[1]);
                Declare(new NameSymbol(NameKind.Module, "module", statement[1].Text), span);
                Semantic(span, SemanticKind.Function, true);
                modules.Add(new ModuleInfo(statement[1].Text, span, []));
            }

            return Add(block, statement, OutlineKind.Module, 1);
        }

        return Expression(statement, 0, statement.Count, block);
    }

    private OutlineSymbol? SlotItem(List<Token> statement, Block block)
    {
        var first = statement[0];
        if (first.IsKeyword("slot") || first.IsKeyword("graph"))
        {
            Keyword(first);
            NameToken(statement, 1, first.IsKeyword("slot") ? SemanticKind.Namespace : SemanticKind.Function);
            DeclareAs(statement, block.ObjectScope, NameKind.ObjectId);
            return Add(block, statement, first.IsKeyword("slot") ? OutlineKind.Namespace : OutlineKind.Function, 1);
        }

        if (first.IsKeyword("space"))
        {
            Keyword(first);
            NameToken(statement, 1, SemanticKind.Namespace);
            DeclareAs(statement, block.ObjectScope, NameKind.ObjectId);
            return Add(block, statement, OutlineKind.Package, 1);
        }

        if (first.IsKeyword("var"))
        {
            Keyword(first);
            if (statement.Count > 1)
                VariablePath(statement[1], true);
            var asAt = AsIndex(statement);
            var end = asAt < 0 ? statement.Count : asAt;
            var equals = IndexOf(statement, "=", 2, end);
            if (statement.Count > 2 && statement[2].IsSymbol(":"))
            {
                Operator(statement[2]);
                TypeAt(statement, 3, equals < 0 ? end : equals);
            }

            if (equals >= 0)
            {
                Operator(statement[equals]);
                Expression(statement, equals + 1, end, block);
            }

            DeclareAs(statement, block.ObjectScope, NameKind.ObjectId);
            return Add(block, statement, OutlineKind.Variable, 1);
        }

        if (first.IsKeyword("external"))
        {
            Keyword(first);
            if (statement.Count > 1 && statement[1].Kind == TokenKind.Identifier)
            {
                var span = source.Span(statement[1]);
                Declare(new NameSymbol(NameKind.ObjectId, block.ObjectScope ?? "", statement[1].Text), span);
                Semantic(span, SemanticKind.Variable, true);
            }

            var equals = IndexOf(statement, "=", 2, statement.Count);
            if (statement.Count > 2 && statement[2].IsSymbol(":"))
                TypeAt(statement, 3, equals < 0 ? statement.Count : equals);
            if (equals >= 0)
                Expression(statement, equals, statement.Count, block);
            return Add(block, statement, OutlineKind.Field, 1);
        }

        if (first.Kind == TokenKind.Identifier && statement.Count > 1 && statement[1].IsSymbol("="))
        {
            Semantic(source.Span(first), SemanticKind.Property, false);
            Operator(statement[1]);
            Expression(statement, 2, statement.Count, block);
            return null;
        }

        if (first.Kind == TokenKind.Identifier)
        {
            var typeEnd = TypeAt(statement, 0, statement.Count, component: true);
            DeclareAs(statement, block.ObjectScope, NameKind.ObjectId);
            if (typeEnd < statement.Count && !statement[typeEnd].IsKeyword("as"))
                Expression(statement, typeEnd, statement.Count, block);
            return AddLabelled(block, statement, OutlineKind.Property, TypeLabel(statement, typeEnd), source.Span(first));
        }

        return Expression(statement, 0, statement.Count, block);
    }

    private OutlineSymbol? ComponentItem(List<Token> statement, Block block)
    {
        if (statement[0].Kind == TokenKind.Identifier && statement.Count > 1 && statement[1].IsSymbol("="))
        {
            Semantic(source.Span(statement[0]), SemanticKind.Property, false);
            Operator(statement[1]);
            return Expression(statement, 2, statement.Count, block);
        }

        return Expression(statement, 0, statement.Count, block);
    }

    private OutlineSymbol? GraphItem(List<Token> statement, Block block, bool opensBlock)
    {
        var first = statement[0];
        if (first.IsKeyword("runs") || first.IsKeyword("drive") || first.IsKeyword("when"))
        {
            Keyword(first);
            Expression(statement, 1, statement.Count, block);
            var kind = first.IsKeyword("runs") ? OutlineKind.Constant : first.IsKeyword("drive") ? OutlineKind.Method : OutlineKind.Event;
            return AddLabelled(block, statement, kind, Label(statement), source.Span(first));
        }

        if (first.IsKeyword("let"))
        {
            Keyword(first);
            if (statement.Count > 1 && statement[1].Kind == TokenKind.Identifier)
                DeclareGraphName(statement[1], block, false);
            if (statement.Count > 2 && statement[2].IsSymbol("="))
            {
                Operator(statement[2]);
                Expression(statement, 3, statement.Count, block);
            }

            return Add(block, statement, OutlineKind.Variable, 1);
        }

        if (first.IsKeyword("in") || first.IsKeyword("out"))
        {
            Keyword(first);
            var isInput = first.IsKeyword("in");
            if (statement.Count > 1 && statement[1].Kind == TokenKind.Identifier)
                DeclareGraphName(statement[1], block, isInput);
            var equals = IndexOf(statement, "=", 2, statement.Count);
            string? typeText = null;
            if (statement.Count > 2 && statement[2].IsSymbol(":"))
            {
                Operator(statement[2]);
                var typeStart = 3;
                if (typeStart < statement.Count && statement[typeStart].IsKeyword("impulse"))
                    Keyword(statement[typeStart]);
                else
                {
                    var typeEnd = TypeAt(statement, typeStart, equals < 0 ? statement.Count : equals);
                    typeText = TypeLabel(statement[typeStart..typeEnd]);
                }
            }

            if (equals >= 0)
            {
                Operator(statement[equals]);
                Expression(statement, equals + 1, statement.Count, block);
            }

            if (isInput && block.Module is { } module && statement.Count > 1 && statement[1].Kind == TokenKind.Identifier)
                module.Inputs.Add(new ModulePort(statement[1].Text, typeText, equals >= 0));
            return Add(block, statement, OutlineKind.Field, 1);
        }

        if (opensBlock && first.IsKeyword("if"))
            return StepItem(statement, block, opensBlock);
        return Expression(statement, 0, statement.Count, block);
    }

    private OutlineSymbol? StepItem(List<Token> statement, Block block, bool opensBlock)
    {
        var first = statement[0];
        if (first.IsKeyword("if") || first.IsKeyword("else"))
        {
            Keyword(first);
            var start = 1;
            if (first.IsKeyword("else") && statement.Count > 1 && statement[1].IsKeyword("if"))
            {
                Keyword(statement[1]);
                start = 2;
            }

            Expression(statement, start, statement.Count, block);
            return AddLabelled(block, statement, OutlineKind.Operator, Label(statement), source.Span(first));
        }

        if (first.IsKeyword("fire") || first.IsKeyword("emit"))
        {
            Keyword(first);
            if (statement.Count > 1 && statement[1].Kind == TokenKind.Identifier)
                PendingBare(statement[1], block);
            Via(statement, 2);
            return AddLabelled(block, statement, OutlineKind.Method, Label(statement), source.Span(first));
        }

        // An output block of the node step it is in: `Next { ... }`.
        if (opensBlock && statement.Count == 1 && first.Kind == TokenKind.Identifier)
        {
            Semantic(source.Span(first), SemanticKind.Property, false);
            return AddLabelled(block, statement, OutlineKind.Key, first.Text, source.Span(first));
        }

        var write = IndexOf(statement, ":=", 0, statement.Count);
        if (write >= 0)
        {
            Expression(statement, 0, statement.Count, block);
            return AddLabelled(block, statement, OutlineKind.Method, Label(statement), source.Span(first));
        }

        var asAt = AsIndex(statement);
        var viaAt = IndexOfKeyword(statement, "via");
        var callEnd = new[] { asAt, viaAt, statement.Count }.Where(at => at >= 0).Min();
        Expression(statement, 0, callEnd, block);
        Via(statement, callEnd);
        if (asAt >= 0)
        {
            Keyword(statement[asAt]);
            if (asAt + 1 < statement.Count && statement[asAt + 1].Kind == TokenKind.Identifier)
                DeclareGraphName(statement[asAt + 1], block, false);
        }

        return AddLabelled(block, statement, OutlineKind.Method, Label(statement), source.Span(first));
    }

    private void Via(List<Token> statement, int at)
    {
        if (at < statement.Count && statement[at].IsKeyword("via"))
        {
            Keyword(statement[at]);
            if (at + 1 < statement.Count && statement[at + 1].Kind == TokenKind.Identifier)
                Semantic(source.Span(statement[at + 1]), SemanticKind.Property, false);
        }
    }

    private void NameToken(List<Token> statement, int at, SemanticKind kind)
    {
        if (at < statement.Count && statement[at].Kind is TokenKind.Identifier or TokenKind.String or TokenKind.Path)
            Semantic(source.Span(statement[at]), statement[at].Kind == TokenKind.String ? SemanticKind.String : kind, true);
    }

    private void Keyword(Token token) => Semantic(source.Span(token), SemanticKind.Keyword, false);

    private void Operator(Token token) => Semantic(source.Span(token), SemanticKind.Operator, false);

    private int Semantic(SourceSpan span, SemanticKind kind, bool declaration)
    {
        semantics.Add(new SemanticToken(span, kind, declaration));
        return semantics.Count - 1;
    }

    private OutlineSymbol Add(Block block, List<Token> statement, OutlineKind kind, int nameAt)
    {
        var nameToken = nameAt < statement.Count ? statement[nameAt] : statement[0];
        var asAt = AsIndex(statement);
        var detail = asAt >= 0 && asAt + 1 < statement.Count ? "as " + statement[asAt + 1].Text : null;
        var name = nameToken.Kind is TokenKind.Identifier or TokenKind.String or TokenKind.Path ? nameToken.Text : Label(statement);
        var symbol = new OutlineSymbol(name, detail, kind, statement[0].Position, source.Span(nameToken));
        symbol.End = End(statement);
        block.Children.Add(symbol);
        return symbol;
    }

    private OutlineSymbol AddLabelled(Block block, List<Token> statement, OutlineKind kind, string label, SourceSpan selection)
    {
        var asAt = AsIndex(statement);
        var detail = asAt >= 0 && asAt + 1 < statement.Count ? "as " + statement[asAt + 1].Text : null;
        var symbol = new OutlineSymbol(label, detail, kind, statement[0].Position, selection) { End = End(statement) };
        block.Children.Add(symbol);
        return symbol;
    }

    private SourcePosition End(List<Token> statement)
    {
        var span = source.Span(statement[^1]);
        return new SourcePosition(span.Line, span.EndColumn);
    }

    private string Label(List<Token> statement)
    {
        var start = source.Offset(statement[0].Position.Line, statement[0].Position.Column);
        var last = source.Span(statement[^1]);
        var end = source.Offset(last.Line, last.EndColumn);
        var flat = string.Join(' ', source.Text[start..end].Split((char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        return flat.Length > OutlineLabelLimit ? flat[..(OutlineLabelLimit - 3)] + "..." : flat;
    }

    private static string TypeLabel(List<Token> statement, int end) => TypeLabel(statement[..Math.Min(end, statement.Count)]);

    private static string TypeLabel(List<Token> typeTokens)
    {
        var text = new System.Text.StringBuilder();
        foreach (var token in typeTokens)
            text.Append(token.IsSymbol(",") ? ", " : token.Text);
        return text.ToString();
    }

    private static int AsIndex(List<Token> statement) => IndexOfKeyword(statement, "as");

    private static int IndexOfKeyword(List<Token> statement, string keyword) =>
        TopLevelIndex(statement, token => token.IsKeyword(keyword), 0, statement.Count);

    private static int IndexOf(List<Token> statement, string symbol, int start, int end) =>
        TopLevelIndex(statement, token => token.IsSymbol(symbol), start, end);

    private static int TopLevelIndex(List<Token> statement, Func<Token, bool> matches, int start, int end)
    {
        var depth = 0;
        for (var index = start; index < Math.Min(end, statement.Count); index++)
        {
            var token = statement[index];
            if (token.IsSymbol("(") || token.IsSymbol("["))
                depth++;
            else if (token.IsSymbol(")") || token.IsSymbol("]"))
                depth--;
            else if (depth == 0 && matches(token))
                return index;
        }

        return -1;
    }
}
