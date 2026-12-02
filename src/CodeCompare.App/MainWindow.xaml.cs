using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CodeCompare.App.Dialogs;
using CodeCompare.App.Services;
using CodeCompare.App.Views;
using Microsoft.Win32;

namespace CodeCompare.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        var s = SettingsService.Current;
        Width = Math.Max(MinWidth, s.WindowWidth);
        Height = Math.Max(MinHeight, s.WindowHeight);
        if (s.WindowMaximized) WindowState = WindowState.Maximized;

        LeftBox.ItemsSource = s.RecentLeft.ToList();
        RightBox.ItemsSource = s.RecentRight.ToList();
        UpdateTitle();
    }

    // --------------------------------------------------------- command line

    public void OpenFromArguments(string[] args)
    {
        var paths = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
        if (paths.Length >= 2)
        {
            LeftBox.Text = paths[0];
            RightBox.Text = paths[1];
            OpenComparison(paths[0], paths[1]);
        }
        else if (paths.Length == 1)
        {
            LeftBox.Text = paths[0];
            RightBox.Focus();
        }
    }

    // ------------------------------------------------------------ path bar

    private void Compare_Click(object sender, RoutedEventArgs e) => OpenComparison(LeftBox.Text, RightBox.Text);

    private void PathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OpenComparison(LeftBox.Text, RightBox.Text);
            e.Handled = true;
        }
    }

    private void Swap_Click(object sender, RoutedEventArgs e)
    {
        (LeftBox.Text, RightBox.Text) = (RightBox.Text, LeftBox.Text);
    }

    private void BrowseLeftFolder_Click(object sender, RoutedEventArgs e) => BrowseFolder(LeftBox);
    private void BrowseRightFolder_Click(object sender, RoutedEventArgs e) => BrowseFolder(RightBox);
    private void BrowseLeftFile_Click(object sender, RoutedEventArgs e) => BrowseFile(LeftBox);
    private void BrowseRightFile_Click(object sender, RoutedEventArgs e) => BrowseFile(RightBox);

    private static void BrowseFolder(ComboBox box)
    {
        var dialog = new OpenFolderDialog { Title = "Selecciona una carpeta" };
        if (Directory.Exists(box.Text)) dialog.InitialDirectory = box.Text;
        if (dialog.ShowDialog() == true) box.Text = dialog.FolderName;
    }

    private static void BrowseFile(ComboBox box)
    {
        var dialog = new OpenFileDialog { Title = "Selecciona un archivo", CheckFileExists = true };
        string? dir = SafeDirectory(box.Text);
        if (dir is not null) dialog.InitialDirectory = dir;
        if (dialog.ShowDialog() == true) box.Text = dialog.FileName;
    }

    private static string? SafeDirectory(string text)
    {
        try
        {
            if (Directory.Exists(text)) return text;
            var dir = Path.GetDirectoryName(text);
            return dir is not null && Directory.Exists(dir) ? dir : null;
        }
        catch
        {
            return null;
        }
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;

        if (files.Length >= 2)
        {
            LeftBox.Text = files[0];
            RightBox.Text = files[1];
            OpenComparison(files[0], files[1]);
        }
        else if (string.IsNullOrWhiteSpace(LeftBox.Text) || !string.IsNullOrWhiteSpace(RightBox.Text))
        {
            LeftBox.Text = files[0];
            RightBox.Text = string.Empty;
            RightBox.Focus();
        }
        else
        {
            RightBox.Text = files[0];
            OpenComparison(LeftBox.Text, RightBox.Text);
        }
    }

    // ----------------------------------------------------------- comparing

    private void OpenComparison(string left, string right)
    {
        left = Clean(left);
        right = Clean(right);
        if (left.Length == 0 || right.Length == 0)
        {
            SetStatus("Indica los dos elementos a comparar.");
            return;
        }

        bool leftDir = Directory.Exists(left), rightDir = Directory.Exists(right);
        bool leftFile = File.Exists(left), rightFile = File.Exists(right);

        // A file against a folder: compare it with the file of the same name inside the folder.
        if (leftFile && rightDir)
        {
            right = Path.Combine(right, Path.GetFileName(left));
            rightDir = false;
            rightFile = File.Exists(right);
        }
        else if (leftDir && rightFile)
        {
            left = Path.Combine(left, Path.GetFileName(right));
            leftDir = false;
            leftFile = File.Exists(left);
        }

        if (leftDir && rightDir)
        {
            Remember(left, right);
            var view = new FolderCompareView(left, right);
            view.OpenFilesRequested += (l, r) => OpenFileTab(l, r);
            view.StatusChanged += SetStatus;
            AddTab(ShortTitle(left, right), view, $"{left}\n{right}");
            _ = view.StartAsync();
        }
        else if (leftFile || rightFile)
        {
            if (!leftFile && !File.Exists(left) && !rightFile)
            {
                SetStatus("Ninguno de los archivos existe.");
                return;
            }

            Remember(left, right);
            OpenFileTab(left, right);
        }
        else
        {
            MessageBox.Show(this, "Los dos elementos deben ser carpetas o archivos existentes.\n\nIzquierda: " + left + "\nDerecha: " + right,
                "Code Compare", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string Clean(string path) => (path ?? string.Empty).Trim().Trim('"');

    private static string ShortTitle(string left, string right)
    {
        string l = Path.GetFileName(left.TrimEnd('\\', '/'));
        string r = Path.GetFileName(right.TrimEnd('\\', '/'));
        if (string.IsNullOrEmpty(l)) l = left;
        if (string.IsNullOrEmpty(r)) r = right;
        return l == r ? l : $"{l} ↔ {r}";
    }

    private void Remember(string left, string right)
    {
        var s = SettingsService.Current;
        s.Remember(left, right);
        string lt = LeftBox.Text, rt = RightBox.Text;
        LeftBox.ItemsSource = s.RecentLeft.ToList();
        RightBox.ItemsSource = s.RecentRight.ToList();
        LeftBox.Text = lt;
        RightBox.Text = rt;
    }

    private void OpenFileTab(string left, string right)
    {
        var view = new FileCompareView(left, right);
        view.StatusChanged += SetStatus;
        view.FileSaved += OnFileSaved;
        AddTab(ShortTitle(left, right), view, $"{left}\n{right}");
        _ = view.RefreshAsync();
    }

    private void OnFileSaved(string path)
    {
        foreach (var view in Tabs.Items.OfType<TabItem>().Select(t => t.Content).OfType<FolderCompareView>())
            view.NotifyFileChanged(path);
    }

    // ---------------------------------------------------------------- tabs

    private void AddTab(string title, UIElement content, string tooltip)
    {
        var titleText = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis };
        var close = new Button
        {
            Content = "✕",
            Padding = new Thickness(4, 0, 4, 0),
            Margin = new Thickness(8, 0, 0, 0),
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            ToolTip = "Cerrar (Ctrl+W)",
            FontSize = 10,
        };

        var header = new StackPanel { Orientation = Orientation.Horizontal, ToolTip = tooltip };
        header.Children.Add(titleText);
        header.Children.Add(close);

        var tab = new TabItem { Header = header, Content = content };
        close.Click += (_, _) => CloseTab(tab);
        header.MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle) CloseTab(tab);
        };

        if (content is FileCompareView fv)
        {
            fv.TitleChanged += () => titleText.Text = (fv.HasUnsavedChanges ? "● " : string.Empty) + ShortTitleFor(fv);
        }

        Tabs.Items.Add(tab);
        Tabs.SelectedItem = tab;
        UpdateVisibility();
    }

    private static string ShortTitleFor(FileCompareView v) => v.Title;

    private void CloseTab(TabItem tab)
    {
        if (tab.Content is ICompareTab ct)
        {
            if (ct.HasUnsavedChanges)
            {
                var answer = MessageBox.Show(this, $"«{ct.Title}» tiene cambios sin guardar. ¿Guardarlos antes de cerrar?",
                    "Code Compare", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (answer == MessageBoxResult.Cancel) return;
                if (answer == MessageBoxResult.Yes && !ct.SaveAll()) return;
            }

            ct.Shutdown();
        }

        Tabs.Items.Remove(tab);
        UpdateVisibility();
    }

    private void UpdateVisibility()
    {
        bool any = Tabs.Items.Count > 0;
        Tabs.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        Welcome.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        UpdateTitle();
    }

    private void UpdateTitle()
    {
        Title = Tabs.SelectedItem is TabItem { Content: ICompareTab t } ? $"{t.Title} - Code Compare" : "Code Compare";
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == Tabs) UpdateTitle();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (ctrl && e.Key == Key.W && Tabs.SelectedItem is TabItem tab)
        {
            CloseTab(tab);
            e.Handled = true;
        }
        else if (e.Key == Key.F5 && Tabs.SelectedItem is TabItem { Content: ICompareTab t })
        {
            _ = t.RefreshAsync();
            e.Handled = true;
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        var dirty = Tabs.Items.OfType<TabItem>().Select(t => t.Content).OfType<ICompareTab>().Where(t => t.HasUnsavedChanges).ToList();
        if (dirty.Count > 0)
        {
            var answer = MessageBox.Show(this, "Hay archivos con cambios sin guardar. ¿Guardarlos antes de salir?",
                "Code Compare", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel)
            {
                e.Cancel = true;
                return;
            }

            if (answer == MessageBoxResult.Yes && dirty.Any(t => !t.SaveAll()))
            {
                e.Cancel = true;
                return;
            }
        }

        foreach (var t in Tabs.Items.OfType<TabItem>().Select(t => t.Content).OfType<ICompareTab>()) t.Shutdown();

        var s = SettingsService.Current;
        s.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            s.WindowWidth = Width;
            s.WindowHeight = Height;
        }
    }

    // --------------------------------------------------------- misc buttons

    private void Options_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OptionsWindow { Owner = this };
        if (dialog.ShowDialog() != true) return;

        SettingsService.Save();
        ThemeManager.Apply(SettingsService.Current.Theme);
        foreach (var t in Tabs.Items.OfType<TabItem>().Select(t => t.Content).OfType<ICompareTab>()) t.ApplySettings();
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(this,
            "Code Compare 1.0\n\nComparador de archivos y carpetas para desarrolladores.\n" +
            "• Cambios de código y de comentarios con colores distintos.\n" +
            "• Carpetas con millones de archivos (escaneo y comparación en paralelo).\n" +
            "• Integración con git: CodeCompare.exe <izquierda> <derecha>\n\n" +
            "Configuración: " + SettingsService.FilePath,
            "Acerca de Code Compare", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void SetStatus(string text) => StatusText.Text = text;
}
