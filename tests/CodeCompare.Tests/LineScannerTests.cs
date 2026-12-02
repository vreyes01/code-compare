using CodeCompare.Core.Text;

namespace CodeCompare.Tests;

public class LineScannerTests
{
    private static string Kinds(LanguageDefinition lang, params string[] lines)
    {
        var sc = new LineScanner(lang);
        int state = LineScanner.NormalState;
        var parts = new List<string>();
        foreach (var line in lines)
        {
            state = sc.Scan(line, state);
            parts.Add(string.Concat(sc.Segments.Select(s => $"[{(s.Kind == SegmentKind.Code ? 'k' : s.Kind == SegmentKind.Comment ? 'c' : 's')}:{line.Substring(s.Start, s.Length)}]")));
        }

        return string.Join("|", parts);
    }

    [Fact]
    public void CSharpLineComment()
    {
        var cs = LanguageRegistry.Find("a.cs")!;
        Assert.Equal("[k:int x = 1; ][c://c]", Kinds(cs, "int x = 1; //c"));
    }

    [Fact]
    public void CommentMarkersInsideStringsAreCode()
    {
        var cs = LanguageRegistry.Find("a.cs")!;
        Assert.Equal("[k:var u = ][s:\"http://x\"][k:; ]", Kinds(cs, "var u = \"http://x\"; "));
        var sc = new LineScanner(cs);
        sc.Scan("var u = \"http://x\"; // real", LineScanner.NormalState);
        Assert.Contains(sc.Segments, s => s.Kind == SegmentKind.Comment);
        Assert.Contains(sc.Segments, s => s.Kind == SegmentKind.String);
    }

    [Fact]
    public void BlockCommentSpansLines()
    {
        var c = LanguageRegistry.Find("a.c")!;
        var result = Kinds(c, "int a; /* start", "middle", "end */ int b;");
        Assert.Equal("[k:int a; ][c:/* start]|[c:middle]|[c:end */][k: int b;]", result);
    }

    [Fact]
    public void BlockCommentKindsAreComment()
    {
        var c = LanguageRegistry.Find("a.c")!;
        var sc = new LineScanner(c);
        int st = sc.Scan("/* a", LineScanner.NormalState);
        Assert.NotEqual(LineScanner.NormalState, st);
        Assert.Equal(SegmentKind.Comment, sc.Segments[0].Kind);
        st = sc.Scan("b */ code();", st);
        Assert.Equal(LineScanner.NormalState, st);
        Assert.Equal(SegmentKind.Comment, sc.Segments[0].Kind);
        Assert.Equal(SegmentKind.Code, sc.Segments[1].Kind);
    }

    [Fact]
    public void PythonHashAndTripleQuotes()
    {
        var py = LanguageRegistry.Find("a.py")!;
        var sc = new LineScanner(py);
        int st = sc.Scan("x = \"\"\"doc # not a comment", LineScanner.NormalState);
        Assert.NotEqual(LineScanner.NormalState, st);
        Assert.DoesNotContain(sc.Segments, s => s.Kind == SegmentKind.Comment);
        st = sc.Scan("end\"\"\" # real comment", st);
        Assert.Equal(LineScanner.NormalState, st);
        Assert.Contains(sc.Segments, s => s.Kind == SegmentKind.Comment);
    }

    [Fact]
    public void SqlDoubledQuotes()
    {
        var sql = LanguageRegistry.Find("a.sql")!;
        var sc = new LineScanner(sql);
        sc.Scan("select 'it''s -- fine' -- comment", LineScanner.NormalState);
        var comments = sc.Segments.Where(s => s.Kind == SegmentKind.Comment).ToList();
        Assert.Single(comments);
        Assert.Equal(" -- comment".TrimStart(), "select 'it''s -- fine' -- comment".Substring(comments[0].Start, comments[0].Length));
    }

    [Fact]
    public void NestedBlockCommentsInRust()
    {
        var rs = LanguageRegistry.Find("a.rs")!;
        var sc = new LineScanner(rs);
        int st = sc.Scan("/* a /* b */ still comment", LineScanner.NormalState);
        Assert.NotEqual(LineScanner.NormalState, st);
        st = sc.Scan("*/ code", st);
        Assert.Equal(LineScanner.NormalState, st);
    }

    [Fact]
    public void BatchRemAndHtmlComments()
    {
        var bat = LanguageRegistry.Find("a.bat")!;
        var sc = new LineScanner(bat);
        sc.Scan("  REM hello", LineScanner.NormalState);
        Assert.Contains(sc.Segments, s => s.Kind == SegmentKind.Comment);

        var html = LanguageRegistry.Find("a.html")!;
        sc = new LineScanner(html);
        sc.Scan("<p>x</p><!-- note -->", LineScanner.NormalState);
        Assert.Contains(sc.Segments, s => s.Kind == SegmentKind.Comment);
    }

    [Fact]
    public void DetectsLanguagesByNameAndExtension()
    {
        Assert.Equal("csharp", LanguageRegistry.Find(@"C:\src\Program.cs")!.Id);
        Assert.Equal("make", LanguageRegistry.Find("Makefile")!.Id);
        Assert.Equal("docker", LanguageRegistry.Find("Dockerfile")!.Id);
        Assert.Equal("csharp", LanguageRegistry.Find("Program.cs.orig")!.Id);
        Assert.Null(LanguageRegistry.Find("image.png"));
    }
}
