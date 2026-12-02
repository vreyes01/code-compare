using CodeCompare.Core.Diff;

namespace CodeCompare.Tests;

public class MyersDiffTests
{
    private static string Apply(int[] a, int[] b, DiffResult diff)
    {
        // Rebuild B from A and the blocks: equal runs are copied from A, changed regions come from B.
        var result = new List<int>();
        int ia = 0;
        foreach (var blk in diff.Blocks)
        {
            while (ia < blk.StartA) result.Add(a[ia++]);
            ia += blk.DeletedA;
            for (int j = 0; j < blk.InsertedB; j++) result.Add(b[blk.StartB + j]);
        }

        while (ia < a.Length) result.Add(a[ia++]);
        return string.Join(",", result);
    }

    [Fact]
    public void IdenticalSequencesHaveNoBlocks()
    {
        var a = new[] { 1, 2, 3, 4 };
        Assert.Empty(MyersDiff.Compute(a, (int[])a.Clone()).Blocks);
    }

    [Fact]
    public void EmptyInputs()
    {
        Assert.Empty(MyersDiff.Compute(Array.Empty<int>(), Array.Empty<int>()).Blocks);
        var d = MyersDiff.Compute(Array.Empty<int>(), new[] { 1, 2 });
        Assert.Single(d.Blocks);
        Assert.Equal(new DiffBlock(0, 0, 0, 2), d.Blocks[0]);
        d = MyersDiff.Compute(new[] { 1, 2 }, Array.Empty<int>());
        Assert.Equal(new DiffBlock(0, 2, 0, 0), d.Blocks[0]);
    }

    [Fact]
    public void SingleLineReplaced()
    {
        var d = MyersDiff.Compute(new[] { 1, 2, 3 }, new[] { 1, 9, 3 });
        Assert.Single(d.Blocks);
        Assert.Equal(new DiffBlock(1, 1, 1, 1), d.Blocks[0]);
    }

    [Fact]
    public void RandomSequencesReconstructTarget()
    {
        var rnd = new Random(1234);
        for (int iter = 0; iter < 400; iter++)
        {
            int n = rnd.Next(0, 60), m = rnd.Next(0, 60);
            int alphabet = rnd.Next(2, 8);
            var a = Enumerable.Range(0, n).Select(_ => rnd.Next(alphabet)).ToArray();
            var b = Enumerable.Range(0, m).Select(_ => rnd.Next(alphabet)).ToArray();
            var diff = MyersDiff.Compute(a, b);
            Assert.Equal(string.Join(",", b), Apply(a, b, diff));
        }
    }

    [Fact]
    public void IsMinimalOnKnownCase()
    {
        // ABCABBA -> CBABAC has edit distance 5 (Myers' paper example).
        int[] a = "ABCABBA".Select(c => (int)c).ToArray();
        int[] b = "CBABAC".Select(c => (int)c).ToArray();
        var diff = MyersDiff.Compute(a, b);
        int cost = diff.Blocks.Sum(x => x.DeletedA + x.InsertedB);
        Assert.Equal(5, cost);
    }

    [Fact]
    public void LargeFileWithFewChangesIsFast()
    {
        int n = 1_000_000;
        var a = Enumerable.Range(0, n).ToArray();
        var b = (int[])a.Clone();
        b[10] = -1;
        b[500_000] = -2;
        b[999_990] = -3;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var diff = MyersDiff.Compute(a, b);
        sw.Stop();
        Assert.Equal(3, diff.Blocks.Count);
        Assert.True(sw.ElapsedMilliseconds < 3000, $"took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void CostLimitFallsBackToReplacement()
    {
        var a = Enumerable.Range(0, 5000).ToArray();
        var b = Enumerable.Range(10_000, 5000).ToArray();
        var diff = MyersDiff.Compute(a, b, maxCost: 50);
        Assert.Equal(string.Join(",", b), Apply(a, b, diff));
    }
}
