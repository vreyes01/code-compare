using CodeCompare.Core.Text;

namespace CodeCompare.Tests;

public class TextComparerTests
{
    private static TextDiffResult Cmp(string left, string right, string fileName = "a.cs", Action<TextCompareOptions>? configure = null)
    {
        var opts = new TextCompareOptions();
        configure?.Invoke(opts);
        return TextComparer.Compare(TextDocument.FromString(fileName, left), TextDocument.FromString(fileName, right), opts);
    }

    [Fact]
    public void IdenticalTextsHaveNoBlocks()
    {
        var r = Cmp("a\nb\nc\n", "a\r\nb\r\nc\r\n");
        Assert.True(r.IsIdentical);
        Assert.Equal(3, r.Rows.Length);
    }

    [Fact]
    public void CodeChangeIsClassifiedAsCode()
    {
        var r = Cmp("int x = 1; // value\n", "int x = 2; // value\n");
        Assert.Single(r.Blocks);
        Assert.Equal(ChangeCategory.Code, r.Rows[0].Category);
        Assert.Equal(RowKind.Modified, r.Rows[0].Kind);
    }

    [Fact]
    public void CommentChangeIsClassifiedAsComment()
    {
        var r = Cmp("int x = 1; // old note\n", "int x = 1; // new note\n");
        Assert.Equal(ChangeCategory.Comment, r.Rows[0].Category);
        Assert.Equal(ChangeCategory.Comment, r.Blocks[0].Category);
        Assert.Equal(1, r.Stats.CommentBlocks);
        Assert.Equal(0, r.Stats.CodeBlocks);
    }

    [Fact]
    public void MixedChangeIsDetected()
    {
        var r = Cmp("int x = 1; // old\n", "int y = 1; // new\n");
        Assert.Equal(ChangeCategory.Mixed, r.Rows[0].Category);
    }

    [Fact]
    public void AddedCommentLineIsComment_AddedCodeLineIsCode()
    {
        var r = Cmp("a();\nb();\n", "a();\n// explain\nb();\nc();\n");
        Assert.Equal(2, r.Blocks.Count);
        Assert.Equal(ChangeCategory.Comment, r.Blocks[0].Category);
        Assert.Equal(ChangeCategory.Code, r.Blocks[1].Category);
        Assert.Equal(2, r.Stats.LinesAdded);
    }

    [Fact]
    public void BlockCommentContentIsComment()
    {
        var r = Cmp("/*\n * hello\n */\nint a;\n", "/*\n * goodbye\n */\nint a;\n");
        Assert.Single(r.Blocks);
        Assert.Equal(ChangeCategory.Comment, r.Blocks[0].Category);
    }

    [Fact]
    public void IgnoreCommentsScopeHidesCommentChanges()
    {
        var r = Cmp("int a; // one\n// only comment\nint b;\n", "int a; // two\nint b;\n",
            configure: o => o.Scope = CompareScope.CodeOnly);
        Assert.True(r.IsIdentical);
    }

    [Fact]
    public void CommentsOnlyScopeHidesCodeChanges()
    {
        var r = Cmp("int a = 1; // same\n", "int a = 2; // same\n", configure: o => o.Scope = CompareScope.CommentsOnly);
        Assert.True(r.IsIdentical);
        r = Cmp("int a = 1; // same\n", "int a = 1; // different\n", configure: o => o.Scope = CompareScope.CommentsOnly);
        Assert.False(r.IsIdentical);
    }

    [Fact]
    public void WhitespaceModes()
    {
        string l = "if (a)   {\n    x();\n}\n";
        string r = "if (a) {\n  x();\n}\n";
        Assert.False(Cmp(l, r).IsIdentical);
        Assert.True(Cmp(l, r, configure: o => o.Whitespace = WhitespaceMode.IgnoreAmount).IsIdentical);
        Assert.True(Cmp("a b\n", "ab\n", configure: o => o.Whitespace = WhitespaceMode.IgnoreAll).IsIdentical);
        Assert.False(Cmp("a b\n", "ab\n", configure: o => o.Whitespace = WhitespaceMode.IgnoreAmount).IsIdentical);
        Assert.True(Cmp("  a\n", "a  \n", configure: o => o.Whitespace = WhitespaceMode.TrimEnds).IsIdentical);
    }

    [Fact]
    public void IgnoreCaseAndBlankLines()
    {
        Assert.True(Cmp("Foo\n", "FOO\n", configure: o => o.IgnoreCase = true).IsIdentical);
        var r = Cmp("a\n\n\nb\n", "a\nb\n", configure: o => o.IgnoreBlankLines = true);
        Assert.True(r.IsIdentical);
        Assert.Equal(4, r.Rows.Length); // blank lines remain visible as ignored rows
        Assert.Equal(2, r.Rows.Count(x => x.Kind == RowKind.Ignored));
    }

