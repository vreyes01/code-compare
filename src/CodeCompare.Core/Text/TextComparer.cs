using System.Text;
using CodeCompare.Core.Diff;

namespace CodeCompare.Core.Text;

/// <summary>Compares two text documents line by line and classifies every change as code or comment.</summary>
public static class TextComparer
{
    /// <summary>Replace blocks smaller than this (rows x rows) are aligned by line similarity.</summary>
    private const int AlignmentBudget = 40_000;
    private const double SimilarityThreshold = 0.34;

    public static LanguageDefinition? ResolveLanguage(TextDocument left, TextDocument right, TextCompareOptions options)
    {
        if (!string.IsNullOrEmpty(options.LanguageId))
            return LanguageRegistry.GetById(options.LanguageId);

        return LanguageRegistry.Find(right.Name) ?? LanguageRegistry.Find(left.Name);
    }

    public static TextDiffResult Compare(
        TextDocument left, TextDocument right, TextCompareOptions options,
        LanguageDefinition? language = null, CancellationToken ct = default)
    {
        language ??= ResolveLanguage(left, right, options);

        string?[] keysA = null!, keysB = null!;
        int[] statesA = null!, statesB = null!;

        var taskB = Task.Run(() => BuildKeys(right.Lines, language, options, ct), ct);
        (keysA, statesA) = BuildKeys(left.Lines, language, options, ct);
        (keysB, statesB) = taskB.GetAwaiter().GetResult();

        var interned = new Dictionary<string, int>(Math.Max(1024, Math.Min(left.Lines.Length, 1 << 20)), StringComparer.Ordinal);
        Prepare(keysA, interned, out int[] idsA, out int[]? mapA);
        Prepare(keysB, interned, out int[] idsB, out int[]? mapB);
        keysA = null!;
        keysB = null!;

        var diff = MyersDiff.Compute(idsA, idsB, options.MaxDiffCost, ct);

        var rows = BuildRows(left, right, statesA, statesB, idsA.Length, idsB.Length, mapA, mapB, diff, language, options, ct);
        var blocks = new List<ChangeBlock>();
        var stats = Summarize(rows, blocks);
        stats.Approximated = diff.Approximated;

        return new TextDiffResult(left.Lines, right.Lines, statesA, statesB, rows, blocks, stats, language, options);
    }

    private static (string?[] Keys, int[] States) BuildKeys(string[] lines, LanguageDefinition? language, TextCompareOptions options, CancellationToken ct)
    {
        var builder = new LineKeyBuilder(language, options);
        var keys = new string?[lines.Length];
        var states = new int[lines.Length];
        for (int i = 0; i < lines.Length; i++)
        {
            if ((i & 0x3FFF) == 0) ct.ThrowIfCancellationRequested();
            states[i] = builder.State;
            keys[i] = builder.Next(lines[i]);
        }

        return (keys, states);
    }

    private static void Prepare(string?[] keys, Dictionary<string, int> interned, out int[] ids, out int[]? map)
    {
        int kept = 0;
        foreach (var k in keys)
        {
            if (k is not null) kept++;
        }

        bool filtered = kept != keys.Length;
        ids = new int[kept];
        map = filtered ? new int[kept] : null;

        int o = 0;
        for (int i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            if (key is null) continue;

            if (!interned.TryGetValue(key, out int id))
            {
                id = interned.Count;
                interned.Add(key, id);
            }

            ids[o] = id;
            if (map is not null) map[o] = i;
            o++;
        }
    }

