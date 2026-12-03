using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CodeCompare.App.Services;
using CodeCompare.Core.Folders;

namespace CodeCompare.App.Views;

public partial class FolderCompareView : UserControl, ICompareTab
{
    private readonly string _leftRoot;
    private readonly string _rightRoot;
    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    private FolderCompareSession? _session;
    private FolderTreeModel? _tree;
    private CancellationTokenSource? _cts;
    private DateTime _startedAt;
    private bool _initialized;

    public FolderCompareView(string leftRoot, string rightRoot)
    {
        InitializeComponent();
        _leftRoot = leftRoot;
        _rightRoot = rightRoot;
        _initialized = true;

        _progressTimer.Tick += (_, _) => UpdateProgress();
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            ApplyFilter(autoExpand: false);
        };
    }

    public event Action<string, string>? OpenFilesRequested;
    public event Action<string>? StatusChanged;

    public string Title => $"{Path.GetFileName(_leftRoot.TrimEnd('\\', '/'))} ↔ {Path.GetFileName(_rightRoot.TrimEnd('\\', '/'))}";
    public bool HasUnsavedChanges => false;
    public bool SaveAll() => true;

    public void ApplySettings()
    {
    }

    public Task RefreshAsync() => StartAsync();

    // ------------------------------------------------------------------ run

    public async Task StartAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var session = new FolderCompareSession(_leftRoot, _rightRoot, SettingsService.BuildFolderOptions());
        _session = session;
        _tree = null;
        List.ItemsSource = null;

        ProgressPanel.Visibility = Visibility.Visible;
        ProgressBar.IsIndeterminate = true;
        SummaryText.Text = string.Empty;
        _startedAt = DateTime.UtcNow;
        _progressTimer.Start();
        UpdateProgress();

        try
        {
            await session.RunAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_session, session))
            {
                ProgressText.Text = "Comparación cancelada.";
                ProgressBar.IsIndeterminate = false;
                ProgressBar.Value = 0;
                _progressTimer.Stop();
                StatusChanged?.Invoke($"{Title}: comparación cancelada.");
            }

            return;
        }
        catch (Exception ex)
        {
            _progressTimer.Stop();
            ProgressPanel.Visibility = Visibility.Visible;
            ProgressBar.IsIndeterminate = false;
            ProgressText.Text = "Error: " + ex.Message;
            StatusChanged?.Invoke($"{Title}: {ex.Message}");
            return;
        }

        if (!ReferenceEquals(_session, session)) return;

        _progressTimer.Stop();
        ProgressPanel.Visibility = Visibility.Collapsed;

        _tree = new FolderTreeModel(session.Root);
        List.ItemsSource = _tree.Rows;
        ApplyFilter(autoExpand: true);
        UpdateSummary(session);
    }

    private void UpdateProgress()
    {
        var s = _session;
        if (s is null) return;

        double seconds = (DateTime.UtcNow - _startedAt).TotalSeconds;
        switch (s.Phase)
        {
            case SessionPhase.Scanning:
                ProgressBar.IsIndeterminate = true;
                ProgressText.Text = $"Escaneando carpetas… {s.EntriesScanned:N0} elementos en {s.DirectoriesScanned:N0} carpetas ({seconds:0}s)";
                break;
            case SessionPhase.Comparing:
                ProgressBar.IsIndeterminate = false;
                long total = Math.Max(1, s.FilesToCompare);
                ProgressBar.Maximum = total;
                ProgressBar.Value = s.FilesCompared;
                ProgressText.Text = $"Comparando contenido… {s.FilesCompared:N0} de {s.FilesToCompare:N0} archivos · {FolderNode.FormatSize(s.BytesRead)} leídos ({seconds:0}s)";
                break;
            case SessionPhase.Finalizing:
                ProgressBar.IsIndeterminate = true;
                ProgressText.Text = "Calculando resultados…";
                break;
        }

        StatusChanged?.Invoke($"{Title}: {ProgressText.Text}");
    }

    private void UpdateSummary(FolderCompareSession s)
    {
        var sum = s.Summary;
        double seconds = (DateTime.UtcNow - _startedAt).TotalSeconds;
        string text =
            $"{sum.TotalFiles:N0} archivos en {sum.Folders:N0} carpetas · " +
            $"{sum.Count(CompareStatus.Identical):N0} idénticos · {sum.Count(CompareStatus.Equivalent):N0} equivalentes · " +
            $"{sum.Count(CompareStatus.CommentsOnly):N0} solo comentarios · {sum.Count(CompareStatus.Different):N0} distintos · " +
            $"{sum.Count(CompareStatus.LeftOnly):N0} solo izq. · {sum.Count(CompareStatus.RightOnly):N0} solo der.";
        if (sum.Count(CompareStatus.Error) + sum.Count(CompareStatus.TypeMismatch) > 0)
            text += $" · {sum.Count(CompareStatus.Error) + sum.Count(CompareStatus.TypeMismatch):N0} con error / tipo distinto";
        if (s.Errors > 0) text += $" · {s.Errors:N0} carpetas inaccesibles";
        text += $"  ({seconds:0.0}s)";
        if (s.Warnings.Count > 0) text = "⚠ " + string.Join(" | ", s.Warnings) + "   —   " + text;

        SummaryText.Text = text;
        StatusChanged?.Invoke($"{Title}: {text}");
    }

    // --------------------------------------------------------------- filter

    private void Filter_Changed(object sender, RoutedEventArgs e) => ApplyFilter(autoExpand: true);

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_initialized) return;
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private int CurrentMask()
    {
        int mask = StatusMasks.Bit(CompareStatus.Pending);
        if (FilterDifferent.IsChecked == true)
            mask |= StatusMasks.Bit(CompareStatus.Different) | StatusMasks.Bit(CompareStatus.TypeMismatch) | StatusMasks.Bit(CompareStatus.Error);
        if (FilterComments.IsChecked == true) mask |= StatusMasks.Bit(CompareStatus.CommentsOnly);
        if (FilterLeft.IsChecked == true) mask |= StatusMasks.Bit(CompareStatus.LeftOnly);
        if (FilterRight.IsChecked == true) mask |= StatusMasks.Bit(CompareStatus.RightOnly);
        if (FilterEquivalent.IsChecked == true) mask |= StatusMasks.Bit(CompareStatus.Equivalent);
        if (FilterSame.IsChecked == true) mask |= StatusMasks.Bit(CompareStatus.Identical);
        return mask;
    }

    private void ApplyFilter(bool autoExpand)
    {
        if (_tree is null) return;
        _tree.SetFilter(CurrentMask(), SearchBox.Text, autoExpand || !string.IsNullOrWhiteSpace(SearchBox.Text));
    }

    private void ExpandAll_Click(object sender, RoutedEventArgs e) => _tree?.ExpandAll(true);
    private void CollapseAll_Click(object sender, RoutedEventArgs e) => _tree?.ExpandAll(false);
    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = StartAsync();

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    // ----------------------------------------------------------- interaction

    private FolderNode? Selected => List.SelectedItem as FolderNode;

    private void Expander_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FolderNode node })
        {
            _tree?.Toggle(node);
            e.Handled = true;
        }
    }

    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Selected is { } node && e.OriginalSource is DependencyObject d && IsInsideItem(d))
            Activate(node);
    }

    private static bool IsInsideItem(DependencyObject d)
    {
        while (d is not null)
        {
            if (d is ListViewItem) return true;
            d = System.Windows.Media.VisualTreeHelper.GetParent(d);
        }

        return false;
    }

    private void List_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Selected is not { } node) return;

        switch (e.Key)
        {
            case Key.Enter:
                Activate(node);
                e.Handled = true;
                break;
            case Key.Right when node.IsDirectory && !node.IsExpanded:
                _tree?.Toggle(node, true);
                e.Handled = true;
                break;
            case Key.Left when node.IsDirectory && node.IsExpanded:
                _tree?.Toggle(node, false);
                e.Handled = true;
                break;
            case Key.Left when node.Parent is { Parent: not null } parent:
                List.SelectedItem = parent;
                List.ScrollIntoView(parent);
                e.Handled = true;
                break;
        }
    }

    private void Activate(FolderNode node)
    {
        if (node.IsDirectory)
        {
            _tree?.Toggle(node);
            return;
        }

        OpenPair(node);
    }

    private void OpenPair(FolderNode node)
    {
        if (_session is null || node.IsDirectory) return;
        string left = Path.Combine(_session.LeftRoot, node.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        string right = Path.Combine(_session.RightRoot, node.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        OpenFilesRequested?.Invoke(left, right);
    }

    // ---------------------------------------------------------- context menu

    private void ContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        var n = Selected;
        MenuOpen.IsEnabled = n is { IsDirectory: false };
        MenuCopyRight.IsEnabled = n is { ExistsLeft: true };
        MenuCopyLeft.IsEnabled = n is { ExistsRight: true };
    }

    private void MenuOpen_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { IsDirectory: false } n) OpenPair(n);
    }

    private void MenuCopyRight_Click(object sender, RoutedEventArgs e) => CopySelected(toRight: true);
    private void MenuCopyLeft_Click(object sender, RoutedEventArgs e) => CopySelected(toRight: false);

    private void MenuShowLeft_Click(object sender, RoutedEventArgs e) => ShowInExplorer(left: true);
    private void MenuShowRight_Click(object sender, RoutedEventArgs e) => ShowInExplorer(left: false);

    private void MenuCopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } n) Clipboard.SetText(n.RelativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    private void MenuExpand_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { IsDirectory: true } n) _tree?.Toggle(n, true);
    }

    private void MenuCollapse_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { IsDirectory: true } n) _tree?.Toggle(n, false);
    }

    private void ShowInExplorer(bool left)
    {
        if (Selected is not { } node || _session is null) return;
        string? path = left ? _session.GetLeftPath(node) : _session.GetRightPath(node);
        if (path is null || (!File.Exists(path) && !Directory.Exists(path)))
        {
            StatusChanged?.Invoke("Ese elemento no existe en ese lado.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke(ex.Message);
        }
    }

    // ---------------------------------------------------------------- copying

    private void CopySelected(bool toRight)
    {
        if (_session is null || Selected is not { } node) return;

        string? source = toRight ? _session.GetLeftPath(node) : _session.GetRightPath(node);
        string rel = node.RelativePath.Replace('/', Path.DirectorySeparatorChar);
        string target = Path.Combine(toRight ? _session.RightRoot : _session.LeftRoot, rel);
        if (source is null) return;

        bool targetExists = File.Exists(target) || Directory.Exists(target);
        string verb = node.IsDirectory ? "la carpeta" : "el archivo";
        string message = $"¿Copiar {verb}\n\n{source}\n\na\n\n{target}\n\n" +
                         (targetExists ? "El destino ya existe y se sobrescribirá." : "El destino se creará.");
        if (MessageBox.Show(Window.GetWindow(this), message, "Code Compare - copiar",
                MessageBoxButton.OKCancel, targetExists ? MessageBoxImage.Warning : MessageBoxImage.Question) != MessageBoxResult.OK)
            return;

        try
        {
            if (node.IsDirectory)
            {
                CopyDirectory(source, target);
                _ = StartAsync();
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, overwrite: true);

            if (node.ExistsLeft && node.ExistsRight)
            {
                _session.RefreshFile(node);
                _tree?.Rebuild(autoExpand: false);
                UpdateSummary(_session);
            }
            else
            {
                _ = StartAsync();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), "No se pudo copiar:\n" + ex.Message, "Code Compare", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.EnumerateDirectories(source))
        {
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue; // never follow links while copying
            CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
        }
    }

    /// <summary>Called when a file tab saved a file: updates the matching row without scanning everything again.</summary>
    public void NotifyFileChanged(string path)
    {
        if (_session is null || _tree is null) return;

        string? rel = RelativeTo(_session.LeftRoot, path) ?? RelativeTo(_session.RightRoot, path);
        if (rel is null) return;

        var node = _session.Root;
        foreach (var part in rel.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            node = node.Children?.FirstOrDefault(c => string.Equals(c.Name, part, StringComparison.OrdinalIgnoreCase));
            if (node is null) return;
        }

        if (node.IsDirectory) return;
        _session.RefreshFile(node);
        _tree.Rebuild(autoExpand: false);
        UpdateSummary(_session);
    }

    private static string? RelativeTo(string root, string path)
    {
        string r = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        string p = Path.GetFullPath(path);
        return p.StartsWith(r, StringComparison.OrdinalIgnoreCase)
            ? p[r.Length..].Replace(Path.DirectorySeparatorChar, '/')
            : null;
    }

    public void Shutdown()
    {
        _progressTimer.Stop();
        _searchTimer.Stop();
        _cts?.Cancel();
    }
}
