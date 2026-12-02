using CodeCompare.Core.Folders;
using CodeCompare.Core.Text;

namespace CodeCompare.Tests;

public sealed class TempTree : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "cc_tests_" + Guid.NewGuid().ToString("N"));

    public TempTree() => Directory.CreateDirectory(Root);

    public string Write(string relative, string content)
    {
        string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, true); } catch { }
    }
}

public class FolderCompareTests
{
    private static async Task<FolderCompareSession> Run(string l, string r, Action<FolderCompareOptions>? cfg = null)
    {
        var o = new FolderCompareOptions();
        cfg?.Invoke(o);
        var s = new FolderCompareSession(l, r, o);
        await s.RunAsync();
        return s;
    }

    private static FolderNode Find(FolderNode root, string rel)
    {
        var node = root;
        foreach (var part in rel.Split('/'))
            node = node.Children!.First(c => c.Name == part);
        return node;
    }

    [Fact]
    public async Task DetectsIdenticalDifferentAndOneSidedEntries()
    {
        using var left = new TempTree();
        using var right = new TempTree();
        left.Write("same.txt", "hello");
        right.Write("same.txt", "hello");
        left.Write("diff.cs", "int a = 1;\n");
        right.Write("diff.cs", "int a = 2;\n");
        left.Write("only_left.txt", "x");
        right.Write("only_right.txt", "y");
        left.Write("sub/deep/file.cs", "a\n");
        right.Write("sub/deep/file.cs", "a\n");
        left.Write("only_dir/a.txt", "1");

        var s = await Run(left.Root, right.Root);

        Assert.Equal(CompareStatus.Identical, Find(s.Root, "same.txt").Status);
        Assert.Equal(CompareStatus.Different, Find(s.Root, "diff.cs").Status);
        Assert.Equal(CompareStatus.LeftOnly, Find(s.Root, "only_left.txt").Status);
        Assert.Equal(CompareStatus.RightOnly, Find(s.Root, "only_right.txt").Status);
        Assert.Equal(CompareStatus.Identical, Find(s.Root, "sub").Status);
        Assert.Equal(CompareStatus.LeftOnly, Find(s.Root, "only_dir").Status);
        Assert.Equal(CompareStatus.LeftOnly, Find(s.Root, "only_dir/a.txt").Status);
        Assert.Equal(CompareStatus.Different, s.Root.Status);
        Assert.Equal(4, s.Root.DifferentFiles); // diff.cs, only_left.txt, only_right.txt, only_dir/a.txt
        Assert.Equal(SessionPhase.Done, s.Phase);
    }

    [Fact]
    public async Task CommentsOnlyAndWhitespaceOnlyStatuses()
    {
        using var left = new TempTree();
        using var right = new TempTree();
        left.Write("c.cs", "int a = 1; // old\n");
        right.Write("c.cs", "int a = 1; // new\n");
        left.Write("w.cs", "int  a = 1;\r\n");
        right.Write("w.cs", "int a = 1;\n");
        left.Write("eol.cs", "a\r\nb\r\n");
        right.Write("eol.cs", "a\nb\n");
        left.Write("code.cs", "int a = 1; // c\n");
        right.Write("code.cs", "int a = 2; // d\n");

        var s = await Run(left.Root, right.Root, o => o.Text.Whitespace = WhitespaceMode.IgnoreAmount);

        Assert.Equal(CompareStatus.CommentsOnly, Find(s.Root, "c.cs").Status);
        Assert.Equal(CompareStatus.Equivalent, Find(s.Root, "w.cs").Status);
        Assert.Equal(CompareStatus.Equivalent, Find(s.Root, "eol.cs").Status);
        Assert.Equal(CompareStatus.Different, Find(s.Root, "code.cs").Status);
        Assert.Equal(CompareStatus.Different, s.Root.Status);
    }

    [Fact]
    public async Task FolderWithOnlyCommentChangesIsCommentsOnly()
    {
        using var left = new TempTree();
        using var right = new TempTree();
        left.Write("src/a.py", "x = 1  # one\n");
        right.Write("src/a.py", "x = 1  # two\n");
        var s = await Run(left.Root, right.Root);
        Assert.Equal(CompareStatus.CommentsOnly, Find(s.Root, "src").Status);
        Assert.Equal(CompareStatus.CommentsOnly, s.Root.Status);
    }

