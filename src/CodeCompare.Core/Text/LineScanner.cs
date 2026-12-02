using System.Buffers;

namespace CodeCompare.Core.Text;

public enum SegmentKind : byte
{
    Code = 0,
    Comment = 1,
    String = 2,
}

public readonly record struct Segment(int Start, int Length, SegmentKind Kind)
{
    public int End => Start + Length;
}

/// <summary>
/// A small, language-aware lexer that splits lines into code, string and comment segments.
/// It is stateful across lines (block comments and multi-line strings) but the state is exposed as a
/// plain <see cref="int"/> so callers can store it per line and re-scan any single line later without
/// walking the whole document (used by the diff viewer, which only scans the visible rows).
/// </summary>
public sealed class LineScanner
{
    public const int NormalState = 0;

    private const int ModeShift = 30;
    private const int IndexShift = 20;
    private const int IndexMask = 0x3FF;
    private const int DepthMask = 0xFFFFF;
    private const int ModeBlock = 1;
    private const int ModeString = 2;

    private readonly LanguageDefinition? _lang;
    private readonly BlockComment[] _blocks;
    private readonly StringDelimiter[] _strings;
    private readonly string[] _lineComments;
    private readonly string[] _lineStartComments;
    private readonly SearchValues<char>? _special;
    private readonly bool _nested;

    /// <summary>Segments produced by the last call to <see cref="Scan"/>. The list is reused between calls.</summary>
    public List<Segment> Segments { get; } = new(8);

    public LineScanner(LanguageDefinition? language)
    {
        _lang = language;
        if (language is null || !language.HasComments && language.Strings.Length == 0)
        {
            _blocks = Array.Empty<BlockComment>();
            _strings = Array.Empty<StringDelimiter>();
            _lineComments = Array.Empty<string>();
            _lineStartComments = Array.Empty<string>();
            return;
        }

        _blocks = language.BlockComments.OrderByDescending(b => b.Open.Length).ToArray();
        _strings = language.Strings.OrderByDescending(s => s.Open.Length).ToArray();
        _lineComments = language.LineComments.OrderByDescending(s => s.Length).ToArray();
        _lineStartComments = language.LineStartComments;
        _nested = language.NestedBlockComments;

        var first = new HashSet<char>();
        foreach (var b in _blocks) first.Add(b.Open[0]);
        foreach (var s in _strings) first.Add(s.Open[0]);
        foreach (var l in _lineComments) first.Add(l[0]);
        _special = first.Count > 0 ? SearchValues.Create(first.ToArray()) : null;
    }

    public LanguageDefinition? Language => _lang;

    /// <summary>True when the language has anything worth scanning for.</summary>
    public bool IsActive => _special is not null || _lineStartComments.Length > 0;

