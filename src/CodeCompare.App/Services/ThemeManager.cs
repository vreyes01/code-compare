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
        // Neutral blue-gray base with muted, low-saturation tints: easy on the eyes for long sessions.
        EditorBackground = Color.FromRgb(0x1B, 0x1E, 0x24),
        EditorForeground = Color.FromRgb(0xC9, 0xD1, 0xD9),
        GutterBackground = Color.FromRgb(0x21, 0x25, 0x2C),
        GutterForeground = Color.FromRgb(0x7D, 0x85, 0x90),
        Filler = Color.FromRgb(0x23, 0x27, 0x2E),
        SelectionRows = Color.FromArgb(0x50, 0x58, 0x9C, 0xE6),
        BlockBorder = Color.FromRgb(0x7A, 0xA2, 0xF7),
        CommentText = Color.FromRgb(0x7F, 0xAE, 0x8B),
        StringText = Color.FromRgb(0xD9, 0xA3, 0x7E),
        CodeRemoved = Color.FromRgb(0x36, 0x24, 0x29),
        CodeAdded = Color.FromRgb(0x22, 0x35, 0x2B),
        CodeModified = Color.FromRgb(0x38, 0x33, 0x24),
        CodeRemovedStrong = Color.FromRgb(0x84, 0x3F, 0x4A),
        CodeAddedStrong = Color.FromRgb(0x2F, 0x72, 0x4C),
        CodeModifiedStrong = Color.FromRgb(0x85, 0x72, 0x2E),
        CommentRemoved = Color.FromRgb(0x30, 0x27, 0x3A),
        CommentAdded = Color.FromRgb(0x1F, 0x35, 0x3A),
        CommentModified = Color.FromRgb(0x23, 0x30, 0x45),
        CommentRemovedStrong = Color.FromRgb(0x6B, 0x4F, 0x86),
        CommentAddedStrong = Color.FromRgb(0x2A, 0x78, 0x82),
        CommentModifiedStrong = Color.FromRgb(0x3D, 0x62, 0x9E),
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
        byte a = (byte)(IsDark ? 0x2E : 0x55);
        Color Tint(Color c) => Color.FromArgb(a, c.R, c.G, c.B);
        res["Brush.Status.Different"] = DiffPalette.B(Tint(p.CodeModifiedStrong));
        res["Brush.Status.CommentsOnly"] = DiffPalette.B(Tint(p.CommentModifiedStrong));
        res["Brush.Status.LeftOnly"] = DiffPalette.B(Tint(p.CodeRemovedStrong));
        res["Brush.Status.RightOnly"] = DiffPalette.B(Tint(p.CodeAddedStrong));
        res["Brush.Status.Equivalent"] = DiffPalette.B(Color.FromArgb(0x30, p.GutterForeground.R, p.GutterForeground.G, p.GutterForeground.B));
        res["Brush.Status.TypeMismatch"] = DiffPalette.B(Tint(p.CommentRemovedStrong));
        res["Brush.Status.Error"] = DiffPalette.B(Tint(p.CodeRemovedStrong));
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
