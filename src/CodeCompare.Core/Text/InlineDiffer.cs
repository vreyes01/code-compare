using CodeCompare.Core.Diff;

namespace CodeCompare.Core.Text;

/// <summary>Token level diff of two lines. Spans keep the kind (code / comment / string) of the changed text.</summary>
internal static class InlineDiffer
{
    private readonly record struct Token(int Start, int Length, SegmentKind Kind, bool IsWhitespace);

    public static InlineDiff Compute(
        string left, int leftState, LineScanner leftScanner,
        string right, int rightState, LineScanner rightScanner,
        TextCompareOptions options)
    {
        if (left.Length > 4000 || right.Length > 4000) return InlineDiff.None;

        var lt = Tokenize(left, leftState, leftScanner, options);
        var rt = Tokenize(right, rightState, rightScanner, options);
        if (lt.Count == 0 && rt.Count == 0) return InlineDiff.None;

        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        int[] la = ToIds(left, lt, ids, options);
        int[] rb = ToIds(right, rt, ids, options);

        var diff = MyersDiff.Compute(la, rb, 2000);
        var ls = new List<InlineSpan>();
        var rs = new List<InlineSpan>();

        foreach (var b in diff.Blocks)
        {
            for (int i = b.StartA; i < b.StartA + b.DeletedA; i++) AddSpan(ls, lt[i]);
            for (int j = b.StartB; j < b.StartB + b.InsertedB; j++) AddSpan(rs, rt[j]);
        }

        return new InlineDiff(ls.ToArray(), rs.ToArray());
    }

    private static void AddSpan(List<InlineSpan> spans, Token t)
    {
        if (spans.Count > 0)
        {
            var last = spans[^1];
            // Merge touching tokens of the same kind into one highlighted span.
            if (last.Kind == t.Kind && t.Start == last.Start + last.Length)
            {
                spans[^1] = new InlineSpan(last.Start, last.Length + t.Length, t.Kind);
                return;
            }
        }

        spans.Add(new InlineSpan(t.Start, t.Length, t.Kind));
    }

    private static int[] ToIds(string line, List<Token> tokens, Dictionary<string, int> ids, TextCompareOptions options)
    {
        var result = new int[tokens.Count];
        for (int i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            string text = line.Substring(t.Start, t.Length);
            if (options.IgnoreCase) text = text.ToUpperInvariant();
            // The kind is part of the identity: the same word inside a comment and in code are different tokens.
            string key = (t.Kind == SegmentKind.Comment ? "c:" : "k:") + text;
            if (!ids.TryGetValue(key, out int id))
            {
                id = ids.Count;
                ids[key] = id;
            }

            result[i] = id;
        }

        return result;
    }

    private static List<Token> Tokenize(string line, int state, LineScanner scanner, TextCompareOptions options)
    {
        var tokens = new List<Token>();
        if (line.Length == 0) return tokens;

        var segments = new List<Segment>();
        if (scanner.IsActive)
        {
            scanner.Scan(line, state);
            segments.AddRange(scanner.Segments);
        }
        else
        {
            segments.Add(new Segment(0, line.Length, SegmentKind.Code));
        }

        bool skipWhitespace = options.Whitespace != WhitespaceMode.Significant;

        foreach (var seg in segments)
        {
            if (options.Scope == CompareScope.CodeOnly && seg.Kind == SegmentKind.Comment) continue;
            if (options.Scope == CompareScope.CommentsOnly && seg.Kind != SegmentKind.Comment) continue;

            int i = seg.Start;
            int end = seg.End;
            while (i < end)
            {
                char c = line[i];
                int start = i;
                if (char.IsWhiteSpace(c))
                {
                    while (i < end && char.IsWhiteSpace(line[i])) i++;
                    if (!skipWhitespace) tokens.Add(new Token(start, i - start, seg.Kind, true));
                }
                else if (char.IsLetterOrDigit(c) || c == '_')
                {
                    while (i < end && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
                    tokens.Add(new Token(start, i - start, seg.Kind, false));
                }
                else
                {
                    i++;
                    tokens.Add(new Token(start, 1, seg.Kind, false));
                }
            }
        }

        return tokens;
    }
}
