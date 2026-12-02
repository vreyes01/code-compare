using System.Text;

namespace CodeCompare.Core.Text;

/// <summary>Exports a <see cref="TextDiffResult"/> as a standard unified diff (patch) text.</summary>
public static class UnifiedDiffWriter
{
    public static string Write(TextDiffResult result, string leftName, string rightName, int context = 3)
    {
        var sb = new StringBuilder();
        if (result.Blocks.Count == 0) return string.Empty;

        sb.Append("--- ").Append(leftName).Append('\n');
        sb.Append("+++ ").Append(rightName).Append('\n');

        var rows = result.Rows;
        int bi = 0;
        while (bi < result.Blocks.Count)
        {
            // Group blocks whose context windows overlap into one hunk.
            int hunkStartRow = Math.Max(0, result.Blocks[bi].FirstRow - context);
            int endBlock = bi;
            int hunkEndRow = Math.Min(rows.Length, result.Blocks[bi].FirstRow + result.Blocks[bi].RowCount + context);
            while (endBlock + 1 < result.Blocks.Count && result.Blocks[endBlock + 1].FirstRow - context <= hunkEndRow)
            {
                endBlock++;
                hunkEndRow = Math.Min(rows.Length, result.Blocks[endBlock].FirstRow + result.Blocks[endBlock].RowCount + context);
            }

            WriteHunk(sb, result, hunkStartRow, hunkEndRow);
            bi = endBlock + 1;
        }

        return sb.ToString();
    }

    private static void WriteHunk(StringBuilder sb, TextDiffResult r, int startRow, int endRow)
    {
        var body = new StringBuilder();
        int oldStart = -1, newStart = -1, oldCount = 0, newCount = 0;

        int i = startRow;
        while (i < endRow)
        {
            var row = r.Rows[i];
            if (!row.IsChange)
            {
                if (row.Left >= 0 && row.Right >= 0)
                {
                    if (oldStart < 0) oldStart = row.Left;
                    if (newStart < 0) newStart = row.Right;
                    body.Append(' ').Append(r.LeftLines[row.Left]).Append('\n');
                    oldCount++;
                    newCount++;
                }

                i++;
                continue;
            }

            // A run of changed rows: all removals first, then all additions.
            int runEnd = i;
            while (runEnd < endRow && r.Rows[runEnd].IsChange) runEnd++;

            for (int k = i; k < runEnd; k++)
            {
                int l = r.Rows[k].Left;
                if (l < 0) continue;
                if (oldStart < 0) oldStart = l;
                body.Append('-').Append(r.LeftLines[l]).Append('\n');
                oldCount++;
            }

            for (int k = i; k < runEnd; k++)
            {
                int rr = r.Rows[k].Right;
                if (rr < 0) continue;
                if (newStart < 0) newStart = rr;
                body.Append('+').Append(r.RightLines[rr]).Append('\n');
                newCount++;
            }

            i = runEnd;
        }

        if (oldStart < 0) oldStart = FirstLeftAfter(r, startRow);
        if (newStart < 0) newStart = FirstRightAfter(r, startRow);

        sb.Append("@@ -").Append(Range(oldStart, oldCount)).Append(" +").Append(Range(newStart, newCount)).Append(" @@\n");
        sb.Append(body);
    }

    private static string Range(int zeroBasedStart, int count) =>
        count == 0 ? $"{zeroBasedStart},0" : count == 1 ? $"{zeroBasedStart + 1}" : $"{zeroBasedStart + 1},{count}";

    private static int FirstLeftAfter(TextDiffResult r, int row)
    {
        for (int i = row; i < r.Rows.Length; i++)
            if (r.Rows[i].Left >= 0) return r.Rows[i].Left;
        return r.LeftLines.Length;
    }

    private static int FirstRightAfter(TextDiffResult r, int row)
    {
        for (int i = row; i < r.Rows.Length; i++)
            if (r.Rows[i].Right >= 0) return r.Rows[i].Right;
        return r.RightLines.Length;
    }
}
