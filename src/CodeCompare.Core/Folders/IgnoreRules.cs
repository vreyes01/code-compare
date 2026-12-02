using System.Text;
using System.Text.RegularExpressions;

namespace CodeCompare.Core.Folders;

/// <summary>
/// A set of ignore patterns using .gitignore syntax (<c>*</c>, <c>?</c>, <c>**</c>, trailing <c>/</c> for
/// directories, leading <c>/</c> to anchor, <c>!</c> to negate, <c>#</c> comments).
/// </summary>
public sealed class IgnoreRules
{
    private sealed class Rule
    {
        public bool Negated;
        public bool DirectoryOnly;
        public bool MatchFullPath;
        public string? ExactName;
        public Regex? Pattern;
    }

    private readonly List<Rule> _rules = new();
    private readonly bool _ignoreCase;

    public IgnoreRules(IEnumerable<string> lines, bool ignoreCase)
    {
        _ignoreCase = ignoreCase;
        foreach (var raw in lines)
        {
            var rule = Parse(raw);
            if (rule is not null) _rules.Add(rule);
        }

        NeedsPath = _rules.Any(r => r.MatchFullPath);
    }

    public static IgnoreRules Empty { get; } = new(Array.Empty<string>(), true);

    public bool IsEmpty => _rules.Count == 0;

    /// <summary>True when at least one pattern must be matched against the relative path (not only the file name).</summary>
    public bool NeedsPath { get; }

    public static IgnoreRules FromFile(string path, bool ignoreCase)
    {
        try
        {
            return new IgnoreRules(File.ReadLines(path), ignoreCase);
        }
        catch
        {
            return Empty;
        }
    }

    /// <summary>
    /// Returns true when ignored, false when explicitly re-included by a negated pattern and null when no pattern matched.
    /// </summary>
    /// <param name="name">File or directory name.</param>
    /// <param name="relativePath">Path relative to the rules base, using '/' (may be null when <see cref="NeedsPath"/> is false).</param>
    public bool? Match(string name, string? relativePath, bool isDirectory)
    {
        bool? result = null;
        foreach (var r in _rules)
        {
            if (r.DirectoryOnly && !isDirectory) continue;

            bool hit;
            if (r.ExactName is not null)
            {
                hit = string.Equals(name, r.ExactName, _ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            }
            else
            {
                string subject = r.MatchFullPath ? (relativePath ?? name) : name;
                hit = r.Pattern!.IsMatch(subject);
            }

            if (hit) result = !r.Negated;
        }

        return result;
    }

    private Rule? Parse(string raw)
    {
        string line = raw.TrimEnd();
        if (line.Length == 0 || line[0] == '#') return null;

        var rule = new Rule();
        if (line[0] == '!')
        {
            rule.Negated = true;
            line = line[1..];
        }
        else if (line[0] == '\\' && line.Length > 1 && (line[1] == '#' || line[1] == '!'))
        {
            line = line[1..];
        }

        if (line.EndsWith('/'))
        {
            rule.DirectoryOnly = true;
            line = line.TrimEnd('/');
        }

        if (line.Length == 0) return null;

        bool anchored = line.Contains('/');
        if (line[0] == '/') line = line[1..];
        rule.MatchFullPath = anchored;

        if (!anchored && line.IndexOfAny(new[] { '*', '?', '[' }) < 0)
        {
            rule.ExactName = line;
            return rule;
        }

        var options = RegexOptions.CultureInvariant | (_ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
        try
        {
            rule.Pattern = new Regex("^" + GlobToRegex(line) + "$", options);
        }
        catch (ArgumentException)
        {
            return null;
        }

        return rule;
    }

    private static string GlobToRegex(string glob)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < glob.Length; i++)
        {
            char c = glob[i];
            switch (c)
            {
                case '*':
                    if (i + 1 < glob.Length && glob[i + 1] == '*')
                    {
                        // "**/" matches zero or more directories; "/**" everything below; "**" anything.
                        bool leadingSlash = i + 2 < glob.Length && glob[i + 2] == '/';
                        if (leadingSlash)
                        {
                            sb.Append("(?:.*/)?");
                            i += 2;
                        }
                        else
                        {
                            sb.Append(".*");
                            i += 1;
                        }
                    }
                    else
                    {
                        sb.Append("[^/]*");
                    }

                    break;
                case '?':
                    sb.Append("[^/]");
                    break;
                case '[':
                    int close = glob.IndexOf(']', i + 1);
                    if (close < 0)
                    {
                        sb.Append("\\[");
                    }
                    else
                    {
                        string cls = glob.Substring(i + 1, close - i - 1);
                        if (cls.StartsWith('!')) cls = "^" + cls[1..];
                        sb.Append('[').Append(cls.Replace("\\", "\\\\")).Append(']');
                        i = close;
                    }

                    break;
                case '\\':
                    if (i + 1 < glob.Length) sb.Append(Regex.Escape(glob[++i].ToString()));
                    break;
                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }

        return sb.ToString();
    }
}

/// <summary>Chain of .gitignore files found while walking down a directory tree.</summary>
internal sealed class IgnoreChain
{
    private readonly IgnoreRules[] _rules;
    private readonly string[] _bases;

    private IgnoreChain(IgnoreRules[] rules, string[] bases)
    {
        _rules = rules;
        _bases = bases;
        NeedsPath = rules.Any(r => r.NeedsPath);
    }

    public static IgnoreChain Empty { get; } = new(Array.Empty<IgnoreRules>(), Array.Empty<string>());

    public bool NeedsPath { get; }

    public IgnoreChain Add(IgnoreRules rules, string baseRelativePath)
    {
        if (rules.IsEmpty) return this;
        return new IgnoreChain(_rules.Append(rules).ToArray(), _bases.Append(baseRelativePath).ToArray());
    }

    public bool IsIgnored(string name, string? relativePath, bool isDirectory)
    {
        bool ignored = false;
        for (int i = 0; i < _rules.Length; i++)
        {
            string? rel = relativePath;
            if (rel is not null && _bases[i].Length > 0)
            {
                if (rel.Length <= _bases[i].Length + 1 || !rel.StartsWith(_bases[i], StringComparison.OrdinalIgnoreCase)) continue;
                rel = rel[(_bases[i].Length + 1)..];
            }

            var m = _rules[i].Match(name, rel, isDirectory);
            if (m.HasValue) ignored = m.Value;
        }

        return ignored;
    }
}
