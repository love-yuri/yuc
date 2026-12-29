using Yuc.Ir;

namespace Yuc.Parsing;

/// <summary>把字符偏移换算成从 1 开始的行列号。</summary>
public sealed class SourceMap {
    private readonly int[] _lineStarts;

    public SourceMap(string file, string text)
    {
        File = file;
        Text = text;
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++) {
            if (text[i] == '\n') {
                starts.Add(i + 1);
            }
        }

        _lineStarts = starts.ToArray();
    }

    public string File { get; }
    public string Text { get; }

    public SourceLoc Loc(int startOffset, int? endOffset = null)
    {
        int end = endOffset ?? startOffset;
        var start = Position(startOffset);
        var finish = Position(end);
        return new SourceLoc {
            File = File,
            Line = start.Line,
            Column = start.Column,
            EndLine = finish.Line,
            EndColumn = finish.Column,
            Offset = Clamp(startOffset)
        };
    }

    public (int Line, int Column) LineColumn(int offset)
    {
        var pos = Position(offset);
        return pos;
    }

    private int Clamp(int offset)
    {
        return Math.Max(0, Math.Min(offset, Text.Length));
    }

    private (int Line, int Column) Position(int offset)
    {
        int clamped = Clamp(offset);
        var lo = 0;
        int hi = _lineStarts.Length - 1;
        while (lo < hi) {
            int mid = (lo + hi + 1) >> 1;
            if (_lineStarts[mid] <= clamped) {
                lo = mid;
            } else {
                hi = mid - 1;
            }
        }

        return (lo + 1, clamped - _lineStarts[lo] + 1);
    }
}

/// <summary>统一收集、去重诊断。</summary>
public sealed class DiagnosticBag {
    public DiagnosticBag(List<Diagnostic>? existing = null)
    {
        Items = existing ?? new List<Diagnostic>();
    }

    public List<Diagnostic> Items { get; }

    public bool HasErrors => Items.Any(d => d.Severity == "error");

    public void Add(Diagnostic diagnostic)
    {
        Items.Add(diagnostic);
    }

    public void Add(
        SourceLoc loc,
        string message,
        string? suggestion = null,
        string code = "VUE_ERROR",
        string severity = "error"
    )
    {
        Items.Add(new Diagnostic {
            File = loc.File,
            Line = loc.Line,
            Column = loc.Column,
            EndLine = loc.EndLine,
            EndColumn = loc.EndColumn,
            Severity = severity,
            Code = code,
            Message = message,
            Suggestion = suggestion
        });
    }

    public void AddRange(IEnumerable<Diagnostic> diagnostics)
    {
        Items.AddRange(diagnostics);
    }
}
