using System.Globalization;
using System.Text;
using Resonite.Code.Syntax;

namespace Resonite.Code.Scripting;

internal sealed class RcodeWriter
{
    private readonly StringBuilder _text = new();
    private readonly List<ScriptPosition> _lineSources = [];
    private readonly List<OperatorUse> _marked = [];
    private readonly List<OperatorUse> _operators = [];
    private int _depth;

    public IReadOnlyList<ScriptPosition> LineSources => _lineSources;

    public IReadOnlyList<OperatorUse> Operators => _operators;

    public string Text => _text.ToString();

    // Line strips the mark and records where the operator landed.
    public string Mark(OperatorUse use)
    {
        _marked.Add(use);
        return $"{MarkEdge}{_marked.Count - 1}{MarkEdge}";
    }

    // A string literal escapes control characters, so none of them is written text.
    private const char MarkEdge = '\u0001';

    public void Line(string line, ScriptPosition source)
    {
        var pieces = line.Split(MarkEdge);
        var plain = new StringBuilder(pieces[0]);
        for (var index = 1; index + 1 < pieces.Length; index += 2)
        {
            var use = _marked[int.Parse(pieces[index], CultureInfo.InvariantCulture)];
            _operators.Add(use with { Written = new SourcePosition(_lineSources.Count + 1, _depth * 2 + plain.Length + 1) });
            plain.Append(pieces[index + 1]);
        }

        Append(plain.ToString(), source);
    }

    private void Append(string line, ScriptPosition source)
    {
        _text.Append(' ', _depth * 2).Append(line).Append('\n');
        _lineSources.Add(source);
    }

    public void Comments(IReadOnlyList<string> comments, ScriptPosition source)
    {
        foreach (var comment in comments)
            Append(comment.Length == 0 ? "//" : "// " + comment.TrimStart().Replace(MarkEdge.ToString(), "", StringComparison.Ordinal), source);
    }

    public void BlankLine(ScriptPosition source)
    {
        if (_text.Length > 0 && !_text.ToString().EndsWith("{\n", StringComparison.Ordinal) && !_text.ToString().EndsWith("\n\n", StringComparison.Ordinal))
        {
            _text.Append('\n');
            _lineSources.Add(source);
        }
    }

    public void Open(string line, ScriptPosition source)
    {
        Line(line + " {", source);
        _depth++;
    }

    // `} else {` stays on one line, or Resonite Code reads the else as a statement of its own.
    public void Reopen(string line, ScriptPosition source)
    {
        _depth--;
        Open(line, source);
    }

    public void Close(ScriptPosition source)
    {
        _depth--;
        Line("}", source);
    }
}
