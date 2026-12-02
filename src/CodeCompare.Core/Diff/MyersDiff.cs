namespace CodeCompare.Core.Diff;

/// <summary>
/// A contiguous change: <see cref="DeletedA"/> items of sequence A starting at <see cref="StartA"/>
/// were replaced by <see cref="InsertedB"/> items of sequence B starting at <see cref="StartB"/>.
/// </summary>
public readonly record struct DiffBlock(int StartA, int DeletedA, int StartB, int InsertedB);

public sealed class DiffResult
{
    public DiffResult(List<DiffBlock> blocks, bool approximated)
    {
        Blocks = blocks;
        Approximated = approximated;
    }

    public List<DiffBlock> Blocks { get; }

    /// <summary>True when the edit distance exceeded the cost limit and some regions were reported as fully replaced.</summary>
    public bool Approximated { get; }
}

/// <summary>
/// Linear-space implementation of Myers' O(ND) diff algorithm (shortest middle snake, divide and conquer).
/// Works on arrays of integers (interned line / token identifiers), so comparisons are O(1).
/// Common prefix and suffix are skipped first, which makes the typical "almost equal" case very fast
/// even for files with millions of lines.
/// </summary>
public static class MyersDiff
{
    public const int DefaultMaxCost = 6000;

    public static DiffResult Compute(int[] a, int[] b, int maxCost = DefaultMaxCost, CancellationToken ct = default)
    {
        int n = a.Length, m = b.Length;

        int prefix = 0;
        while (prefix < n && prefix < m && a[prefix] == b[prefix]) prefix++;
        int suffix = 0;
        while (suffix < n - prefix && suffix < m - prefix && a[n - 1 - suffix] == b[m - 1 - suffix]) suffix++;

        int lowerA = prefix, upperA = n - suffix;
        int lowerB = prefix, upperB = m - suffix;

        var modA = new bool[n];
        var modB = new bool[m];
        bool approximated = false;

        if (lowerA == upperA)
        {
            for (int i = lowerB; i < upperB; i++) modB[i] = true;
        }
        else if (lowerB == upperB)
        {
            for (int i = lowerA; i < upperA; i++) modA[i] = true;
        }
        else
        {
            int max = ((upperA - lowerA) + (upperB - lowerB)) / 2 + 4;
            var down = new int[2 * max + 2];
            var up = new int[2 * max + 2];
            var ctx = new Context(a, b, modA, modB, down, up, max, Math.Max(16, maxCost), ct);
            Lcs(ctx, lowerA, upperA, lowerB, upperB);
            approximated = ctx.Approximated;
        }

        return new DiffResult(BuildBlocks(modA, modB), approximated);
    }

    private sealed class Context
    {
        public Context(int[] a, int[] b, bool[] modA, bool[] modB, int[] down, int[] up, int max, int maxCost, CancellationToken ct)
        {
            A = a; B = b; ModA = modA; ModB = modB; Down = down; Up = up; Max = max; MaxCost = maxCost; Ct = ct;
        }

        public readonly int[] A, B, Down, Up;
        public readonly bool[] ModA, ModB;
        public readonly int Max, MaxCost;
        public readonly CancellationToken Ct;
        public bool Approximated;
    }

    private static void Lcs(Context c, int lowerA, int upperA, int lowerB, int upperB)
    {
        c.Ct.ThrowIfCancellationRequested();
        var a = c.A;
        var b = c.B;

        while (lowerA < upperA && lowerB < upperB && a[lowerA] == b[lowerB]) { lowerA++; lowerB++; }
        while (lowerA < upperA && lowerB < upperB && a[upperA - 1] == b[upperB - 1]) { upperA--; upperB--; }

        if (lowerA == upperA)
        {
            while (lowerB < upperB) c.ModB[lowerB++] = true;
        }
        else if (lowerB == upperB)
        {
            while (lowerA < upperA) c.ModA[lowerA++] = true;
        }
        else
        {
            if (!ShortestMiddleSnake(c, lowerA, upperA, lowerB, upperB, out int x, out int y))
            {
                // Too expensive: report the whole remaining region as replaced.
                c.Approximated = true;
                for (int i = lowerA; i < upperA; i++) c.ModA[i] = true;
                for (int j = lowerB; j < upperB; j++) c.ModB[j] = true;
                return;
            }

            Lcs(c, lowerA, x, lowerB, y);
            Lcs(c, x, upperA, y, upperB);
        }
    }

