using CodeCompare.Core.Text;

namespace CodeCompare.Core.Folders;

public enum FileCompareMethod
{
    /// <summary>Size and modification time only (no file is read). Fastest.</summary>
    Quick = 0,

    /// <summary>Size only (no file is read).</summary>
    Size = 1,

    /// <summary>Byte by byte comparison.</summary>
    Content = 2,

    /// <summary>
    /// Byte comparison first; files that differ are analyzed as text so differences that are only
    /// whitespace / end-of-line / case, or only comments, are reported as such.
    /// </summary>
    Smart = 3,
}

public sealed class FolderCompareOptions
{
    public static readonly string[] DefaultExcludes =
    {
        ".git/", ".svn/", ".hg/", ".vs/", ".idea/", "node_modules/", "bin/", "obj/", "__pycache__/", "*.pyc", "Thumbs.db", ".DS_Store",
    };

    public FileCompareMethod Method { get; set; } = FileCompareMethod.Smart;

    /// <summary>Patterns (gitignore syntax) of files and folders that are skipped on both sides.</summary>
    public List<string> ExcludePatterns { get; set; } = new(DefaultExcludes);

    /// <summary>File masks (e.g. "*.cs", "*.ts"). When empty every file is included. Folders are always traversed.</summary>
    public List<string> IncludeMasks { get; set; } = new();

    /// <summary>Also skip whatever the .gitignore files found in each tree ignore.</summary>
    public bool RespectGitIgnore { get; set; }

    public bool Recursive { get; set; } = true;
    public bool IncludeHidden { get; set; } = true;
    public bool FollowSymlinks { get; set; }

    /// <summary>Descend into folders that exist only on one side (so their contents are listed).</summary>
    public bool ExpandOneSidedFolders { get; set; } = true;

    /// <summary>Tolerance when comparing modification times in <see cref="FileCompareMethod.Quick"/> mode (FAT stores 2 s).</summary>
    public int TimeToleranceSeconds { get; set; } = 2;

    public bool CaseSensitiveNames { get; set; } = !OperatingSystem.IsWindows();

    /// <summary>Maximum number of files compared at the same time (0 = automatic).</summary>
    public int MaxParallelism { get; set; }

    /// <summary>Text options used by <see cref="FileCompareMethod.Smart"/>.</summary>
    public TextCompareOptions Text { get; set; } = new();

    public FolderCompareOptions Clone()
    {
        var c = (FolderCompareOptions)MemberwiseClone();
        c.ExcludePatterns = new List<string>(ExcludePatterns);
        c.IncludeMasks = new List<string>(IncludeMasks);
        c.Text = Text.Clone();
        return c;
    }
}
