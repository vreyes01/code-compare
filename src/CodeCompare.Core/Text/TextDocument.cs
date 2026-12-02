using System.Text;

namespace CodeCompare.Core.Text;

public sealed class BinaryFileException : IOException
{
    public BinaryFileException(string path) : base($"'{path}' parece ser un archivo binario.") { }
}

public sealed class FileTooLargeException : IOException
{
    public FileTooLargeException(string path, long size, long limit)
        : base($"'{path}' ({size / (1024 * 1024)} MB) supera el límite de {limit / (1024 * 1024)} MB.") { }
}

/// <summary>Detects the text encoding of a file with a cheap heuristic (BOM, strict UTF-8, otherwise Windows-1252).</summary>
public static class EncodingDetector
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static Encoding? _ansi;

    public static Encoding Ansi
    {
        get
        {
            if (_ansi is not null) return _ansi;
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                _ansi = Encoding.GetEncoding(1252);
            }
            catch
            {
                _ansi = Encoding.Latin1;
            }

            return _ansi;
        }
    }

    /// <summary>Returns the encoding and the BOM length (0 when there is no BOM).</summary>
    public static (Encoding Encoding, int BomLength) Detect(ReadOnlySpan<byte> sample, bool sampleIsComplete)
    {
        if (sample.Length >= 3 && sample[0] == 0xEF && sample[1] == 0xBB && sample[2] == 0xBF)
            return (new UTF8Encoding(true), 3);
        if (sample.Length >= 4 && sample[0] == 0xFF && sample[1] == 0xFE && sample[2] == 0 && sample[3] == 0)
            return (new UTF32Encoding(false, true), 4);
        if (sample.Length >= 2 && sample[0] == 0xFF && sample[1] == 0xFE)
            return (new UnicodeEncoding(false, true), 2);
        if (sample.Length >= 2 && sample[0] == 0xFE && sample[1] == 0xFF)
            return (new UnicodeEncoding(true, true), 2);

        if (IsValidUtf8(sample, sampleIsComplete))
            return (new UTF8Encoding(false), 0);

        return (Ansi, 0);
    }

    private static bool IsValidUtf8(ReadOnlySpan<byte> data, bool complete)
    {
        if (System.Text.Unicode.Utf8.IsValid(data)) return true;
        if (complete) return false;

        // The sample may end in the middle of a multi-byte sequence.
        for (int cut = 1; cut <= 3 && cut < data.Length; cut++)
        {
            if (System.Text.Unicode.Utf8.IsValid(data[..^cut])) return true;
        }

        return false;
    }

    /// <summary>True when the data looks binary (contains NUL bytes and is not UTF-16/32).</summary>
    public static bool LooksBinary(ReadOnlySpan<byte> sample)
    {
        if (sample.Length >= 2 && ((sample[0] == 0xFF && sample[1] == 0xFE) || (sample[0] == 0xFE && sample[1] == 0xFF)))
            return false; // UTF-16/32 text legitimately contains NULs

        return sample.IndexOf((byte)0) >= 0;
    }

    public static bool LooksBinary(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            Span<byte> buffer = stackalloc byte[4096];
            int read = fs.Read(buffer);
            return LooksBinary(buffer[..read]);
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>A text file loaded in memory as an array of lines, remembering encoding and line endings so it can be saved back faithfully.</summary>
public sealed class TextDocument
{
    public TextDocument(string name, string[] lines, Encoding encoding, string newLine, bool endsWithNewLine)
    {
        Name = name;
        Lines = lines;
        Encoding = encoding;
        NewLine = newLine;
        EndsWithNewLine = endsWithNewLine;
    }

    public string Name { get; }
    public string? Path { get; init; }
    public string[] Lines { get; set; }
    public Encoding Encoding { get; set; }
    public string NewLine { get; set; }
    public bool EndsWithNewLine { get; set; }
    public long SizeBytes { get; init; }
    public DateTime LastWriteUtc { get; init; }
    public bool Exists { get; init; } = true;

    public string EncodingName => Encoding.CodePage switch
    {
        65001 => Encoding.GetPreamble().Length > 0 ? "UTF-8 con BOM" : "UTF-8",
        1200 => "UTF-16 LE",
        1201 => "UTF-16 BE",
        12000 => "UTF-32 LE",
        1252 => "Windows-1252",
        _ => Encoding.WebName.ToUpperInvariant(),
    };

    public string NewLineName => NewLine switch { "\r\n" => "CRLF", "\n" => "LF", "\r" => "CR", _ => "?" };

    /// <summary>An empty document, used when a file only exists on one side.</summary>
    public static TextDocument Empty(string name, string? path = null) =>
        new(name, Array.Empty<string>(), new UTF8Encoding(false), Environment.NewLine, true) { Exists = false, Path = path };

    public static TextDocument Load(string path, long maxBytes = 150L * 1024 * 1024)
    {
        var info = new FileInfo(path);
        if (info.Length > maxBytes) throw new FileTooLargeException(path, info.Length, maxBytes);

        byte[] data;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
        {
            data = new byte[fs.Length];
            int total = 0;
            while (total < data.Length)
            {
                int n = fs.Read(data, total, data.Length - total);
                if (n == 0) break;
                total += n;
            }

            if (total != data.Length) Array.Resize(ref data, total);
        }

        var sample = data.AsSpan(0, Math.Min(data.Length, 65536));
        if (EncodingDetector.LooksBinary(sample)) throw new BinaryFileException(path);

        var (encoding, bom) = EncodingDetector.Detect(sample, data.Length <= sample.Length);
        string text = encoding.GetString(data, bom, data.Length - bom);

        var doc = Parse(info.Name, text, encoding, path, info.Length, info.LastWriteTimeUtc);
        return doc;
    }

    public static TextDocument FromString(string name, string text) => Parse(name, text, new UTF8Encoding(false), null, text.Length, DateTime.UtcNow);

    private static TextDocument Parse(string name, string text, Encoding encoding, string? path, long size, DateTime lastWrite)
    {
        var lines = new List<string>(Math.Max(16, text.Length / 40));
        int start = 0;
        string? newLine = null;
        int i = 0;
        int n = text.Length;
        bool endsWithNewLine = false;

        while (i < n)
        {
            char c = text[i];
            if (c == '\n' || c == '\r')
            {
                lines.Add(text.Substring(start, i - start));
                string eol = c == '\r' && i + 1 < n && text[i + 1] == '\n' ? "\r\n" : c.ToString();
                newLine ??= eol;
                i += eol.Length;
                start = i;
                endsWithNewLine = i >= n;
            }
            else
            {
                i++;
            }
        }

        if (start < n)
        {
            lines.Add(text.Substring(start));
            endsWithNewLine = false;
        }

        return new TextDocument(name, lines.ToArray(), encoding, newLine ?? Environment.NewLine, endsWithNewLine || lines.Count == 0)
        {
            Path = path,
            SizeBytes = size,
            LastWriteUtc = lastWrite,
        };
    }

    public string GetText()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < Lines.Length; i++)
        {
            sb.Append(Lines[i]);
            if (i < Lines.Length - 1 || EndsWithNewLine) sb.Append(NewLine);
        }

        return sb.ToString();
    }

    public void Save(string? path = null)
    {
        path ??= Path ?? throw new InvalidOperationException("El documento no tiene ruta.");
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
        var preamble = Encoding.GetPreamble();
        if (preamble.Length > 0) fs.Write(preamble);

        using var writer = new StreamWriter(fs, Encoding, 1 << 16, leaveOpen: true);
        for (int i = 0; i < Lines.Length; i++)
        {
            writer.Write(Lines[i]);
            if (i < Lines.Length - 1 || EndsWithNewLine) writer.Write(NewLine);
        }
    }
}
