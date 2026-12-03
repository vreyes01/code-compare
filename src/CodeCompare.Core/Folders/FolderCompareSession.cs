using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Threading.Channels;
using CodeCompare.Core.Text;

namespace CodeCompare.Core.Folders;

public enum SessionPhase
{
    NotStarted,
    Scanning,
    Comparing,
    Finalizing,
    Done,
    Cancelled,
    Failed,
}

public sealed class CompareSummary
{
    public int[] FileCounts { get; } = new int[Enum.GetValues<CompareStatus>().Length];
    public int Folders { get; set; }
    public long LeftBytes { get; set; }
    public long RightBytes { get; set; }

    public int Count(CompareStatus s) => FileCounts[(int)s];
    public int TotalFiles => FileCounts.Sum();
    public int DifferentFiles => Count(CompareStatus.Different) + Count(CompareStatus.CommentsOnly) + Count(CompareStatus.LeftOnly) +
                                 Count(CompareStatus.RightOnly) + Count(CompareStatus.TypeMismatch) + Count(CompareStatus.Error);
}

/// <summary>
/// Compares two folder trees. The scan walks both trees in parallel (one directory per work item),
/// builds a compact merged tree and then compares the file contents in parallel, streaming from disk.
/// Progress counters can be polled from any thread.
/// </summary>
public sealed class FolderCompareSession
{
    private readonly record struct RawEntry(string Name, bool IsDirectory, bool IsLink, long Length, long Ticks);

    private readonly record struct WorkItem(FolderNode Node, string? LeftPath, string? RightPath, IgnoreChain LeftChain, IgnoreChain RightChain);

    private readonly ConcurrentQueue<FolderNode> _toCompare = new();
    private readonly IgnoreRules _exclude;
    private readonly string[] _includeMasks;
    private readonly StringComparer _nameComparer;
    private readonly EnumerationOptions _enumOptions;

    private long _entriesScanned;
    private long _directoriesScanned;
    private long _filesToCompare;
    private long _filesCompared;
    private long _bytesRead;
    private long _errors;

    public FolderCompareSession(string leftRoot, string rightRoot, FolderCompareOptions options)
    {
        LeftRoot = Path.GetFullPath(leftRoot);
        RightRoot = Path.GetFullPath(rightRoot);
        Options = options;
        _nameComparer = options.CaseSensitiveNames ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        _exclude = new IgnoreRules(options.ExcludePatterns, !options.CaseSensitiveNames);
        _includeMasks = options.IncludeMasks.Select(m => m.Trim()).Where(m => m.Length > 0).ToArray();
        _enumOptions = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            AttributesToSkip = options.IncludeHidden ? 0 : FileAttributes.Hidden | FileAttributes.System,
            BufferSize = 64 * 1024,
        };

