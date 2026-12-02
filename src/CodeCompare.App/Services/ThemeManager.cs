using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace CodeCompare.App.Services;

/// <summary>Colors used to paint code and comment differences. Code and comments deliberately use different hues.</summary>
public sealed class DiffPalette
{
    public required Color EditorBackground { get; init; }
    public required Color EditorForeground { get; init; }
    public required Color GutterBackground { get; init; }
    public required Color GutterForeground { get; init; }
    public required Color Filler { get; init; }
    public required Color SelectionRows { get; init; }
    public required Color BlockBorder { get; init; }
    public required Color CommentText { get; init; }
    public required Color StringText { get; init; }

    // Code changes: red (removed), green (added), amber (modified)
    public required Color CodeRemoved { get; init; }
    public required Color CodeAdded { get; init; }
    public required Color CodeModified { get; init; }
    public required Color CodeRemovedStrong { get; init; }
    public required Color CodeAddedStrong { get; init; }
    public required Color CodeModifiedStrong { get; init; }

    // Comment changes: purple (removed), teal (added), blue (modified)
    public required Color CommentRemoved { get; init; }
    public required Color CommentAdded { get; init; }
    public required Color CommentModified { get; init; }
    public required Color CommentRemovedStrong { get; init; }
    public required Color CommentAddedStrong { get; init; }
    public required Color CommentModifiedStrong { get; init; }

    public static DiffPalette Dark { get; } = new()
    {
        EditorBackground = Color.FromRgb(0x1E, 0x1E, 0x1E),
        EditorForeground = Color.FromRgb(0xD4, 0xD4, 0xD4),
        GutterBackground = Color.FromRgb(0x25, 0x25, 0x26),
        GutterForeground = Color.FromRgb(0x85, 0x85, 0x85),
        Filler = Color.FromRgb(0x2A, 0x2A, 0x2C),
        SelectionRows = Color.FromArgb(0x55, 0x26, 0x4F, 0x78),
        BlockBorder = Color.FromRgb(0xFF, 0xCC, 0x00),
        CommentText = Color.FromRgb(0x6A, 0x99, 0x55),
        StringText = Color.FromRgb(0xCE, 0x91, 0x78),
        CodeRemoved = Color.FromRgb(0x4B, 0x1D, 0x1D),
        CodeAdded = Color.FromRgb(0x1D, 0x3D, 0x22),
        CodeModified = Color.FromRgb(0x4A, 0x3C, 0x14),
        CodeRemovedStrong = Color.FromRgb(0x9B, 0x2D, 0x2D),
        CodeAddedStrong = Color.FromRgb(0x2E, 0x7D, 0x38),
        CodeModifiedStrong = Color.FromRgb(0x9A, 0x7A, 0x1C),
        CommentRemoved = Color.FromRgb(0x3B, 0x1F, 0x4A),
        CommentAdded = Color.FromRgb(0x12, 0x41, 0x46),
        CommentModified = Color.FromRgb(0x16, 0x31, 0x52),
        CommentRemovedStrong = Color.FromRgb(0x7A, 0x3F, 0x9A),
        CommentAddedStrong = Color.FromRgb(0x1F, 0x86, 0x92),
        CommentModifiedStrong = Color.FromRgb(0x2D, 0x62, 0xA8),
    };