    /// <summary>
    /// Scans one line starting from <paramref name="state"/> and fills <see cref="Segments"/>.
    /// Returns the state at the end of the line.
    /// </summary>
    public int Scan(string line, int state)
    {
        var segs = Segments;
        segs.Clear();
        int len = line.Length;
        if (len == 0) return state;

        if (!IsActive)
        {
            segs.Add(new Segment(0, len, SegmentKind.Code));
            return NormalState;
        }

        int pos = 0;
        int mode = (int)((uint)state >> ModeShift);
        int index = (state >> IndexShift) & IndexMask;
        int depth = state & DepthMask;
        int segStart = 0;

        if (mode == 0 && _lineStartComments.Length > 0)
        {
            int ws = 0;
            while (ws < len && (line[ws] == ' ' || line[ws] == '\t')) ws++;
            foreach (var token in _lineStartComments)
            {
                if (len - ws >= token.Length &&
                    string.Compare(line, ws, token, 0, token.Length, _lang!.CaseInsensitiveKeywords ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) == 0)
                {
                    Emit(0, ws, SegmentKind.Code);
                    Emit(ws, len, SegmentKind.Comment);
                    return NormalState;
                }
                // "REM" alone on a line
                if (len - ws == token.TrimEnd().Length && string.Compare(line, ws, token, 0, len - ws, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    Emit(0, ws, SegmentKind.Code);
                    Emit(ws, len, SegmentKind.Comment);
                    return NormalState;
                }
            }
        }

        while (pos < len)
        {
            if (mode == ModeBlock)
            {
                var block = _blocks[index];
                bool closed = false;
                while (pos < len)
                {
                    if (_nested && StartsWith(line, pos, block.Open))
                    {
                        depth++;
                        pos += block.Open.Length;
                    }
                    else if (StartsWith(line, pos, block.Close))
                    {
                        pos += block.Close.Length;
                        depth--;
                        if (depth <= 0)
                        {
                            closed = true;
                            break;
                        }
                    }
                    else
                    {
                        pos++;
                    }
                }

                if (closed)
                {
                    Emit(segStart, pos, SegmentKind.Comment);
                    segStart = pos;
                    mode = 0;
                    depth = 0;
                }
            }
            else if (mode == ModeString)
            {
                var delim = _strings[index];
                bool closed = false;
                while (pos < len)
                {
                    char c = line[pos];
                    if (delim.Escape != '\0' && c == delim.Escape)
                    {
                        pos += 2;
                        continue;
                    }

                    if (StartsWith(line, pos, delim.Close))
                    {
                        if (delim.DoubledCloseEscapes && StartsWith(line, pos + delim.Close.Length, delim.Close))
                        {
                            pos += delim.Close.Length * 2;
                            continue;
                        }

                        pos += delim.Close.Length;
                        closed = true;
                        break;
                    }

                    pos++;
                }

                if (pos > len) pos = len;
                if (closed)
                {
                    Emit(segStart, pos, SegmentKind.String);
                    segStart = pos;
                    mode = 0;
                }
            }
            else
            {
                int jump = _special is null ? -1 : line.AsSpan(pos).IndexOfAny(_special);
                if (jump < 0)
                {
                    pos = len;
                    break;
                }

                pos += jump;

                // Block comment?
                int bi = -1;
                for (int i = 0; i < _blocks.Length; i++)
                {
                    if (StartsWith(line, pos, _blocks[i].Open)) { bi = i; break; }
                }

                if (bi >= 0)
                {
                    Emit(segStart, pos, SegmentKind.Code);
                    segStart = pos;
                    pos += _blocks[bi].Open.Length;
                    mode = ModeBlock;
                    index = bi;
                    depth = 1;
                    continue;
                }

                // Line comment?
                bool lineComment = false;
                for (int i = 0; i < _lineComments.Length; i++)
                {
                    if (StartsWith(line, pos, _lineComments[i])) { lineComment = true; break; }
                }

                if (lineComment)
                {
                    Emit(segStart, pos, SegmentKind.Code);
                    Emit(pos, len, SegmentKind.Comment);
                    return NormalState;
                }

                // String literal?
                int si = -1;
                for (int i = 0; i < _strings.Length; i++)
                {
                    if (StartsWith(line, pos, _strings[i].Open)) { si = i; break; }
                }

                if (si >= 0)
                {
                    Emit(segStart, pos, SegmentKind.Code);
                    segStart = pos;
                    pos += _strings[si].Open.Length;
                    mode = ModeString;
                    index = si;
                    continue;
                }

                pos++;
            }
        }

        // End of line: flush the open segment.
        if (mode == ModeBlock)
        {
            Emit(segStart, len, SegmentKind.Comment);
            return (ModeBlock << ModeShift) | (index << IndexShift) | Math.Min(depth, DepthMask);
        }

        if (mode == ModeString)
        {
            Emit(segStart, len, SegmentKind.String);
            if (_strings[index].Multiline)
                return (ModeString << ModeShift) | (index << IndexShift);
            return NormalState; // unterminated single-line string ends with the line
        }

        Emit(segStart, len, SegmentKind.Code);
        return NormalState;
    }

    private void Emit(int start, int end, SegmentKind kind)
    {
        if (end <= start) return;
        var segs = Segments;
        if (segs.Count > 0)
        {
            var last = segs[^1];
            if (last.Kind == kind && last.End == start)
            {
                segs[^1] = new Segment(last.Start, last.Length + (end - start), kind);
                return;
            }
        }

        segs.Add(new Segment(start, end - start, kind));
    }

    private static bool StartsWith(string line, int pos, string token)
    {
        if (pos < 0 || pos + token.Length > line.Length) return false;
        if (line[pos] != token[0]) return false;
        return line.AsSpan(pos, token.Length).SequenceEqual(token);
    }
}
