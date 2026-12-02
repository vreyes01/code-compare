using System.Text;

namespace CodeCompare.Core.Text;

/// <summary>
/// Turns raw source lines into comparison keys according to <see cref="TextCompareOptions"/>:
/// strips comments (or code), normalizes whitespace and case. The builder is stateful because
/// block comments and multi-line strings span lines; use one instance per document and thread.
/// </summary>
public sealed class LineKeyBuilder
{
    private readonly LineScanner _scanner;
    private readonly TextCompareOptions _options;
    private readonly StringBuilder _sb = new();
    private readonly bool _passThrough;

    public LineKeyBuilder(LanguageDefinition? language, TextCompareOptions options)
    {
        _scanner = new LineScanner(language);
        _options = options;
        State = LineScanner.NormalState;
        _passThrough = options.Scope == CompareScope.All
                       && options.Whitespace == WhitespaceMode.Significant
                       && !options.IgnoreCase;
    }

    /// <summary>Scanner state at the start of the next line to be built.</summary>
    public int State { get; private set; }

    /// <summary>
    /// Builds the key of the next line. Returns null when the line must be skipped by the diff
    /// (blank after normalization and blank lines are being ignored).
    /// </summary>
    public string? Next(string line)
    {
        int endState = _scanner.IsActive ? _scanner.Scan(line, State) : LineScanner.NormalState;
        string key;

        if (_passThrough)
        {
            key = line;
        }
        else
        {
            string text = _options.Scope switch
            {
                CompareScope.CodeOnly => Extract(line, includeComments: false),
                CompareScope.CommentsOnly => Extract(line, includeComments: true),
                _ => line,
            };

            key = NormalizeText(text, _options);
        }

        State = endState;

        if (_options.SkipBlankKeys && IsBlank(key)) return null;
        return key;
    }

    private string Extract(string line, bool includeComments)
    {
        if (!_scanner.IsActive)
            return includeComments ? string.Empty : line;

        var segs = _scanner.Segments;
        if (segs.Count == 0) return string.Empty;

        _sb.Clear();
        bool removedSomething = false;
        foreach (var s in segs)
        {
            bool isComment = s.Kind == SegmentKind.Comment;
            if (isComment == includeComments)
                _sb.Append(line, s.Start, s.Length);
            else
                removedSomething = true;
        }

        if (!removedSomething) return line;
        return includeComments ? _sb.ToString() : _sb.ToString().TrimEnd();
    }

    private static bool IsBlank(string s)
    {
        foreach (char c in s)
        {
            if (!char.IsWhiteSpace(c)) return false;
        }

        return true;
    }

    /// <summary>Applies whitespace and case normalization.</summary>
    public static string NormalizeText(string text, TextCompareOptions options)
    {
        string result = text;
        switch (options.Whitespace)
        {
            case WhitespaceMode.TrimEnds:
                result = text.Trim();
                break;
            case WhitespaceMode.IgnoreAmount:
                result = CollapseWhitespace(text);
                break;
            case WhitespaceMode.IgnoreAll:
                result = RemoveWhitespace(text);
                break;
        }

        return options.IgnoreCase ? result.ToUpperInvariant() : result;
    }

    private static string CollapseWhitespace(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool pendingSpace = false;
        foreach (char c in s)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = sb.Length > 0;
            }
            else
            {
                if (pendingSpace) sb.Append(' ');
                pendingSpace = false;
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    private static string RemoveWhitespace(string s)
    {
        int i = 0;
        while (i < s.Length && !char.IsWhiteSpace(s[i])) i++;
        if (i == s.Length) return s;

        var sb = new StringBuilder(s.Length);
        sb.Append(s, 0, i);
        for (; i < s.Length; i++)
        {
            if (!char.IsWhiteSpace(s[i])) sb.Append(s[i]);
        }

        return sb.ToString();
    }
}
