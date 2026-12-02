using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using CodeCompare.App.Services;
using CodeCompare.Core.Folders;
using CodeCompare.Core.Text;

namespace CodeCompare.App.Dialogs;

public partial class OptionsWindow : Window
{
    public OptionsWindow()
    {
        InitializeComponent();
        Load(SettingsService.Current);
    }

    private void Load(AppSettings s)
    {
        foreach (ComboBoxItem item in ThemeBox.Items)
        {
            if ((string?)item.Tag == s.Theme) ThemeBox.SelectedItem = item;
        }

        ThemeBox.SelectedItem ??= ThemeBox.Items[0];

        FontBox.Text = s.FontFamily;
        FontSizeBox.Text = s.FontSize.ToString(CultureInfo.InvariantCulture);
        TabBox.Text = s.TabWidth.ToString(CultureInfo.InvariantCulture);

        ScopeBox.SelectedIndex = (int)s.Text.Scope;
        WhitespaceBox.SelectedIndex = (int)s.Text.Whitespace;
        IgnoreCaseCheck.IsChecked = s.Text.IgnoreCase;
        IgnoreBlankCheck.IsChecked = s.Text.IgnoreBlankLines;
        InlineCheck.IsChecked = s.Text.InlineDiff;
        MaxMbBox.Text = (s.Text.MaxFileSizeBytes / (1024 * 1024)).ToString(CultureInfo.InvariantCulture);
        MaxCostBox.Text = s.Text.MaxDiffCost.ToString(CultureInfo.InvariantCulture);

        var f = s.Folder;
        MethodBox.SelectedIndex = f.Method switch
        {
            FileCompareMethod.Smart => 0,
            FileCompareMethod.Content => 1,
            FileCompareMethod.Quick => 2,
            _ => 3,
        };
        RecursiveCheck.IsChecked = f.Recursive;
        ExpandOneSidedCheck.IsChecked = f.ExpandOneSidedFolders;
        HiddenCheck.IsChecked = f.IncludeHidden;
        SymlinkCheck.IsChecked = f.FollowSymlinks;
        GitIgnoreCheck.IsChecked = f.RespectGitIgnore;
        CaseNamesCheck.IsChecked = f.CaseSensitiveNames;
        ToleranceBox.Text = f.TimeToleranceSeconds.ToString(CultureInfo.InvariantCulture);
        ParallelBox.Text = f.MaxParallelism.ToString(CultureInfo.InvariantCulture);
        ExcludeBox.Text = string.Join(Environment.NewLine, f.ExcludePatterns);
        IncludeBox.Text = string.Join(";", f.IncludeMasks);
    }

    private void Reset_Click(object sender, RoutedEventArgs e) => Load(new AppSettings());

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var s = SettingsService.Current;

        s.Theme = (ThemeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "System";
        s.FontFamily = string.IsNullOrWhiteSpace(FontBox.Text) ? "Consolas" : FontBox.Text.Trim();
        s.FontSize = ParseDouble(FontSizeBox.Text, 13, 6, 48);
        s.TabWidth = (int)ParseDouble(TabBox.Text, 4, 1, 16);

        s.Text.Scope = (CompareScope)Math.Max(0, ScopeBox.SelectedIndex);
        s.Text.Whitespace = (WhitespaceMode)Math.Max(0, WhitespaceBox.SelectedIndex);
        s.Text.IgnoreCase = IgnoreCaseCheck.IsChecked == true;
        s.Text.IgnoreBlankLines = IgnoreBlankCheck.IsChecked == true;
        s.Text.InlineDiff = InlineCheck.IsChecked == true;
        s.Text.MaxFileSizeBytes = (long)ParseDouble(MaxMbBox.Text, 150, 1, 4096) * 1024 * 1024;
        s.Text.MaxDiffCost = (int)ParseDouble(MaxCostBox.Text, 6000, 100, 200_000);

        var f = s.Folder;
        f.Method = MethodBox.SelectedIndex switch
        {
            0 => FileCompareMethod.Smart,
            1 => FileCompareMethod.Content,
            2 => FileCompareMethod.Quick,
            _ => FileCompareMethod.Size,
        };
        f.Recursive = RecursiveCheck.IsChecked == true;
        f.ExpandOneSidedFolders = ExpandOneSidedCheck.IsChecked == true;
        f.IncludeHidden = HiddenCheck.IsChecked == true;
        f.FollowSymlinks = SymlinkCheck.IsChecked == true;
        f.RespectGitIgnore = GitIgnoreCheck.IsChecked == true;
        f.CaseSensitiveNames = CaseNamesCheck.IsChecked == true;
        f.TimeToleranceSeconds = (int)ParseDouble(ToleranceBox.Text, 2, 0, 3600);
        f.MaxParallelism = (int)ParseDouble(ParallelBox.Text, 0, 0, 64);
        f.ExcludePatterns = ExcludeBox.Text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        f.IncludeMasks = IncludeBox.Text
            .Split(new[] { ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        DialogResult = true;
    }

    private static double ParseDouble(string text, double fallback, double min, double max)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) &&
            !double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out v))
            return fallback;

        return Math.Clamp(v, min, max);
    }
}
