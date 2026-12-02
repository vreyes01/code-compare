using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace CodeCompare.Core.Folders;

public enum CompareStatus : byte
{
    /// <summary>Not compared yet.</summary>
    Pending = 0,

    /// <summary>Same content.</summary>
    Identical = 1,

    /// <summary>Different bytes, but equal once the ignore options (whitespace, EOL, case) are applied.</summary>
    Equivalent = 2,

    /// <summary>Only comments differ; the code is the same.</summary>
    CommentsOnly = 3,

    /// <summary>Content (code) differs.</summary>
    Different = 4,

    LeftOnly = 5,
    RightOnly = 6,

    /// <summary>A file on one side and a folder on the other.</summary>
    TypeMismatch = 7,

    Error = 8,
}

public static class StatusMasks
{
    public static int Bit(CompareStatus s) => 1 << (int)s;

    /// <summary>Statuses that mean "there is a real difference".</summary>
    public static readonly int Differences =
        Bit(CompareStatus.Different) | Bit(CompareStatus.CommentsOnly) | Bit(CompareStatus.LeftOnly) |
        Bit(CompareStatus.RightOnly) | Bit(CompareStatus.TypeMismatch) | Bit(CompareStatus.Error);

    public static readonly int Same = Bit(CompareStatus.Identical) | Bit(CompareStatus.Equivalent);

    public static readonly int All = Differences | Same | Bit(CompareStatus.Pending);

    public static bool IsDifference(CompareStatus s) => (Differences & Bit(s)) != 0;
}

/// <summary>
/// A file or folder in the merged tree of both sides. The class is deliberately compact
/// (no per-node path strings, no FileInfo objects) so trees with millions of entries stay manageable.
/// </summary>
public sealed class FolderNode : INotifyPropertyChanged
{
    private CompareStatus _status;
    private bool _isExpanded;

    public FolderNode(string name, FolderNode? parent, bool isDirectory)
    {
        Name = name;
        Parent = parent;
        IsDirectory = isDirectory;
        Depth = parent is null ? 0 : parent.Depth + 1;
    }

    public string Name { get; }
    public FolderNode? Parent { get; }
    public int Depth { get; }
    public bool IsDirectory { get; internal set; }

    public bool ExistsLeft { get; internal set; }
    public bool ExistsRight { get; internal set; }

    /// <summary>File size, or total size of the files below for folders.</summary>
    public long LeftSize { get; internal set; }
    public long RightSize { get; internal set; }

    public long LeftTicksUtc { get; internal set; }
    public long RightTicksUtc { get; internal set; }

    public List<FolderNode>? Children { get; internal set; }

    public string? ErrorMessage { get; internal set; }

    /// <summary>Bit set of the statuses found in this node and everything below it (see <see cref="StatusMasks"/>).</summary>
    public int Mask { get; internal set; }

    /// <summary>Number of files below (or this file) with a real difference.</summary>
    public int DifferentFiles { get; internal set; }

    public int TotalFiles { get; internal set; }

    public CompareStatus Status
    {
        get => _status;
        internal set
        {
            if (_status == value) return;
            _status = value;
            OnChanged();
            OnChanged(nameof(StatusText));
        }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            OnChanged();
            OnChanged(nameof(ExpanderGlyph));
        }
    }

    // ---- display helpers used by data bindings (kept as plain strings so the UI needs no converters)

    public string ExpanderGlyph => IsDirectory && HasChildren ? (IsExpanded ? "▾" : "▸") : string.Empty;
    public string IconGlyph => IsDirectory ? "📁" : "📄";
    public double Indent => Math.Max(0, Depth - 1) * 16.0;
    public string LeftSizeText => ExistsLeft ? FormatSize(LeftSize) : string.Empty;
    public string RightSizeText => ExistsRight ? FormatSize(RightSize) : string.Empty;
    public string LeftModifiedText => LeftModified?.ToString("yyyy-MM-dd HH:mm:ss") ?? string.Empty;
    public string RightModifiedText => RightModified?.ToString("yyyy-MM-dd HH:mm:ss") ?? string.Empty;

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        double v = bytes;
        string[] units = { "KB", "MB", "GB", "TB" };
        int i = -1;
        do
        {
            v /= 1024;
            i++;
        } while (v >= 1024 && i < units.Length - 1);

        return v.ToString(v >= 100 ? "0" : "0.#", System.Globalization.CultureInfo.CurrentCulture) + " " + units[i];
    }

    public bool HasChildren => Children is { Count: > 0 };

    public DateTime? LeftModified => ExistsLeft && LeftTicksUtc > 0 && !IsDirectory ? new DateTime(LeftTicksUtc, DateTimeKind.Utc).ToLocalTime() : null;
    public DateTime? RightModified => ExistsRight && RightTicksUtc > 0 && !IsDirectory ? new DateTime(RightTicksUtc, DateTimeKind.Utc).ToLocalTime() : null;

    public string StatusText => Status switch
    {
        CompareStatus.Pending => "…",
        CompareStatus.Identical => "Idéntico",
        CompareStatus.Equivalent => "Equivalente",
        CompareStatus.CommentsOnly => "Solo comentarios",
        CompareStatus.Different => IsDirectory ? $"Distinto ({DifferentFiles})" : DifferenceDirection(),
        CompareStatus.LeftOnly => "Solo izquierda",
        CompareStatus.RightOnly => "Solo derecha",
        CompareStatus.TypeMismatch => "Archivo ↔ carpeta",
        CompareStatus.Error => "Error",
        _ => string.Empty,
    };

    private string DifferenceDirection()
    {
        if (LeftTicksUtc > RightTicksUtc) return "Distinto (izq. más nuevo)";
        if (RightTicksUtc > LeftTicksUtc) return "Distinto (der. más nuevo)";
        return "Distinto";
    }

    /// <summary>Path relative to the compared roots using '/' as separator.</summary>
    public string RelativePath
    {
        get
        {
            if (Parent is null) return string.Empty;
            if (Parent.Parent is null) return Name;

            var stack = new Stack<string>();
            for (var n = this; n is { Parent: not null }; n = n.Parent) stack.Push(n.Name);
            return string.Join('/', stack);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void RaiseAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    private void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public override string ToString() => RelativePath;
}
