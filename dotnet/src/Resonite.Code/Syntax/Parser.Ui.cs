namespace Resonite.Code.Syntax;

public sealed partial class Parser
{
    private static readonly string[] PressVerbs = ["toggle", "set", "cycle", "edit", "impulse"];

    private bool AtUiBlock() => Current.Kind == TokenKind.Identifier && Current.Text == "ui" && PeekToken(1).Kind is TokenKind.String or TokenKind.Identifier;

    private UiDeclaration ParseUi()
    {
        var start = Advance();
        var name = ParseName();
        string? preset = null;
        if (Current.Kind == TokenKind.Identifier && Current.Text == "preset")
        {
            Advance();
            var presetToken = Expect(TokenKind.Identifier);
            if (presetToken.Text is not ("radiant" or "none"))
                throw Error(presetToken, "a preset is radiant or none");
            preset = presetToken.Text;
        }

        ExpectSymbol("{");
        var styles = new List<UiStyleSheet>();
        var roots = new List<UiElement>();
        SkipLineEnds();
        while (!Current.IsSymbol("}"))
        {
            if (Current.Kind == TokenKind.Identifier && Current.Text == "styles" && PeekToken(1).IsSymbol("{"))
                ParseStyleSheets(styles);
            else
                roots.Add(ParseUiElement());
            EndStatement();
        }

        ExpectSymbol("}");
        return new UiDeclaration(name, preset, styles, roots, start.Position);
    }

    private void ParseStyleSheets(List<UiStyleSheet> sheets)
    {
        Advance();
        ExpectSymbol("{");
        SkipLineEnds();
        while (!Current.IsSymbol("}"))
        {
            var name = ParseName();
            sheets.Add(new UiStyleSheet(name, ParseUiProps(), _tokens[_index - 1].Position));
            EndStatement();
        }

        ExpectSymbol("}");
    }

    private List<UiProp> ParseUiProps()
    {
        ExpectSymbol("{");
        var props = new List<UiProp>();
        SkipLineEnds();
        while (!Current.IsSymbol("}"))
        {
            props.Add(ParseUiProp());
            EndStatement();
        }

        ExpectSymbol("}");
        return props;
    }

    private UiProp ParseUiProp()
    {
        var name = Current.Kind is TokenKind.Identifier or TokenKind.Keyword ? Advance() : throw Error(Current, "expected a name");
        ExpectSymbol("=");
        SkipLineEnds();
        return new UiProp(name.Text, ParseExpressionItem(), name.Position);
    }

    private UiElement ParseUiElement()
    {
        var type = Expect(TokenKind.Identifier);
        string? id = null;
        if (Current.IsKeyword("as"))
        {
            Advance();
            id = Current.Kind is TokenKind.Identifier or TokenKind.String ? Advance().Text : throw Error(Current, "expected an id");
        }
        UiStyleRef? style = null;
        if (Current.Kind == TokenKind.Identifier && Current.Text == "style")
        {
            var styleToken = Advance();
            style = Current.IsSymbol("{")
                ? new UiStyleRef(null, ParseUiProps(), styleToken.Position)
                : new UiStyleRef(ParseName(), null, styleToken.Position);
        }

        var props = new List<UiProp>();
        var presses = new List<UiPress>();
        var children = new List<UiElement>();
        UiBind? bind = null;
        if (Current.IsSymbol("{"))
        {
            Advance();
            SkipLineEnds();
            while (!Current.IsSymbol("}"))
            {
                if (Current.Kind is TokenKind.Identifier or TokenKind.Keyword && PeekToken(1).IsSymbol("="))
                    props.Add(ParseUiProp());
                else if (Current.Kind == TokenKind.Identifier && Current.Text == "bind")
                    bind = bind is null ? ParseUiBind() : throw Error(Current, "an element has one bind");
                else if (Current.Kind == TokenKind.Identifier && Current.Text == "press")
                    presses.Add(ParseUiPress());
                else if (Current.Kind == TokenKind.Identifier && Current.Text == "ui" && PeekToken(1).Kind is TokenKind.String or TokenKind.Identifier)
                    throw Error(Current, "a ui block stands at the top of a file, not inside another ui");
                else
                    children.Add(ParseUiElement());
                EndStatement();
            }

            ExpectSymbol("}");
        }

        return new UiElement(type.Text, id, style, props, bind, presses, children, type.Position);
    }

    private UiBind ParseUiBind()
    {
        var start = Advance();
        var target = ParsePrimary();
        if (target is not (ReferenceExpression or VariableExpression))
            throw new SyntaxException(start.Position, "bind takes a field reference (@id.Member) or a dynamic variable ($Space/Name)");
        return new UiBind(target, start.Position);
    }

    private UiPress ParseUiPress()
    {
        var start = Advance();
        var verb = Current;
        if (verb.Kind is not (TokenKind.Identifier or TokenKind.Keyword) || !PressVerbs.Contains(verb.Text))
            throw Error(verb, $"expected a press verb: {string.Join(", ", PressVerbs)}");
        Advance();
        if (verb.Text == "impulse")
        {
            Expression? tag = Current.Kind == TokenKind.String ? ParsePrimary() : null;
            return new UiPress("impulse", null, tag, Current.IsSymbol("{") ? ParseBlockValue() : null, start.Position);
        }

        var targetStart = Current;
        if (ParsePrimary() is not ReferenceExpression target)
            throw Error(targetStart, "expected a field reference (@id.Member)");
        Expression? value = null;
        if (verb.Text is "set" or "cycle")
        {
            ExpectSymbol("=");
            value = ParseExpressionItem();
        }

        return new UiPress(verb.Text, target, value, verb.Text == "edit" && Current.IsSymbol("{") ? ParseBlockValue() : null, start.Position);
    }
}