    private static DiffRow[] BuildRows(
        TextDocument left, TextDocument right, int[] statesA, int[] statesB,
        int filteredA, int filteredB, int[]? mapA, int[]? mapB, DiffResult diff,
        LanguageDefinition? language, TextCompareOptions options, CancellationToken ct)
    {
        int nA = left.Lines.Length, nB = right.Lines.Length;
        var rows = new List<DiffRow>(Math.Max(nA, nB) + 16);
        var classifier = new Classifier(left.Lines, right.Lines, statesA, statesB, language, options);

        int curA = 0, curB = 0;
        int fa = 0, fb = 0;

        int OrigA(int f) => mapA is null ? f : mapA[f];
        int OrigB(int f) => mapB is null ? f : mapB[f];

        void EmitSkipped(int untilA, int untilB)
        {
            while (curA < untilA || curB < untilB)
            {
                int l = curA < untilA ? curA++ : -1;
                int r = curB < untilB ? curB++ : -1;
                rows.Add(new DiffRow { Left = l, Right = r, Kind = l >= 0 && r >= 0 ? RowKind.Equal : RowKind.Ignored, Block = -1 });
            }
        }

        void EmitEqual(int count)
        {
            for (int t = 0; t < count; t++)
            {
                EmitSkipped(OrigA(fa + t), OrigB(fb + t));
                rows.Add(new DiffRow { Left = curA++, Right = curB++, Kind = RowKind.Equal, Block = -1 });
            }

            fa += count;
            fb += count;
        }

        int counter = 0;
        foreach (var blk in diff.Blocks)
        {
            if ((++counter & 0xFFF) == 0) ct.ThrowIfCancellationRequested();

            EmitEqual(blk.StartA - fa);

            int untilA = blk.DeletedA > 0 ? OrigA(fa) : curA;
            int untilB = blk.InsertedB > 0 ? OrigB(fb) : curB;
            EmitSkipped(untilA, untilB);

            int leftEnd = blk.DeletedA > 0 ? OrigA(fa + blk.DeletedA - 1) + 1 : curA;
            int rightEnd = blk.InsertedB > 0 ? OrigB(fb + blk.InsertedB - 1) + 1 : curB;

            EmitBlock(rows, classifier, curA, leftEnd, curB, rightEnd);
            curA = leftEnd;
            curB = rightEnd;
            fa += blk.DeletedA;
            fb += blk.InsertedB;
        }

        EmitEqual(filteredA - fa);
        EmitSkipped(nA, nB);

        return rows.ToArray();
    }

    private static void EmitBlock(List<DiffRow> rows, Classifier cls, int a0, int a1, int b0, int b1)
    {
        int nL = a1 - a0, nR = b1 - b0;

        if (nL == 0 || nR == 0)
        {
            for (int i = a0; i < a1; i++)
                rows.Add(new DiffRow { Left = i, Right = -1, Kind = RowKind.Removed, Category = cls.CategoryOfLeft(i), Block = -1 });
            for (int j = b0; j < b1; j++)
                rows.Add(new DiffRow { Left = -1, Right = j, Kind = RowKind.Added, Category = cls.CategoryOfRight(j), Block = -1 });
            return;
        }

        if (nL == nR || (long)nL * nR > AlignmentBudget)
        {
            int common = Math.Min(nL, nR);
            for (int k = 0; k < common; k++)
                rows.Add(new DiffRow { Left = a0 + k, Right = b0 + k, Kind = RowKind.Modified, Category = cls.CategoryOfPair(a0 + k, b0 + k), Block = -1 });
            for (int i = a0 + common; i < a1; i++)
                rows.Add(new DiffRow { Left = i, Right = -1, Kind = RowKind.Removed, Category = cls.CategoryOfLeft(i), Block = -1 });
            for (int j = b0 + common; j < b1; j++)
                rows.Add(new DiffRow { Left = -1, Right = j, Kind = RowKind.Added, Category = cls.CategoryOfRight(j), Block = -1 });
            return;
        }

        AlignBySimilarity(rows, cls, a0, a1, b0, b1);
    }

