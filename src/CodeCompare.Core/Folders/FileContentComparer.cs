using System.Buffers;
using CodeCompare.Core.Text;

namespace CodeCompare.Core.Folders;

/// <summary>Streaming file comparisons that never load whole files in memory.</summary>
public static class FileContentComparer
{
    private const int BufferSize = 128 * 1024;

    /// <summary>Byte for byte comparison with early exit on the first difference.</summary>
    public static bool BytesEqual(string pathA, string pathB, CancellationToken ct = default, Action<long>? bytesRead = null)
    {
        using var a = Open(pathA);
        using var b = Open(pathB);
        if (a.Length != b.Length) return false;

        var bufA = ArrayPool<byte>.Shared.Rent(BufferSize);
        var bufB = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int ra = ReadFully(a, bufA);
                int rb = ReadFully(b, bufB);
                bytesRead?.Invoke(ra + rb);
                if (ra != rb) return false;
                if (ra == 0) return true;
                if (!bufA.AsSpan(0, ra).SequenceEqual(bufB.AsSpan(0, rb))) return false;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bufA);
            ArrayPool<byte>.Shared.Return(bufB);
        }
    }

    /// <summary>
    /// Analyses two files that differ at byte level: Equivalent (only ignorable differences),
    /// CommentsOnly, or Different.
    /// </summary>
    public static CompareStatus CompareText(string pathA, string pathB, LanguageDefinition? language, TextCompareOptions options, CancellationToken ct = default)
    {
        if (EncodingDetector.LooksBinary(pathA) || EncodingDetector.LooksBinary(pathB))
            return CompareStatus.Different;

        switch (options.Scope)
        {
            case CompareScope.CodeOnly:
                return TextEqual(pathA, pathB, language, options, ct) ? CompareStatus.Equivalent : CompareStatus.Different;

            case CompareScope.CommentsOnly:
                return TextEqual(pathA, pathB, language, options, ct) ? CompareStatus.Equivalent : CompareStatus.Different;
        }

        // 1) Same text once whitespace / case / blank line options are applied?
        if (TextEqual(pathA, pathB, language, options, ct)) return CompareStatus.Equivalent;

        // 2) Same code, different comments?
        if (language is { HasComments: true })
        {
            var codeOnly = options.Clone();
            codeOnly.Scope = CompareScope.CodeOnly;
            if (TextEqual(pathA, pathB, language, codeOnly, ct)) return CompareStatus.CommentsOnly;
        }

        return CompareStatus.Different;
    }

    /// <summary>Compares two text files line by line using normalized keys, streaming from disk.</summary>
    public static bool TextEqual(string pathA, string pathB, LanguageDefinition? language, TextCompareOptions options, CancellationToken ct = default)
    {
        using var ra = OpenReader(pathA);
        using var rb = OpenReader(pathB);
        var ka = new LineKeyBuilder(language, options);
        var kb = new LineKeyBuilder(language, options);

        int n = 0;
        while (true)
        {
            if ((++n & 0x3FFF) == 0) ct.ThrowIfCancellationRequested();

            string? a = NextKey(ra, ka);
            string? b = NextKey(rb, kb);
            if (a is null || b is null) return a is null && b is null;
            if (!string.Equals(a, b, StringComparison.Ordinal)) return false;
        }
    }

    private static string? NextKey(StreamReader reader, LineKeyBuilder builder)
    {
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var key = builder.Next(line);
            if (key is not null) return key;
        }

        return null;
    }

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);

    private static StreamReader OpenReader(string path)
    {
        var fs = Open(path);
        try
        {
            var sample = new byte[Math.Min(65536, (int)Math.Min(fs.Length, 65536))];
            int read = ReadFully(fs, sample);
            fs.Position = 0;
            var (encoding, _) = EncodingDetector.Detect(sample.AsSpan(0, read), fs.Length <= read);
            return new StreamReader(fs, encoding, detectEncodingFromByteOrderMarks: true, BufferSize);
        }
        catch
        {
            fs.Dispose();
            throw;
        }
    }

    private static int ReadFully(Stream stream, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = stream.Read(buffer, total, buffer.Length - total);
            if (n == 0) break;
            total += n;
        }

        return total;
    }
}
