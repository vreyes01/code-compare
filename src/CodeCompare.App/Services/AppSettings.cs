using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodeCompare.Core.Folders;
using CodeCompare.Core.Text;

namespace CodeCompare.App.Services;

public sealed class AppSettings
{
    /// <summary>"System", "Light" or "Dark".</summary>
    public string Theme { get; set; } = "System";

    public string FontFamily { get; set; } = "Cascadia Mono, Consolas, Courier New";
    public double FontSize { get; set; } = 13;
    public int TabWidth { get; set; } = 4;

    public TextCompareOptions Text { get; set; } = new();
    public FolderCompareOptions Folder { get; set; } = new();

    public List<string> RecentLeft { get; set; } = new();
    public List<string> RecentRight { get; set; } = new();

    public double WindowWidth { get; set; } = 1400;
    public double WindowHeight { get; set; } = 850;
    public bool WindowMaximized { get; set; }

    public void Remember(string left, string right)
    {
        Push(RecentLeft, left);
        Push(RecentRight, right);
    }

    private static void Push(List<string> list, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        list.RemoveAll(x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, value);
        if (list.Count > 25) list.RemoveRange(25, list.Count - 25);
    }
}

public static class SettingsService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CodeCompare", "settings.json");

    public static AppSettings Current { get; private set; } = new();

    public static void Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json);
            if (loaded is not null)
            {
                loaded.Folder ??= new FolderCompareOptions();
                loaded.Text ??= new TextCompareOptions();
                loaded.Folder.Text ??= new TextCompareOptions();
                Current = loaded;
            }
        }
        catch
        {
            // A corrupt settings file must never prevent the application from starting.
            Current = new AppSettings();
        }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, Json));
        }
        catch
        {
            // Best effort.
        }
    }

    /// <summary>Folder options with the text options kept in sync with the file viewer options.</summary>
    public static FolderCompareOptions BuildFolderOptions()
    {
        var o = Current.Folder.Clone();
        o.Text = Current.Text.Clone();
        return o;
    }
}