    /// <summary>
    /// Aligns two uneven groups of replaced lines so that similar lines end up on the same row
    /// (small dynamic-programming pass, bounded by <see cref="AlignmentBudget"/>).
    /// </summary>
    private static void AlignBySimilarity(List<DiffRow> rows, Classifier cls, int a0, int a1, int b0, int b1)
    {
        int n = a1 - a0, m = b1 - b0;
        var ta = new Dictionary<string, int>[n];
        var tb = new Dictionary<string, int>[m];
        var na = new int[n];
        var nb = new int[m];
        for (int i = 0; i < n; i++) ta[i] = Words(cls.Left[a0 + i], out na[i]);
        for (int j = 0; j < m; j++) tb[j] = Words(cls.Right[b0 + j], out nb[j]);

        var sim = new float[n, m];
        var score = new float[n + 1, m + 1];
        for (int i = 1; i <= n; i++)
        {
            for (int j = 1; j <= m; j++)
            {
                float s = Similarity(ta[i - 1], na[i - 1], tb[j - 1], nb[j - 1]);
                sim[i - 1, j - 1] = s;
                float best = Math.Max(score[i - 1, j], score[i, j - 1]);
                if (s >= SimilarityThreshold) best = Math.Max(best, score[i - 1, j - 1] + s);
                score[i, j] = best;
            }
        }

        var ops = new List<(int L, int R)>(n + m);
        int x = n, y = m;
        while (x > 0 || y > 0)
        {
            if (x > 0 && y > 0 && sim[x - 1, y - 1] >= SimilarityThreshold &&
                Math.Abs(score[x, y] - (score[x - 1, y - 1] + sim[x - 1, y - 1])) < 1e-4f)
            {
                ops.Add((x - 1, y - 1));
                x--;
                y--;
            }
            else if (x > 0 && (y == 0 || Math.Abs(score[x, y] - score[x - 1, y]) < 1e-4f))
            {
                ops.Add((x - 1, -1));
                x--;
            }
            else
            {
                ops.Add((-1, y - 1));
                y--;
            }
        }

        ops.Reverse();
        foreach (var (l, r) in ops)
        {
            if (l >= 0 && r >= 0)
                rows.Add(new DiffRow { Left = a0 + l, Right = b0 + r, Kind = RowKind.Modified, Category = cls.CategoryOfPair(a0 + l, b0 + r), Block = -1 });
            else if (l >= 0)
                rows.Add(new DiffRow { Left = a0 + l, Right = -1, Kind = RowKind.Removed, Category = cls.CategoryOfLeft(a0 + l), Block = -1 });
            else
                rows.Add(new DiffRow { Left = -1, Right = b0 + r, Kind = RowKind.Added, Category = cls.CategoryOfRight(b0 + r), Block = -1 });
        }
    }

    private static Dictionary<string, int> Words(string line, out int total)
    {
        var d = new Dictionary<string, int>(StringComparer.Ordinal);
        total = 0;
        int i = 0;
        while (i < line.Length)
        {
            if (char.IsLetterOrDigit(line[i]) || line[i] == '_')
            {
                int s = i;
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
                string w = line.Substring(s, i - s);
                d[w] = d.TryGetValue(w, out int c) ? c + 1 : 1;
                total++;
            }
            else
            {
                i++;
            }
        }

        if (total == 0)
        {
            string t = line.Trim();
            if (t.Length > 0)
            {
                d[t] = 1;
                total = 1;
            }
        }

        return d;
    }

    private static float Similarity(Dictionary<string, int> a, int totalA, Dictionary<string, int> b, int totalB)
    {
        if (totalA == 0 && totalB == 0) return 1f;
        if (totalA == 0 || totalB == 0) return 0f;

        var (small, large) = a.Count <= b.Count ? (a, b) : (b, a);
        int common = 0;
        foreach (var (word, count) in small)
        {
            if (large.TryGetValue(word, out int other)) common += Math.Min(count, other);
        }

        return 2f * common / (totalA + totalB);
    }

    private static DiffStats Summarize(DiffRow[] rows, List<ChangeBlock> blocks)
    {
        var stats = new DiffStats();
        int nextLeft = 0, nextRight = 0;

        int i = 0;
        while (i < rows.Length)
        {
            if (!rows[i].IsChange)
            {
                if (rows[i].Left >= 0) nextLeft = rows[i].Left + 1;
                if (rows[i].Right >= 0) nextRight = rows[i].Right + 1;
                i++;
                continue;
            }

            int first = i;
            int startL = nextLeft, startR = nextRight;
            bool hasCode = false, hasComment = false;
            int blockIndex = blocks.Count;

            while (i < rows.Length && rows[i].IsChange)
            {
                ref var row = ref rows[i];
                row.Block = blockIndex;
                if (row.Left >= 0) nextLeft = row.Left + 1;
                if (row.Right >= 0) nextRight = row.Right + 1;

                switch (row.Kind)
                {
                    case RowKind.Added: stats.LinesAdded++; break;
                    case RowKind.Removed: stats.LinesRemoved++; break;
                    case RowKind.Modified: stats.LinesModified++; break;
                }

                if (row.Category is ChangeCategory.Code or ChangeCategory.Mixed or ChangeCategory.None)
                {
                    hasCode = true;
                    stats.CodeLines++;
                }

                if (row.Category is ChangeCategory.Comment or ChangeCategory.Mixed)
                {
                    hasComment = true;
                    stats.CommentLines++;
                }

                i++;
            }

            var category = hasCode && hasComment ? ChangeCategory.Mixed : hasComment ? ChangeCategory.Comment : ChangeCategory.Code;
            switch (category)
            {
                case ChangeCategory.Code: stats.CodeBlocks++; break;
                case ChangeCategory.Comment: stats.CommentBlocks++; break;
                default: stats.MixedBlocks++; break;
            }

            blocks.Add(new ChangeBlock
            {
                FirstRow = first,
                RowCount = i - first,
                LeftStart = startL,
                LeftCount = nextLeft - startL,
                RightStart = startR,
                RightCount = nextRight - startR,
                Category = category,
            });
        }

        stats.Blocks = blocks.Count;
        return stats;
    }

