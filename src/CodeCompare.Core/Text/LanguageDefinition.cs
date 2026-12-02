namespace CodeCompare.Core.Text;

/// <summary>A string literal delimiter (e.g. <c>"</c>, <c>'''</c>, <c>@"</c>).</summary>
/// <param name="Open">Opening token.</param>
/// <param name="Close">Closing token.</param>
/// <param name="Escape">Escape character or '\0' when there is none.</param>
/// <param name="Multiline">True when the literal may span several lines.</param>
/// <param name="DoubledCloseEscapes">True when a doubled closing token is an escaped quote (SQL, verbatim strings).</param>
public sealed record StringDelimiter(string Open, string Close, char Escape = '\\', bool Multiline = false, bool DoubledCloseEscapes = false);

/// <summary>A block comment delimiter pair.</summary>
public sealed record BlockComment(string Open, string Close);

/// <summary>
/// Describes the lexical elements the comparer needs to tell comments from code:
/// line comments, block comments and string literals.
/// </summary>
public sealed class LanguageDefinition
{
    public LanguageDefinition(string id, string name)
    {
        Id = id;
        Name = name;
    }

    public string Id { get; }
    public string Name { get; }
    public string[] Extensions { get; init; } = Array.Empty<string>();
    public string[] FileNames { get; init; } = Array.Empty<string>();

    /// <summary>Line comment tokens that can appear anywhere in a line (e.g. "//", "#", "--").</summary>
    public string[] LineComments { get; init; } = Array.Empty<string>();

    /// <summary>Line comment tokens only valid as the first non-blank text of a line (e.g. batch "REM").</summary>
    public string[] LineStartComments { get; init; } = Array.Empty<string>();

    public BlockComment[] BlockComments { get; init; } = Array.Empty<BlockComment>();
    public bool NestedBlockComments { get; init; }
    public StringDelimiter[] Strings { get; init; } = Array.Empty<StringDelimiter>();
    public bool CaseInsensitiveKeywords { get; init; }

    public bool HasComments => LineComments.Length > 0 || LineStartComments.Length > 0 || BlockComments.Length > 0;

    public override string ToString() => Name;
}