    [Fact]
    public void RowsCoverEveryLineExactlyOnce()
    {
        var rnd = new Random(7);
        for (int iter = 0; iter < 200; iter++)
        {
            var a = Enumerable.Range(0, rnd.Next(0, 40)).Select(_ => "l" + rnd.Next(6) + (rnd.Next(5) == 0 ? " // c" + rnd.Next(2) : "")).ToArray();
            var b = Enumerable.Range(0, rnd.Next(0, 40)).Select(_ => "l" + rnd.Next(6) + (rnd.Next(5) == 0 ? " // c" + rnd.Next(2) : "")).ToArray();
            var r = Cmp(string.Join("\n", a), string.Join("\n", b), configure: o => o.IgnoreBlankLines = rnd.Next(2) == 0);

            var lefts = r.Rows.Where(x => x.Left >= 0).Select(x => x.Left).ToArray();
            var rights = r.Rows.Where(x => x.Right >= 0).Select(x => x.Right).ToArray();
            Assert.Equal(Enumerable.Range(0, r.LeftLines.Length), lefts);
            Assert.Equal(Enumerable.Range(0, r.RightLines.Length), rights);
        }
    }

    [Fact]
    public void UnevenReplaceBlockAlignsSimilarLines()
    {
        string left = "alpha one\nbeta two\ngamma three\n";
        string right = "totally different\nbeta two changed\n";
        var r = Cmp(left, right, "a.txt");
        // The 'beta two' pair must share a row even though the replaced groups have different sizes.
        Assert.Contains(r.Rows, x => x.Kind == RowKind.Modified && r.LeftLines[x.Left].StartsWith("beta") && r.RightLines[x.Right].StartsWith("beta"));
    }

    [Fact]
    public void InlineDiffMarksOnlyTheChangedTokens()
    {
        var r = Cmp("int total = a + b; // sum\n", "int total = a - b; // sum\n");
        var inline = r.GetInline(0);
        Assert.Single(inline.Left);
        Assert.Equal("+", r.LeftLines[0].Substring(inline.Left[0].Start, inline.Left[0].Length));
        Assert.Equal("-", r.RightLines[0].Substring(inline.Right[0].Start, inline.Right[0].Length));
        Assert.Equal(SegmentKind.Code, inline.Left[0].Kind);

        r = Cmp("x = 1; // old text\n", "x = 1; // new text\n");
        inline = r.GetInline(0);
        Assert.All(inline.Left, s => Assert.Equal(SegmentKind.Comment, s.Kind));
        Assert.Equal("old", r.LeftLines[0].Substring(inline.Left[0].Start, inline.Left[0].Length));
    }

    [Fact]
    public void BlocksExposeLineRangesForMerging()
    {
        var r = Cmp("a\nb\nc\n", "a\nX\nY\nc\n", "a.txt");
        var b = Assert.Single(r.Blocks);
        Assert.Equal(1, b.LeftStart);
        Assert.Equal(1, b.LeftCount);
        Assert.Equal(1, b.RightStart);
        Assert.Equal(2, b.RightCount);
    }

    [Fact]
    public void UnifiedDiffContainsHunk()
    {
        var r = Cmp("a\nb\nc\nd\n", "a\nB\nc\nd\n", "a.txt");
        string patch = UnifiedDiffWriter.Write(r, "left", "right");
        Assert.Contains("@@ -1,4 +1,4 @@", patch);
        Assert.Contains("-b", patch);
        Assert.Contains("+B", patch);
    }

    [Fact]
    public void LargeFilesCompareQuickly()
    {
        var lines = Enumerable.Range(0, 300_000).Select(i => $"var v{i} = {i}; // line {i}").ToArray();
        var changed = (string[])lines.Clone();
        changed[100] = "var changed = 1;";
        changed[250_000] = "// now a comment";
        var left = new TextDocument("a.cs", lines, new System.Text.UTF8Encoding(false), "\n", true);
        var right = new TextDocument("a.cs", changed, new System.Text.UTF8Encoding(false), "\n", true);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = TextComparer.Compare(left, right, new TextCompareOptions());
        sw.Stop();
        Assert.Equal(2, r.Blocks.Count);
        Assert.True(sw.ElapsedMilliseconds < 5000, $"took {sw.ElapsedMilliseconds} ms");
    }
}