    public static DiffPalette Light { get; } = new()
    {
        EditorBackground = Color.FromRgb(0xFF, 0xFF, 0xFF),
        EditorForeground = Color.FromRgb(0x1F, 0x1F, 0x1F),
        GutterBackground = Color.FromRgb(0xF3, 0xF3, 0xF3),
        GutterForeground = Color.FromRgb(0x6E, 0x76, 0x81),
        Filler = Color.FromRgb(0xEC, 0xEC, 0xEE),
        SelectionRows = Color.FromArgb(0x55, 0x00, 0x78, 0xD4),
        BlockBorder = Color.FromRgb(0xD9, 0x7A, 0x00),
        CommentText = Color.FromRgb(0x2E, 0x7D, 0x32),
        StringText = Color.FromRgb(0xA3, 0x15, 0x15),
        CodeRemoved = Color.FromRgb(0xFF, 0xDC, 0xDA),
        CodeAdded = Color.FromRgb(0xD4, 0xF5, 0xD6),
        CodeModified = Color.FromRgb(0xFF, 0xF1, 0xB8),
        CodeRemovedStrong = Color.FromRgb(0xFF, 0x9C, 0x97),
        CodeAddedStrong = Color.FromRgb(0x8E, 0xE0, 0x95),
        CodeModifiedStrong = Color.FromRgb(0xF0, 0xCF, 0x5B),
        CommentRemoved = Color.FromRgb(0xEE, 0xDC, 0xF7),
        CommentAdded = Color.FromRgb(0xD0, 0xF1, 0xF3),
        CommentModified = Color.FromRgb(0xD6, 0xE7, 0xFB),
        CommentRemovedStrong = Color.FromRgb(0xCF, 0xA0, 0xEA),
        CommentAddedStrong = Color.FromRgb(0x7F, 0xD3, 0xDA),
        CommentModifiedStrong = Color.FromRgb(0x8C, 0xB8, 0xEE),
    };

    public static Brush B(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

public static class ThemeManager
{
    public static DiffPalette Palette { get; private set; } = DiffPalette.Light;
    public static bool IsDark { get; private set; }

    public static event Action? Changed;

    public static void Apply(string theme)
    {
        IsDark = theme == "Dark" || (theme != "Light" && SystemUsesDarkTheme());
        Palette = IsDark ? DiffPalette.Dark : DiffPalette.Light;

        var app = Application.Current;
        if (app is not null)
        {
            try
            {
                app.ThemeMode = theme switch
                {
                    "Dark" => ThemeMode.Dark,
                    "Light" => ThemeMode.Light,
                    _ => ThemeMode.System,
                };
            }
            catch
            {
                // Fluent theme not available: keep the classic Windows look.
            }

            PublishBrushes(app.Resources, Palette);
        }

        Changed?.Invoke();
    }

    private static bool SystemUsesDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Exposes the status colors as resources so XAML styles can use them with DynamicResource.</summary>
    private static void PublishBrushes(ResourceDictionary res, DiffPalette p)
    {
        res["Brush.Status.Different"] = DiffPalette.B(p.CodeModified);
        res["Brush.Status.CommentsOnly"] = DiffPalette.B(p.CommentModified);
        res["Brush.Status.LeftOnly"] = DiffPalette.B(p.CodeRemoved);
        res["Brush.Status.RightOnly"] = DiffPalette.B(p.CodeAdded);
        res["Brush.Status.Equivalent"] = DiffPalette.B(Color.FromArgb(0x30, p.GutterForeground.R, p.GutterForeground.G, p.GutterForeground.B));
        res["Brush.Status.TypeMismatch"] = DiffPalette.B(p.CommentRemoved);
        res["Brush.Status.Error"] = DiffPalette.B(p.CodeRemovedStrong);
        res["Brush.Editor.Background"] = DiffPalette.B(p.EditorBackground);
        res["Brush.Editor.Foreground"] = DiffPalette.B(p.EditorForeground);
        res["Brush.Gutter.Foreground"] = DiffPalette.B(p.GutterForeground);

        res["Brush.Legend.CodeAdded"] = DiffPalette.B(p.CodeAddedStrong);
        res["Brush.Legend.CodeRemoved"] = DiffPalette.B(p.CodeRemovedStrong);
        res["Brush.Legend.CodeModified"] = DiffPalette.B(p.CodeModifiedStrong);
        res["Brush.Legend.CommentAdded"] = DiffPalette.B(p.CommentAddedStrong);
        res["Brush.Legend.CommentRemoved"] = DiffPalette.B(p.CommentRemovedStrong);
        res["Brush.Legend.CommentModified"] = DiffPalette.B(p.CommentModifiedStrong);
    }
}
