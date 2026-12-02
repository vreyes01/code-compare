using CodeCompare.Core.Diff;

namespace CodeCompare.Core.Text;

public enum RowKind : byte
{
    /// <summary>Same text on both sides.</summary>
    Equal = 0,

    /// <summary>One side has a blank / ignored line that has no counterpart (not a difference).</summary>
    Ignored = 1,

    /// <summary>Line exists on both sides but differs.</summary>
    Modified = 2,

    /// <summary>Line only exists on the left side.</summary>
    Removed = 3,

    /// <summary>Line only exists on the right side.</summary>
    Added = 4,
}

/// <summary>What kind of text changed: code or comments (each has its own color in the viewer).</summary>
public enum ChangeCategory : byte
{
    None = 0,
    Code = 1,
    Comment = 2,

    /// <summary>The line changed in both its code and its comment.</summary>
    Mixed = 3,
}

/// <summary>One visual row of the side-by-side view. <see cref="Left"/>/<see cref="Right"/> are 0-based line indexes or -1.</summary>
public struct DiffRow
{
    public int Left;
    public int Right;
    public RowKind Kind;
    public ChangeCategory Category;

    /// <summary>Index into <see cref="TextDiffResult.Blocks"/> or -1 for unchanged rows.</summary>
    public int Block;

    public readonly bool IsChange => Kind >= RowKind.Modified;
}

/// <summary>A run of consecutive changed rows ("hunk").</summary>
public sealed class ChangeBlock
{
    public int FirstRow { get; init; }
    public int RowCount { get; init; }
    public int LeftStart { get; init; }
    public int LeftCount { get; init; }
    public int RightStart { get; init; }
    public int RightCount { get; init; }
    public ChangeCategory Category { get; init; }
}

public readonly record struct InlineSpan(int Start, int Length, SegmentKind Kind);

public sealed class InlineDiff
{
    public static readonly InlineDiff None = new(Array.Empty<InlineSpan>(), Array.Empty<InlineSpan>());

    public InlineDiff(InlineSpan[] left, InlineSpan[] right)
    {
        Left = left;
        Right = right;
    }

    public InlineSpan[] Left { get; }
    public InlineSpan[] Right { get; }
}

public sealed class DiffStats
{
    public int Blocks { get; set; }
    public int CodeBlocks { get; set; }
    public int CommentBlocks { get; set; }
    public int MixedBlocks { get; set; }
    public int LinesAdded { get; set; }
    public int LinesRemoved { get; set; }
    public int LinesModified { get; set; }
    public int CodeLines { get; set; }
    public int CommentLines { get; set; }
    public bool Approximated { get; set; }

    public int ChangedLines => LinesAdded + LinesRemoved + LinesModified;
}

/// <summary>Result of comparing two text documents.</summary>
public sealed class TextDiffResult
{
    private readonly LineScanner _inlineScannerLeft;
    private readonly LineScanner _inlineScannerRight;
    private readonly Dictionary<int, InlineDiff> _inlineCache = new();

    internal TextDiffResult(
        string[] left, string[] right, int[] leftStates, int[] rightStates,
        DiffRow[] rows, List<ChangeBlock> blocks, DiffStats stats,
        LanguageDefinition? language, TextCompareOptions options)
    {
        LeftLines = left;
        RightLines = right;
        LeftStates = leftStates;
        RightStates = rightStates;
        Rows = rows;
        Blocks = blocks;
        Stats = stats;
        Language = language;
        Options = options;
        _inlineScannerLeft = new LineScanner(language);
        _inlineScannerRight = new LineScanner(language);
    }

    public string[] LeftLines { get; }
    public string[] RightLines { get; }

    /// <summary>Scanner state at the beginning of every line (used to re-scan a single visible line).</summary>
    public int[] LeftStates { get; }
    public int[] RightStates { get; }

    public DiffRow[] Rows { get; }
    public List<ChangeBlock> Blocks { get; }
    public DiffStats Stats { get; }
    public LanguageDefinition? Language { get; }
    public TextCompareOptions Options { get; }

    public bool IsIdentical => Blocks.Count == 0;

    /// <summary>Finds the block that contains (or follows) a row, or -1.</summary>
    public int FindBlockAtOrAfter(int row)
    {
        int lo = 0, hi = Blocks.Count - 1, result = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            var b = Blocks[mid];
            if (b.FirstRow + b.RowCount > row)
            {
                result = mid;
                hi = mid - 1;
            }
            else
            {
                lo = mid + 1;
            }
        }

        return result;
    }

    /// <summary>Finds the last block that starts before a row, or -1.</summary>
    public int FindBlockBefore(int row)
    {
        int lo = 0, hi = Blocks.Count - 1, result = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (Blocks[mid].FirstRow < row)
            {
                result = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return result;
    }

    /// <summary>Token level differences of a modified row (computed lazily and cached; call from one thread only).</summary>
    public InlineDiff GetInline(int rowIndex)
    {
        if (!Options.InlineDiff) return InlineDiff.None;
        if (_inlineCache.TryGetValue(rowIndex, out var cached)) return cached;

        var row = Rows[rowIndex];
        InlineDiff result = InlineDiff.None;
        if (row.Kind == RowKind.Modified)
        {
            result = InlineDiffer.Compute(
                LeftLines[row.Left], LeftStates[row.Left], _inlineScannerLeft,
                RightLines[row.Right], RightStates[row.Right], _inlineScannerRight,
                Options);
        }

        if (_inlineCache.Count > 4096) _inlineCache.Clear();
        _inlineCache[rowIndex] = result;
        return result;
    }
}