    [Fact]
    public async Task ExcludePatternsAndIncludeMasks()
    {
        using var left = new TempTree();
        using var right = new TempTree();
        foreach (var t in new[] { left, right })
        {
            t.Write("keep.cs", "a");
            t.Write("skip.log", "a");
            t.Write("node_modules/pkg/index.js", "a");
            t.Write("bin/out.dll", "a");
            t.Write("src/x.ts", "a");
        }

        var s = await Run(left.Root, right.Root);
        Assert.DoesNotContain(s.Root.Children!, c => c.Name is "node_modules" or "bin");
        Assert.Contains(s.Root.Children!, c => c.Name == "skip.log");

        s = await Run(left.Root, right.Root, o => o.IncludeMasks = new List<string> { "*.cs" });
        Assert.Contains(s.Root.Children!, c => c.Name == "keep.cs");
        Assert.DoesNotContain(s.Root.Children!, c => c.Name == "skip.log");
        Assert.Empty(Find(s.Root, "src").Children!);
    }

    [Fact]
    public async Task GitIgnoreIsRespectedWhenEnabled()
    {
        using var left = new TempTree();
        using var right = new TempTree();
        foreach (var t in new[] { left, right })
        {
            t.Write(".gitignore", "*.tmp\ngenerated/\n/rootonly.txt\n");
            t.Write("a.tmp", "x");
            t.Write("generated/g.cs", "x");
            t.Write("rootonly.txt", "x");
            t.Write("sub/rootonly.txt", "x");
            t.Write("sub/b.tmp", "x");
            t.Write("sub/keep.cs", "x");
        }

        var s = await Run(left.Root, right.Root, o => o.RespectGitIgnore = true);
        var names = s.Root.Children!.Select(c => c.Name).ToList();
        Assert.DoesNotContain("a.tmp", names);
        Assert.DoesNotContain("generated", names);
        Assert.DoesNotContain("rootonly.txt", names);
        Assert.Contains("sub", names);
        var sub = Find(s.Root, "sub").Children!.Select(c => c.Name).ToList();
        Assert.Contains("rootonly.txt", sub);
        Assert.Contains("keep.cs", sub);
        Assert.DoesNotContain("b.tmp", sub);
    }

    [Fact]
    public async Task QuickModeUsesSizeAndTime()
    {
        using var left = new TempTree();
        using var right = new TempTree();
        var a = left.Write("f.txt", "12345");
        var b = right.Write("f.txt", "abcde");
        var stamp = new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(a, stamp);
        File.SetLastWriteTimeUtc(b, stamp);
        var s = await Run(left.Root, right.Root, o => o.Method = FileCompareMethod.Quick);
        Assert.Equal(CompareStatus.Identical, Find(s.Root, "f.txt").Status);
        s = await Run(left.Root, right.Root, o => o.Method = FileCompareMethod.Content);
        Assert.Equal(CompareStatus.Different, Find(s.Root, "f.txt").Status);
    }

    [Fact]
    public async Task HandlesWideAndDeepTrees()
    {
        using var left = new TempTree();
        using var right = new TempTree();
        int files = 0;
        for (int d = 0; d < 60; d++)
        {
            for (int f = 0; f < 120; f++)
            {
                string rel = $"d{d}/s{d % 7}/f{f}.cs";
                left.Write(rel, $"int v = {f};\n");
                right.Write(rel, f % 50 == 0 ? $"int v = {f + 1};\n" : $"int v = {f};\n");
                files++;
            }
        }

        var s = await Run(left.Root, right.Root);
        Assert.Equal(files, s.Summary.TotalFiles);
        Assert.Equal(60 * 3, s.Summary.Count(CompareStatus.Different));
        Assert.Equal(files - 180, s.Summary.Count(CompareStatus.Identical));
    }

    [Fact]
    public async Task CancellationStopsTheRun()
    {
        using var left = new TempTree();
        using var right = new TempTree();
        left.Write("a.txt", "x");
        right.Write("a.txt", "x");
        var cts = new CancellationTokenSource();
        cts.Cancel();
        var s = new FolderCompareSession(left.Root, right.Root, new FolderCompareOptions());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => s.RunAsync(cts.Token));
        Assert.Equal(SessionPhase.Cancelled, s.Phase);
    }

    [Fact]
    public async Task RefreshFileUpdatesStatusAfterEdit()
    {
        using var left = new TempTree();
        using var right = new TempTree();
        left.Write("a.cs", "int a = 1;\n");
        right.Write("a.cs", "int a = 2;\n");
        var s = await Run(left.Root, right.Root);
        var node = Find(s.Root, "a.cs");
        Assert.Equal(CompareStatus.Different, node.Status);
        right.Write("a.cs", "int a = 1;\n");
        s.RefreshFile(node);
        Assert.Equal(CompareStatus.Identical, node.Status);
        Assert.Equal(CompareStatus.Identical, s.Root.Status);
    }
}