    /// <summary>Decides whether a changed line is a code change or a comment change.</summary>
    private sealed class Classifier
    {
        private readonly int[] _statesA, _statesB;
        private readonly LineScanner _scannerA, _scannerB;
        private readonly TextCompareOptions _options;
        private readonly StringBuilder _code = new(), _comment = new();

        public Classifier(string[] left, string[] right, int[] statesA, int[] statesB, LanguageDefinition? language, TextCompareOptions options)
        {
            Left = left;
            Right = right;
            _statesA = statesA;
            _statesB = statesB;
            _scannerA = new LineScanner(language);
            _scannerB = new LineScanner(language);
            _options = options;
        }

        public string[] Left { get; }
        public string[] Right { get; }

        public ChangeCategory CategoryOfLeft(int i) => OfSingle(Left[i], _statesA[i], _scannerA);
        public ChangeCategory CategoryOfRight(int j) => OfSingle(Right[j], _statesB[j], _scannerB);

        private ChangeCategory OfSingle(string line, int state, LineScanner scanner)
        {
            if (_options.Scope == CompareScope.CodeOnly) return ChangeCategory.Code;
            if (_options.Scope == CompareScope.CommentsOnly) return ChangeCategory.Comment;
            if (!scanner.IsActive || line.Length == 0) return ChangeCategory.Code;

            scanner.Scan(line, state);
            bool hasCode = false, hasComment = false;
            foreach (var s in scanner.Segments)
            {
                if (s.Kind == SegmentKind.Comment)
                {
                    hasComment = true;
                }
                else if (!hasCode)
                {
                    for (int k = s.Start; k < s.End; k++)
                    {
                        if (!char.IsWhiteSpace(line[k])) { hasCode = true; break; }
                    }
                }
            }

            if (hasCode) return ChangeCategory.Code;
            return hasComment ? ChangeCategory.Comment : ChangeCategory.Code;
        }

        public ChangeCategory CategoryOfPair(int i, int j)
        {
            if (_options.Scope == CompareScope.CodeOnly) return ChangeCategory.Code;
            if (_options.Scope == CompareScope.CommentsOnly) return ChangeCategory.Comment;
            if (!_scannerA.IsActive) return ChangeCategory.Code;

            Split(Left[i], _statesA[i], _scannerA, out string codeA, out string commentA);
            Split(Right[j], _statesB[j], _scannerB, out string codeB, out string commentB);

            bool codeEqual = LineKeyBuilder.NormalizeText(codeA, _options) == LineKeyBuilder.NormalizeText(codeB, _options);
            bool commentEqual = LineKeyBuilder.NormalizeText(commentA, _options) == LineKeyBuilder.NormalizeText(commentB, _options);

            if (!codeEqual && !commentEqual) return ChangeCategory.Mixed;
            if (!commentEqual) return ChangeCategory.Comment;
            return ChangeCategory.Code;
        }

        private void Split(string line, int state, LineScanner scanner, out string code, out string comment)
        {
            scanner.Scan(line, state);
            _code.Clear();
            _comment.Clear();
            foreach (var s in scanner.Segments)
            {
                if (s.Kind == SegmentKind.Comment) _comment.Append(line, s.Start, s.Length);
                else _code.Append(line, s.Start, s.Length);
            }

            code = _code.ToString().TrimEnd();
            comment = _comment.ToString();
        }
    }
}
