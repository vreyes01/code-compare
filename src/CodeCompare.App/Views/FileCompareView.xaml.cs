using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CodeCompare.App.Services;
using CodeCompare.Core.Folders;
using CodeCompare.Core.Text;
using Microsoft.Win32;

namespace CodeCompare.App.Views;

public partial class FileCompareView : UserControl, ICompareTab
{
    private readonly string _leftPath;
    private readonly string _rightPath;
    private readonly TextCompareOptions _options = SettingsService.Current.Text.Clone();
    private readonly Stack<(TextDocument Doc, string[] Lines)> _undo = new();

    private TextDocument? _left, _right;
    private TextDiffResult? _result;
    private CancellationTokenSource? _cts;
    private bool _leftDirty, _rightDirty;
    private bool _initializing = true;
    private int _generation;

    public FileCompareView(string leftPath, string rightPath)
    {
        InitializeComponent();
        _leftPath = leftPath;
        _rightPath = rightPath;

        LanguageBox.Items.Add(new ComboBoxItem { Content = "Lenguaje: automático", Tag = null });
        LanguageBox.Items.Add(new ComboBoxItem { Content = LanguageRegistry.PlainText.Name + " (sin comentarios)", Tag = LanguageRegistry.PlainText.Id });
        foreach (var lang in LanguageRegistry.Languages.OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase))
            LanguageBox.Items.Add(new ComboBoxItem { Content = lang.Name, Tag = lang.Id });
        LanguageBox.SelectedIndex = 0;

        LoadControlsFromOptions();
        _initializing = false;

        LeftHeader.Text = leftPath;
        LeftHeader.ToolTip = leftPath;
        RightHeader.Text = rightPath;
        RightHeader.ToolTip = rightPath;