    private static bool ShortestMiddleSnake(Context c, int lowerA, int upperA, int lowerB, int upperB, out int mx, out int my)
    {
        var a = c.A;
        var b = c.B;
        var downVector = c.Down;
        var upVector = c.Up;
        int max = c.Max;

        int downK = lowerA - lowerB;
        int upK = upperA - upperB;
        int delta = (upperA - lowerA) - (upperB - lowerB);
        bool oddDelta = (delta & 1) != 0;

        int downOffset = max - downK;
        int upOffset = max - upK;
        int maxD = ((upperA - lowerA + upperB - lowerB) / 2) + 1;

        downVector[downOffset + downK + 1] = lowerA;
        upVector[upOffset + upK - 1] = upperA;

        for (int d = 0; d <= maxD; d++)
        {
            if (d > c.MaxCost)
            {
                mx = my = 0;
                return false;
            }

            if ((d & 255) == 0) c.Ct.ThrowIfCancellationRequested();

            // Forward path
            for (int k = downK - d; k <= downK + d; k += 2)
            {
                int x;
                if (k == downK - d)
                {
                    x = downVector[downOffset + k + 1];
                }
                else
                {
                    x = downVector[downOffset + k - 1] + 1;
                    if (k < downK + d && downVector[downOffset + k + 1] >= x)
                        x = downVector[downOffset + k + 1];
                }

                int y = x - k;
                while (x < upperA && y < upperB && a[x] == b[y]) { x++; y++; }
                downVector[downOffset + k] = x;

                if (oddDelta && upK - d < k && k < upK + d)
                {
                    if (upVector[upOffset + k] <= downVector[downOffset + k])
                    {
                        mx = downVector[downOffset + k];
                        my = mx - k;
                        return true;
                    }
                }
            }

            // Reverse path
            for (int k = upK - d; k <= upK + d; k += 2)
            {
                int x;
                if (k == upK + d)
                {
                    x = upVector[upOffset + k - 1];
                }
                else
                {
                    x = upVector[upOffset + k + 1] - 1;
                    if (k > upK - d && upVector[upOffset + k - 1] < x)
                        x = upVector[upOffset + k - 1];
                }

                int y = x - k;
                while (x > lowerA && y > lowerB && a[x - 1] == b[y - 1]) { x--; y--; }
                upVector[upOffset + k] = x;

                if (!oddDelta && downK - d <= k && k <= downK + d)
                {
                    if (upVector[upOffset + k] <= downVector[downOffset + k])
                    {
                        mx = downVector[downOffset + k];
                        my = mx - k;
                        return true;
                    }
                }
            }
        }

        mx = my = 0;
        return false;
    }

    private static List<DiffBlock> BuildBlocks(bool[] modA, bool[] modB)
    {
        var blocks = new List<DiffBlock>();
        int n = modA.Length, m = modB.Length;
        int la = 0, lb = 0;

        while (la < n || lb < m)
        {
            if (la < n && lb < m && !modA[la] && !modB[lb])
            {
                la++;
                lb++;
                continue;
            }

            int startA = la, startB = lb;
            while (la < n && (lb >= m || modA[la])) la++;
            while (lb < m && (la >= n || modB[lb])) lb++;

            if (la == startA && lb == startB)
            {
                // Defensive: should never happen when the invariants hold.
                la++;
                lb++;
                continue;
            }

            blocks.Add(new DiffBlock(startA, la - startA, startB, lb - startB));
        }

        return blocks;
    }
}
