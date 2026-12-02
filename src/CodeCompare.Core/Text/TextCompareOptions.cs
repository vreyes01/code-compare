namespace CodeCompare.Core.Text;

public enum WhitespaceMode
{
    /// <summary>Whitespace differences are reported.</summary>
    Significant = 0,

    /// <summary>Ignore leading and trailing whitespace.</summary>
    TrimEnds = 1,

    /// <summary>Ignore changes in the amount of whitespace (runs collapse to one space).</summary>
    IgnoreAmount = 2,

    /// <summary>Ignore all whitespace.</summary>
    IgnoreAll = 3,
}

public enum CompareScope
{
    /// <summary>Compare code and comments (both are highlighted with their own colors).</summary>
    All = 0,

    /// <summary>Compare only code; comments are ignored.</summary>
    CodeOnly = 1,

    /// <summary>Compare only comments; code is ignored.</summary>
    CommentsOnly = 2,
}

/// <summary>Options that control how two texts are compared.</summary>
public sealed class TextCompareOptions
{
    public WhitespaceMode Whitespace { get; set; } = WhitespaceMode.Significant;
    public bool IgnoreCase { get; set; }
    public bool IgnoreBlankLines { get; set; }
    public CompareScope Scope { get; set; } = CompareScope.All;

    /// <summary>Highlight the exact changed tokens inside modified lines.</summary>
    public bool InlineDiff { get; set; } = true;

    /// <summary>Upper bound for the Myers algorithm cost; larger values are slower but more precise on very different files.</summary>
    public int MaxDiffCost { get; set; } = 6000;

    /// <summary>Text files larger than this are not loaded in the file viewer.</summary>
    public long MaxFileSizeBytes { get; set; } = 150L * 1024 * 1024;

    /// <summary>Forces a language for both files (null = detect from the file name).</summary>
    public string? LanguageId { get; set; }

    public TextCompareOptions Clone() => (TextCompareOptions)MemberwiseClone();

    /// <summary>Lines whose key is blank are skipped by the diff.</summary>
    public bool SkipBlankKeys => IgnoreBlankLines || Scope != CompareScope.All;
}