        Root = new FolderNode(string.Empty, null, true);
    }

    public string LeftRoot { get; }
    public string RightRoot { get; }
    public FolderCompareOptions Options { get; }
    public FolderNode Root { get; }
    public SessionPhase Phase { get; private set; } = SessionPhase.NotStarted;
    public CompareSummary Summary { get; private set; } = new();
    public string? FailureMessage { get; private set; }

    /// <summary>Non fatal problems found while scanning (empty or unreadable root folders, ...).</summary>
    public List<string> Warnings { get; } = new();

    public long EntriesScanned => Interlocked.Read(ref _entriesScanned);
    public long DirectoriesScanned => Interlocked.Read(ref _directoriesScanned);
    public long FilesToCompare => Interlocked.Read(ref _filesToCompare);
    public long FilesCompared => Interlocked.Read(ref _filesCompared);
    public long BytesRead => Interlocked.Read(ref _bytesRead);
    public long Errors => Interlocked.Read(ref _errors);

    public async Task RunAsync(CancellationToken ct = default)
    {
        try
        {
            Phase = SessionPhase.Scanning;
            await ScanAsync(ct).ConfigureAwait(false);

            Phase = SessionPhase.Comparing;
            await Task.Run(() => CompareFiles(ct), ct).ConfigureAwait(false);

            Phase = SessionPhase.Finalizing;
            Rollup();
            Phase = SessionPhase.Done;
        }
        catch (OperationCanceledException)
        {
            Phase = SessionPhase.Cancelled;
            throw;
        }
        catch (Exception ex)
        {
            FailureMessage = ex.Message;
            Phase = SessionPhase.Failed;
            throw;
        }
    }

    public string? GetLeftPath(FolderNode node) => node.ExistsLeft ? ToPath(LeftRoot, node) : null;
    public string? GetRightPath(FolderNode node) => node.ExistsRight ? ToPath(RightRoot, node) : null;

    private static string ToPath(string root, FolderNode node)
    {
        string rel = node.RelativePath;
        return rel.Length == 0 ? root : Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
    }

    // ---------------------------------------------------------------- scan

    private async Task ScanAsync(CancellationToken ct)
    {
        bool leftExists = Directory.Exists(LeftRoot);
        bool rightExists = Directory.Exists(RightRoot);
        if (!leftExists) throw new DirectoryNotFoundException($"No existe la carpeta izquierda: {LeftRoot}");
        if (!rightExists) throw new DirectoryNotFoundException($"No existe la carpeta derecha: {RightRoot}");

        Root.ExistsLeft = true;
        Root.ExistsRight = true;

        CheckRoot(LeftRoot, "izquierda");
        CheckRoot(RightRoot, "derecha");

        var channel = Channel.CreateUnbounded<WorkItem>(new UnboundedChannelOptions { SingleReader = false, SingleWriter = false });
        int pending = 0;

        void Enqueue(WorkItem item)
        {
            Interlocked.Increment(ref pending);
            channel.Writer.TryWrite(item);
        }

        Enqueue(new WorkItem(Root, LeftRoot, RightRoot, IgnoreChain.Empty, IgnoreChain.Empty));

        int workers = Math.Clamp(Environment.ProcessorCount * 2, 4, 32);
        var tasks = new Task[workers];
        for (int i = 0; i < workers; i++)
        {
            tasks[i] = Task.Run(async () =>
            {
                await foreach (var item in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                {
                    try
                    {
                        ProcessDirectory(item, Enqueue, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        channel.Writer.TryComplete();
                        throw;
                    }
                    catch (Exception ex)
                    {
                        item.Node.ErrorMessage = ex.Message;
                        Interlocked.Increment(ref _errors);
                    }
                    finally
                    {
                        if (Interlocked.Decrement(ref pending) == 0) channel.Writer.TryComplete();
                    }
                }
            }, ct);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private void CheckRoot(string path, string side)
    {
        try
        {
            using var e = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
            if (!e.MoveNext()) Warnings.Add($"La carpeta {side} está vacía: {path}");
        }
        catch (UnauthorizedAccessException)
        {
            Warnings.Add($"Sin permiso para leer la carpeta {side}: {path}");
        }
        catch (IOException ex)
        {
            Warnings.Add($"No se pudo leer la carpeta {side}: {ex.Message}");
        }
    }

    private void ProcessDirectory(WorkItem w, Action<WorkItem> enqueue, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var node = w.Node;
        string parentRel = node.RelativePath;

        var leftChain = w.LeftChain;
        var rightChain = w.RightChain;
        if (Options.RespectGitIgnore)
        {
            if (w.LeftPath is not null) leftChain = ExtendChain(leftChain, w.LeftPath, parentRel);
            if (w.RightPath is not null) rightChain = ExtendChain(rightChain, w.RightPath, parentRel);
        }

        var left = w.LeftPath is null ? new List<RawEntry>() : ReadDirectory(w.LeftPath, parentRel, leftChain);
        var right = w.RightPath is null ? new List<RawEntry>() : ReadDirectory(w.RightPath, parentRel, rightChain);

        Interlocked.Increment(ref _directoriesScanned);
        Interlocked.Add(ref _entriesScanned, left.Count + right.Count);

        var rightMap = new Dictionary<string, RawEntry>(right.Count, _nameComparer);
        foreach (var r in right) rightMap.TryAdd(r.Name, r);

        var children = new List<FolderNode>(Math.Max(left.Count, rightMap.Count));

        foreach (var l in left)
        {
            if (rightMap.Remove(l.Name, out var r))
                children.Add(CreateChild(w, l, r, enqueue, leftChain, rightChain));
            else
                children.Add(CreateChild(w, l, null, enqueue, leftChain, rightChain));
        }

        foreach (var r in rightMap.Values)
            children.Add(CreateChild(w, null, r, enqueue, leftChain, rightChain));

        children.Sort(static (a, b) =>
        {
            if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
            return StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        });

        node.Children = children;
    }

    private IgnoreChain ExtendChain(IgnoreChain chain, string directory, string relativeBase)
    {
        string file = Path.Combine(directory, ".gitignore");
        if (!File.Exists(file)) return chain;
        return chain.Add(IgnoreRules.FromFile(file, !Options.CaseSensitiveNames), relativeBase);
    }

    private List<RawEntry> ReadDirectory(string path, string parentRel, IgnoreChain chain)
    {
        var result = new List<RawEntry>();
        bool needPath = _exclude.NeedsPath || chain.NeedsPath;
        bool hasMasks = _includeMasks.Length > 0;

        try
        {
            var enumerable = new FileSystemEnumerable<RawEntry>(path, static (ref FileSystemEntry e) =>
                new RawEntry(
                    e.FileName.ToString(),
                    e.IsDirectory,
                    e.IsDirectory && (e.Attributes & FileAttributes.ReparsePoint) != 0,
                    e.IsDirectory ? 0 : e.Length,
                    e.LastWriteTimeUtc.UtcTicks), _enumOptions);

            foreach (var entry in enumerable)
            {
                string? rel = needPath ? (parentRel.Length == 0 ? entry.Name : parentRel + "/" + entry.Name) : null;

                if (_exclude.Match(entry.Name, rel, entry.IsDirectory) == true) continue;
                if (chain.IsIgnored(entry.Name, rel, entry.IsDirectory)) continue;

                if (hasMasks && !entry.IsDirectory && !MatchesInclude(entry.Name)) continue;

                result.Add(entry);
            }
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or UnauthorizedAccessException or IOException)
        {
            Interlocked.Increment(ref _errors);
        }

        return result;
    }

    private bool MatchesInclude(string name)
    {
        foreach (var mask in _includeMasks)
        {
            if (FileSystemName.MatchesSimpleExpression(mask, name, ignoreCase: !Options.CaseSensitiveNames)) return true;
        }

        return false;
    }

    private FolderNode CreateChild(WorkItem w, RawEntry? l, RawEntry? r, Action<WorkItem> enqueue, IgnoreChain leftChain, IgnoreChain rightChain)
    {
        string name = l?.Name ?? r!.Value.Name;
        bool leftIsDir = l?.IsDirectory ?? false;
        bool rightIsDir = r?.IsDirectory ?? false;
        bool mismatch = l.HasValue && r.HasValue && leftIsDir != rightIsDir;
        bool isDir = l.HasValue ? leftIsDir : rightIsDir;

        var child = new FolderNode(name, w.Node, isDir)
        {
            ExistsLeft = l.HasValue,
            ExistsRight = r.HasValue,
            LeftSize = l?.Length ?? 0,
            RightSize = r?.Length ?? 0,
            LeftTicksUtc = l?.Ticks ?? 0,
            RightTicksUtc = r?.Ticks ?? 0,
        };

        if (mismatch)
        {
            child.Status = CompareStatus.TypeMismatch;
            return child;
        }

        if (isDir)
        {
            bool isLink = (l?.IsLink ?? false) || (r?.IsLink ?? false);
            bool bothSides = l.HasValue && r.HasValue;
            bool descend = Options.Recursive && (!isLink || Options.FollowSymlinks) && (bothSides || Options.ExpandOneSidedFolders);

            if (descend)
            {
                string? lp = l.HasValue && w.LeftPath is not null ? Path.Combine(w.LeftPath, l.Value.Name) : null;
                string? rp = r.HasValue && w.RightPath is not null ? Path.Combine(w.RightPath, r.Value.Name) : null;
                enqueue(new WorkItem(child, lp, rp, leftChain, rightChain));
            }

            return child;
        }

        // Files
        if (!l.HasValue) { child.Status = CompareStatus.RightOnly; return child; }
        if (!r.HasValue) { child.Status = CompareStatus.LeftOnly; return child; }

        bool sameSize = l.Value.Length == r.Value.Length;
        switch (Options.Method)
        {
            case FileCompareMethod.Quick:
                long tolerance = TimeSpan.TicksPerSecond * Math.Max(0, Options.TimeToleranceSeconds);
                child.Status = sameSize && Math.Abs(l.Value.Ticks - r.Value.Ticks) <= tolerance
                    ? CompareStatus.Identical
                    : CompareStatus.Different;
                break;

            case FileCompareMethod.Size:
                child.Status = sameSize ? CompareStatus.Identical : CompareStatus.Different;
                break;

            case FileCompareMethod.Content:
                if (!sameSize) child.Status = CompareStatus.Different;
                else QueueForContent(child);
                break;

            default: // Smart
                if (!sameSize && !IsTextCandidate(name)) child.Status = CompareStatus.Different;
                else QueueForContent(child);
                break;
        }

        return child;
    }

    private void QueueForContent(FolderNode file)
    {
        file.Status = CompareStatus.Pending;
        _toCompare.Enqueue(file);
    }

    /// <summary>Whether a file should be analysed as text when its bytes differ.</summary>
    public static bool IsTextCandidate(string fileName) => LanguageRegistry.Find(fileName) is not null;

    // ------------------------------------------------------------- compare

    private void CompareFiles(CancellationToken ct)
    {
        var files = _toCompare.ToArray();
        Interlocked.Exchange(ref _filesToCompare, files.Length);
        if (files.Length == 0) return;

        int dop = Options.MaxParallelism > 0 ? Options.MaxParallelism : Math.Clamp(Environment.ProcessorCount, 2, 16);
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = dop, CancellationToken = ct };

        Parallel.ForEach(Partitioner.Create(files, loadBalance: true), parallel, file =>
        {
            CompareFile(file, ct);
            Interlocked.Increment(ref _filesCompared);
        });
    }

    private void CompareFile(FolderNode file, CancellationToken ct)
    {
        string? lp = GetLeftPath(file), rp = GetRightPath(file);
        if (lp is null || rp is null) return;

        try
        {
            void Track(long n) => Interlocked.Add(ref _bytesRead, n);

            if (Options.Method == FileCompareMethod.Content)
            {
                file.Status = FileContentComparer.BytesEqual(lp, rp, ct, Track) ? CompareStatus.Identical : CompareStatus.Different;
                return;
            }

            // Smart
            if (file.LeftSize == file.RightSize && FileContentComparer.BytesEqual(lp, rp, ct, Track))
            {
                file.Status = CompareStatus.Identical;
                return;
            }

            if (!IsTextCandidate(file.Name))
            {
                file.Status = CompareStatus.Different;
                return;
            }

            var language = LanguageRegistry.Find(file.Name);
            file.Status = FileContentComparer.CompareText(lp, rp, language, Options.Text, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            file.Status = CompareStatus.Error;
            file.ErrorMessage = ex.Message;
            Interlocked.Increment(ref _errors);
        }
    }

    /// <summary>Re-reads a single file pair from disk and re-compares it (used after a merge / copy operation).</summary>
    public void RefreshFile(FolderNode file, CancellationToken ct = default)
    {
        if (file.IsDirectory) return;

        string lp = Path.Combine(LeftRoot, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        string rp = Path.Combine(RightRoot, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        var li = new FileInfo(lp);
        var ri = new FileInfo(rp);

        file.ExistsLeft = li.Exists;
        file.ExistsRight = ri.Exists;
        file.LeftSize = li.Exists ? li.Length : 0;
        file.RightSize = ri.Exists ? ri.Length : 0;
        file.LeftTicksUtc = li.Exists ? li.LastWriteTimeUtc.Ticks : 0;
        file.RightTicksUtc = ri.Exists ? ri.LastWriteTimeUtc.Ticks : 0;
        file.ErrorMessage = null;

        if (!li.Exists && !ri.Exists) file.Status = CompareStatus.Error;
        else if (!li.Exists) file.Status = CompareStatus.RightOnly;
        else if (!ri.Exists) file.Status = CompareStatus.LeftOnly;
        else if (Options.Method is FileCompareMethod.Quick or FileCompareMethod.Size)
        {
            bool sameTime = Math.Abs(file.LeftTicksUtc - file.RightTicksUtc) <= TimeSpan.TicksPerSecond * Options.TimeToleranceSeconds;
            file.Status = file.LeftSize == file.RightSize && (Options.Method == FileCompareMethod.Size || sameTime)
                ? CompareStatus.Identical : CompareStatus.Different;
        }
        else
        {
            file.Status = CompareStatus.Pending;
            CompareFile(file, ct);
        }

        Rollup();
        file.RaiseAll();
    }

    // -------------------------------------------------------------- rollup

    /// <summary>Computes folder statuses, size totals, difference counters and status masks bottom-up.</summary>
    public void Rollup()
    {
        var summary = new CompareSummary();
        RollupNode(Root, summary);
        Summary = summary;
    }

    private static void RollupNode(FolderNode node, CompareSummary summary)
    {
        if (!node.IsDirectory || node.Children is null)
        {
            if (!node.IsDirectory)
            {
                node.TotalFiles = 1;
                node.DifferentFiles = StatusMasks.IsDifference(node.Status) ? 1 : 0;
                summary.FileCounts[(int)node.Status]++;
                summary.LeftBytes += node.LeftSize;
                summary.RightBytes += node.RightSize;
            }
            else
            {
                // Directory that was not descended into (symlink, non recursive, or error).
                summary.Folders++;
                node.TotalFiles = 0;
                node.DifferentFiles = 0;
                if (node.Status == CompareStatus.Pending || node.Status == CompareStatus.Identical)
                {
                    node.Status = node.ExistsLeft && node.ExistsRight ? CompareStatus.Identical
                        : node.ExistsLeft ? CompareStatus.LeftOnly : CompareStatus.RightOnly;
                }
            }

            node.Mask = StatusMasks.Bit(node.Status);
            return;
        }

        summary.Folders++;
        int mask = 0, diff = 0, total = 0;
        long leftSize = 0, rightSize = 0;

        foreach (var child in node.Children)
        {
            RollupNode(child, summary);
            mask |= child.Mask;
            diff += child.DifferentFiles;
            total += child.TotalFiles;
            leftSize += child.LeftSize;
            rightSize += child.RightSize;
        }

        node.TotalFiles = total;
        node.DifferentFiles = diff;
        node.LeftSize = leftSize;
        node.RightSize = rightSize;

        CompareStatus status;
        if (node.Parent is not null && node.ExistsLeft && !node.ExistsRight) status = CompareStatus.LeftOnly;
        else if (node.Parent is not null && node.ExistsRight && !node.ExistsLeft) status = CompareStatus.RightOnly;
        else if ((mask & (StatusMasks.Differences & ~StatusMasks.Bit(CompareStatus.CommentsOnly))) != 0) status = CompareStatus.Different;
        else if ((mask & StatusMasks.Bit(CompareStatus.CommentsOnly)) != 0) status = CompareStatus.CommentsOnly;
        else if ((mask & StatusMasks.Bit(CompareStatus.Equivalent)) != 0) status = CompareStatus.Equivalent;
        else status = CompareStatus.Identical;

        node.Status = status;
        node.Mask = mask | StatusMasks.Bit(status);
        node.RaiseAll();
    }
}