        Diff.AllowMerge = true;
        ApplySettings();
        Diff.CopyBlockRequested += (block, toRight) => CopyBlock(block, toRight);
        Diff.CurrentBlockChanged += _ => UpdateBlockCounter();
        Diff.ViewChanged += (_, _) => UpdateMap();
        Map.Navigate += fraction => Diff.GoToRow((int)(fraction * Math.Max(0, Diff.RowCount - 1)), select: false);
    }

    public event Action<string>? StatusChanged;
    public event Action<string>? FileSaved;
    public event Action? TitleChanged;

    public string Title
    {
        get
        {
            string l = Path.GetFileName(_leftPath), r = Path.GetFileName(_rightPath);
            return l == r ? l : $"{l} ↔ {r}";
        }
    }

    public bool HasUnsavedChanges => _leftDirty || _rightDirty;

    // ------------------------------------------------------------ settings

    public void ApplySettings()
    {
        var s = SettingsService.Current;
        Diff.ApplySettings(s.FontFamily, s.FontSize, s.TabWidth, syntaxColors: true);
        Map.SetResult(_result);
    }

    private void LoadControlsFromOptions()
    {
        ScopeBox.SelectedIndex = (int)_options.Scope;
        WhitespaceBox.SelectedIndex = (int)_options.Whitespace;
        CaseToggle.IsChecked = _options.IgnoreCase;
        BlankToggle.IsChecked = _options.IgnoreBlankLines;
        InlineToggle.IsChecked = _options.InlineDiff;
    }

    private void OptionChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _options.Scope = (CompareScope)Math.Max(0, ScopeBox.SelectedIndex);
        _options.Whitespace = (WhitespaceMode)Math.Max(0, WhitespaceBox.SelectedIndex);
        _options.IgnoreCase = CaseToggle.IsChecked == true;
        _options.IgnoreBlankLines = BlankToggle.IsChecked == true;
        _options.InlineDiff = InlineToggle.IsChecked == true;
        _options.LanguageId = (LanguageBox.SelectedItem as ComboBoxItem)?.Tag as string;
        _ = CompareAsync(preserveScroll: true);
    }

    // -------------------------------------------------------------- loading

    public Task RefreshAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        if (HasUnsavedChanges)
        {
            var answer = MessageBox.Show(Window.GetWindow(this), "Se perderán los cambios sin guardar de esta comparación. ¿Recargar desde disco?",
                "Code Compare", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
        }

        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        int generation = ++_generation;
        SetBusy(true);
        HideMessage();

        try
        {
            string leftPath = _leftPath, rightPath = _rightPath;
            long max = _options.MaxFileSizeBytes;
            var (left, right) = await Task.Run(() => (LoadDocument(leftPath, max), LoadDocument(rightPath, max)), cts.Token);
            if (generation != _generation) return;

            _left = left;
            _right = right;
            _leftDirty = _rightDirty = false;
            _undo.Clear();
            UpdateButtons();

            await CompareAsync(preserveScroll: false);
        }
        catch (BinaryFileException)
        {
            ShowBinaryMessage();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShowMessage(ex.Message);
        }
        finally
        {
            if (generation == _generation) SetBusy(false);
        }
    }

    private static TextDocument LoadDocument(string path, long maxBytes)
    {
        if (!File.Exists(path)) return TextDocument.Empty(Path.GetFileName(path), path);
        return TextDocument.Load(path, maxBytes);
    }

    private async Task CompareAsync(bool preserveScroll)
    {
        if (_left is null || _right is null) return;

        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        int generation = ++_generation;
        SetBusy(true);

        var options = _options.Clone();
        var left = _left;
        var right = _right;

        try
        {
            var result = await Task.Run(() => TextComparer.Compare(left, right, options, null, cts.Token), cts.Token);
            if (generation != _generation) return;

            _result = result;
            HideMessage();
            Diff.SetResult(result, preserveScroll);
            Map.SetResult(result);
            UpdateMap();
            UpdateStatus();

            if (!preserveScroll && result.Blocks.Count > 0) Diff.GoToBlock(0);
            UpdateBlockCounter();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShowMessage("No se pudo comparar: " + ex.Message);
        }
        finally
        {
            if (generation == _generation) SetBusy(false);
        }
    }

    private void ShowBinaryMessage()
    {
        string text;
        try
        {
            long ls = File.Exists(_leftPath) ? new FileInfo(_leftPath).Length : -1;
            long rs = File.Exists(_rightPath) ? new FileInfo(_rightPath).Length : -1;
            string verdict = ls >= 0 && rs >= 0
                ? (FileContentComparer.BytesEqual(_leftPath, _rightPath) ? "Los archivos binarios son idénticos." : "Los archivos binarios son distintos.")
                : "Falta uno de los archivos.";
            text = $"{verdict}\n\nIzquierda: {(ls >= 0 ? FolderNode.FormatSize(ls) : "no existe")}\nDerecha: {(rs >= 0 ? FolderNode.FormatSize(rs) : "no existe")}\n\n(No se muestra una comparación de texto para archivos binarios.)";
        }
        catch (Exception ex)
        {
            text = ex.Message;
        }

        _result = null;
        Diff.SetResult(null, false);
        Map.SetResult(null);
        ShowMessage(text);
        StatsText.Text = "Archivo binario";
    }

    // ---------------------------------------------------------- status/UI

    private void SetBusy(bool busy) => Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;

    private void ShowMessage(string text)
    {
        MessageText.Text = text;
        MessagePanel.Visibility = Visibility.Visible;
    }

    private void HideMessage() => MessagePanel.Visibility = Visibility.Collapsed;

    private void UpdateStatus()
    {
        if (_result is null || _left is null || _right is null) return;
        var st = _result.Stats;

        if (_result.IsIdentical)
        {
            StatsText.Text = _left.Exists && _right.Exists
                ? "✔ Sin diferencias con las opciones actuales."
                : "Falta uno de los archivos.";
        }
        else
        {
            var sb = new StringBuilder();
            sb.Append($"{st.Blocks} bloques: {st.CodeBlocks} de código · {st.CommentBlocks} de comentarios");
            if (st.MixedBlocks > 0) sb.Append($" · {st.MixedBlocks} mixtos");
            sb.Append($"   |   +{st.LinesAdded}  −{st.LinesRemoved}  ~{st.LinesModified} líneas");
            if (st.Approximated) sb.Append("   |   ⚠ diferencia muy grande: resultado aproximado");
            StatsText.Text = sb.ToString();
        }

        string lang = _result.Language?.Name ?? "sin lenguaje";
        InfoText.Text = $"{lang}  |  Izq: {_left.EncodingName} {_left.NewLineName}  ·  Der: {_right.EncodingName} {_right.NewLineName}";
        StatusChanged?.Invoke($"{Title}: {StatsText.Text}");
    }

    private void UpdateBlockCounter()
    {
        int count = _result?.Blocks.Count ?? 0;
        int current = Diff.CurrentBlock;
        BlockCounter.Text = count == 0 ? "0 dif." : $"{Math.Max(0, current) + 1} / {count}";
    }

    private void UpdateMap()
    {
        int rows = Diff.RowCount;
        if (rows <= 0)
        {
            Map.SetViewport(0, 1);
            return;
        }

        Map.SetViewport(Diff.FirstVisibleRow / rows, Math.Min(1, Diff.VisibleRows / rows));
    }

    private void UpdateButtons()
    {
        SaveLeftButton.IsEnabled = _leftDirty;
        SaveRightButton.IsEnabled = _rightDirty;
        UndoButton.IsEnabled = _undo.Count > 0;
        TitleChanged?.Invoke();
    }

    // ------------------------------------------------------------ navigate

    private void Next_Click(object sender, RoutedEventArgs e) => Navigate(forward: true);
    private void Prev_Click(object sender, RoutedEventArgs e) => Navigate(forward: false);

    private void Navigate(bool forward)
    {
        if (_result is null || _result.Blocks.Count == 0) return;
        int count = _result.Blocks.Count;
        int current = Diff.CurrentBlock;
        int target;
        if (current < 0)
        {
            int row = Diff.CaretRow;
            target = forward ? _result.FindBlockAtOrAfter(row) : _result.FindBlockBefore(row);
            if (target < 0) target = forward ? 0 : count - 1;
        }
        else
        {
            target = forward ? (current + 1) % count : (current - 1 + count) % count;
        }

        Diff.GoToBlock(target);
        Diff.Focus();
    }

    private void View_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.F8 || (alt && key == Key.Down))
        {
            Navigate(forward: !shift);
            e.Handled = true;
        }
        else if (alt && key == Key.Up)
        {
            Navigate(forward: false);
            e.Handled = true;
        }
        else if (ctrl && key == Key.S)
        {
            SaveAll();
            e.Handled = true;
        }
        else if (ctrl && key == Key.Z && !FindBox.IsKeyboardFocusWithin)
        {
            Undo_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (ctrl && key == Key.F)
        {
            FindBox.Focus();
            FindBox.SelectAll();
            e.Handled = true;
        }
        else if (key == Key.F3)
        {
            Find(forward: !shift);
            e.Handled = true;
        }
    }

    // ---------------------------------------------------------------- find

    private void FindBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Find(forward: (Keyboard.Modifiers & ModifierKeys.Shift) == 0);
            e.Handled = true;
        }
    }

    private void Find_Click(object sender, RoutedEventArgs e) => Find(forward: true);

    private void Find(bool forward)
    {
        string text = FindBox.Text;
        if (_result is null || text.Length == 0) return;

        var rows = _result.Rows;
        int n = rows.Length;
        if (n == 0) return;

        int start = Diff.CaretRow;
        for (int i = 1; i <= n; i++)
        {
            int r = forward ? (start + i) % n : ((start - i) % n + n) % n;
            var row = rows[r];
            if ((row.Left >= 0 && _result.LeftLines[row.Left].Contains(text, StringComparison.OrdinalIgnoreCase)) ||
                (row.Right >= 0 && _result.RightLines[row.Right].Contains(text, StringComparison.OrdinalIgnoreCase)))
            {
                Diff.GoToRow(r);
                return;
            }
        }

        StatusChanged?.Invoke($"No se encontró «{text}».");
    }

    // ------------------------------------------------------------- merging

    private void CopyRight_Click(object sender, RoutedEventArgs e) => CopyCurrent(toRight: true);
    private void CopyLeft_Click(object sender, RoutedEventArgs e) => CopyCurrent(toRight: false);

    private void CopyCurrent(bool toRight)
    {
        if (_result is null || _result.Blocks.Count == 0) return;
        int block = Diff.CurrentBlock >= 0 ? Diff.CurrentBlock : _result.FindBlockAtOrAfter(Diff.CaretRow);
        if (block < 0) return;
        CopyBlock(block, toRight);
    }

    private void CopyBlock(int blockIndex, bool toRight)
    {
        if (_result is null || _left is null || _right is null) return;
        if (blockIndex < 0 || blockIndex >= _result.Blocks.Count) return;

        var b = _result.Blocks[blockIndex];
        var src = toRight ? _left : _right;
        var dst = toRight ? _right : _left;
        int sStart = toRight ? b.LeftStart : b.RightStart;
        int sCount = toRight ? b.LeftCount : b.RightCount;
        int dStart = toRight ? b.RightStart : b.LeftStart;
        int dCount = toRight ? b.RightCount : b.LeftCount;

        if (dst.Path is null)
        {
            ShowMessage("El archivo de destino no tiene ruta.");
            return;
        }

        var merged = new List<string>(dst.Lines.Length - dCount + sCount);
        merged.AddRange(dst.Lines.Take(dStart));
        merged.AddRange(src.Lines.Skip(sStart).Take(sCount));
        merged.AddRange(dst.Lines.Skip(dStart + dCount));

        _undo.Push((dst, dst.Lines));
        dst.Lines = merged.ToArray();
        if (toRight) _rightDirty = true; else _leftDirty = true;
        UpdateButtons();

        int keep = Math.Min(blockIndex, Math.Max(0, _result.Blocks.Count - 1));
        _ = CompareAfterEditAsync(keep);
    }

    private async Task CompareAfterEditAsync(int blockToSelect)
    {
        await CompareAsync(preserveScroll: true);
        if (_result is not null && _result.Blocks.Count > 0)
            Diff.CurrentBlock = Math.Min(blockToSelect, _result.Blocks.Count - 1);
        UpdateBlockCounter();
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_undo.Count == 0) return;
        var (doc, lines) = _undo.Pop();
        doc.Lines = lines;

        bool stillDirty = _undo.Any(x => ReferenceEquals(x.Doc, doc));
        if (ReferenceEquals(doc, _left)) _leftDirty = stillDirty;
        else _rightDirty = stillDirty;

        UpdateButtons();
        _ = CompareAfterEditAsync(Math.Max(0, Diff.CurrentBlock));
    }

    // -------------------------------------------------------------- saving

    private void SaveLeft_Click(object sender, RoutedEventArgs e) => Save(left: true);
    private void SaveRight_Click(object sender, RoutedEventArgs e) => Save(left: false);

    public bool SaveAll()
    {
        bool ok = true;
        if (_leftDirty) ok &= Save(left: true);
        if (_rightDirty) ok &= Save(left: false);
        return ok;
    }

    private bool Save(bool left)
    {
        var doc = left ? _left : _right;
        if (doc?.Path is null) return false;

        try
        {
            string? dir = Path.GetDirectoryName(doc.Path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            doc.Save();
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), "No se pudo guardar:\n" + ex.Message, "Code Compare", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        if (left) _leftDirty = false; else _rightDirty = false;

        // Undo entries refer to the previous disk state; drop the ones of the saved document.
        var remaining = _undo.Reverse().Where(x => !ReferenceEquals(x.Doc, doc)).ToList();
        _undo.Clear();
        foreach (var item in remaining) _undo.Push(item);

        UpdateButtons();
        StatusChanged?.Invoke($"Guardado: {doc.Path}");
        FileSaved?.Invoke(doc.Path);
        return true;
    }

    private void Reload_Click(object sender, RoutedEventArgs e) => _ = LoadAsync();

    // -------------------------------------------------------------- export

    private void ExportPatch_Click(object sender, RoutedEventArgs e)
    {
        if (_result is null || _result.IsIdentical)
        {
            StatusChanged?.Invoke("No hay diferencias que exportar.");
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Exportar diferencias",
            FileName = Path.GetFileNameWithoutExtension(_rightPath) + ".patch",
            Filter = "Parche (*.patch;*.diff)|*.patch;*.diff|Todos los archivos|*.*",
        };

        if (dialog.ShowDialog() != true) return;

        string patch = UnifiedDiffWriter.Write(_result, "a/" + Path.GetFileName(_leftPath), "b/" + Path.GetFileName(_rightPath));
        File.WriteAllText(dialog.FileName, patch, new UTF8Encoding(false));
        StatusChanged?.Invoke($"Parche guardado en {dialog.FileName}");
    }

    public void Shutdown()
    {
        _generation++;
        _cts?.Cancel();
    }
}
