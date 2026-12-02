using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CodeCompare.App.Services;
using CodeCompare.Core.Text;

namespace CodeCompare.App.Controls;

/// <summary>
/// Side by side diff viewer. It draws only the visible rows (custom rendering + <see cref="IScrollInfo"/>),
/// so files with millions of lines scroll smoothly. Code and comment changes use different color families.
/// </summary>
public sealed class DiffView : FrameworkElement, IScrollInfo
{
    private const double MidWidth = 46;

    private readonly struct Slice
    {
        public Slice(string text, int[] map, int processed, int endCol)
        {
            Text = text;
            Map = map;
            Processed = processed;
            EndCol = endCol;
        }

        public string Text { get; }
        private int[] Map { get; }
        private int Processed { get; }
        private int EndCol { get; }

        public int ColOf(int charIndex) => charIndex < Processed ? Map[charIndex] : EndCol;
    }

    private TextDiffResult? _result;
    private LineScanner _scanLeft = new(null);
    private LineScanner _scanRight = new(null);

    private Typeface _typeface = new("Consolas");
    private double _fontSize = 13;
    private int _tabWidth = 4;
    private double _charWidth = 8;
    private double _lineHeight = 18;
    private double _dpi = 1;
    private bool _syntaxColors = true;

    private double _gutterWidth = 50;
    private double _paneWidth = 300;
    private int _maxCols = 80;

    private double _hOffset, _vOffset;
    private Size _extent, _viewport;
    private ScrollViewer? _owner;

    private int _caretRow = -1, _anchorRow = -1, _selSide;
    private int _currentBlock = -1;
    private bool _dragging;

    // brushes
    private Brush _bg = Brushes.White, _fg = Brushes.Black, _gutterBg = Brushes.LightGray, _gutterFg = Brushes.Gray;
    private Brush _filler = Brushes.LightGray, _selection = Brushes.Transparent, _commentFg = Brushes.Green, _stringFg = Brushes.Brown;
    private Pen _blockPen = new(Brushes.Orange, 1.6);
    private Pen _sepPen = new(Brushes.Gray, 1);

    public DiffView()
    {
        Focusable = true;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        FocusVisualStyle = null;
        UseLayoutRounding = true;
        ThemeManager.Changed += OnThemeChanged;
        Unloaded += (_, _) => ThemeManager.Changed -= OnThemeChanged;
        RefreshBrushes();
        UpdateMetrics();
    }

    public event EventHandler? ViewChanged;
    public event Action<int, bool>? CopyBlockRequested;
    public event Action<int>? CurrentBlockChanged;

    public bool AllowMerge { get; set; }

    public TextDiffResult? Result => _result;

    public int CurrentBlock
    {
        get => _currentBlock;
        set
        {
            if (_currentBlock == value) return;
            _currentBlock = value;
            InvalidateVisual();
            CurrentBlockChanged?.Invoke(value);
        }
    }

    public int RowCount => _result?.Rows.Length ?? 0;
    public double FirstVisibleRow => _lineHeight <= 0 ? 0 : _vOffset / _lineHeight;
    public double VisibleRows => _lineHeight <= 0 ? 0 : _viewport.Height / _lineHeight;

    // ------------------------------------------------------------ public API

    public void ApplySettings(string fontFamily, double fontSize, int tabWidth, bool syntaxColors)
    {
        try
        {
            _typeface = new Typeface(new FontFamily(fontFamily), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        }
        catch
        {
            _typeface = new Typeface("Consolas");
        }

        _fontSize = Math.Clamp(fontSize, 6, 48);
        _tabWidth = Math.Clamp(tabWidth, 1, 16);
        _syntaxColors = syntaxColors;
        UpdateMetrics();
        RecomputeContentSize();
        UpdateScrollInfo();
        InvalidateVisual();
    }

    public void SetResult(TextDiffResult? result, bool preserveScroll)
    {
        _result = result;
        _scanLeft = new LineScanner(result?.Language);
        _scanRight = new LineScanner(result?.Language);

        if (!preserveScroll)
        {
            _hOffset = 0;
            _vOffset = 0;
            _caretRow = _anchorRow = -1;
            _currentBlock = -1;
        }
        else if (_currentBlock >= (result?.Blocks.Count ?? 0))
        {
            _currentBlock = (result?.Blocks.Count ?? 0) - 1;
        }

        RecomputeContentSize();
        UpdateScrollInfo();
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    public void GoToBlock(int index)
    {
        if (_result is null || index < 0 || index >= _result.Blocks.Count) return;
        CurrentBlock = index;
        var b = _result.Blocks[index];
        double top = b.FirstRow * _lineHeight;
        double bottom = (b.FirstRow + b.RowCount) * _lineHeight;
        if (top < _vOffset || bottom > _vOffset + _viewport.Height)
            SetVerticalOffset(top - Math.Max(0, (_viewport.Height - (bottom - top)) / 3));

        _caretRow = b.FirstRow;
        _anchorRow = _caretRow;
        InvalidateVisual();
    }

    public void GoToRow(int row, bool select = true)
    {
        if (_result is null || _result.Rows.Length == 0) return;
        row = Math.Clamp(row, 0, _result.Rows.Length - 1);
        EnsureRowVisible(row, center: true);
        if (select)
        {
            _caretRow = _anchorRow = row;
            InvalidateVisual();
        }
    }

    /// <summary>Row of the caret (or first visible row when there is none).</summary>
    public int CaretRow => _caretRow >= 0 ? _caretRow : (int)FirstVisibleRow;

    public string GetSelectedText()
    {
        if (_result is null || _caretRow < 0) return string.Empty;
        int from = Math.Min(_anchorRow, _caretRow), to = Math.Max(_anchorRow, _caretRow);
        var sb = new StringBuilder();
        for (int r = from; r <= to && r < _result.Rows.Length; r++)
        {
            int idx = _selSide == 0 ? _result.Rows[r].Left : _result.Rows[r].Right;
            if (idx < 0) continue;
            sb.AppendLine((_selSide == 0 ? _result.LeftLines : _result.RightLines)[idx]);
        }

        return sb.ToString();
    }

    // ------------------------------------------------------------- metrics

    private void OnThemeChanged()
    {
        Dispatcher.Invoke(() =>
        {
            RefreshBrushes();
            InvalidateVisual();
        });
    }

    private void RefreshBrushes()
    {
        var p = ThemeManager.Palette;
        _bg = DiffPalette.B(p.EditorBackground);
        _fg = DiffPalette.B(p.EditorForeground);
        _gutterBg = DiffPalette.B(p.GutterBackground);
        _gutterFg = DiffPalette.B(p.GutterForeground);
        _filler = DiffPalette.B(p.Filler);
        _selection = DiffPalette.B(p.SelectionRows);
        _commentFg = DiffPalette.B(p.CommentText);
        _stringFg = DiffPalette.B(p.StringText);
        _blockPen = new Pen(DiffPalette.B(p.BlockBorder), 1.6);
        _blockPen.Freeze();
        _sepPen = new Pen(DiffPalette.B(p.GutterForeground), 0.6);
        _sepPen.Freeze();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateMetrics();
        InvalidateVisual();
    }

    private FormattedText MakeText(string text, Brush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, _fontSize, brush, _dpi);

    private void UpdateMetrics()
    {
        _dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var probe = MakeText(new string('0', 40), Brushes.Black);
        _charWidth = Math.Max(1, probe.WidthIncludingTrailingWhitespace / 40);
        _lineHeight = Math.Ceiling(probe.Height) + 2;
    }

    private void RecomputeContentSize()
    {
        int rows = _result?.Rows.Length ?? 0;
        int lines = Math.Max(_result?.LeftLines.Length ?? 0, _result?.RightLines.Length ?? 0);
        int digits = Math.Max(3, Math.Max(1, lines).ToString(CultureInfo.InvariantCulture).Length);
        _gutterWidth = Math.Ceiling(digits * _charWidth + 16);

        int max = 20;
        if (_result is not null)
        {
            max = Math.Max(MaxColumns(_result.LeftLines), MaxColumns(_result.RightLines));
        }

        _maxCols = max;
        _extent = new Size(_maxCols * _charWidth + 24, rows * _lineHeight);
    }

    private int MaxColumns(string[] lines)
    {
        int max = 0;
        foreach (var line in lines)
        {
            int len = line.Length;
            if (len * _tabWidth < max) continue; // cannot beat the current maximum even if full of tabs
            int cols = len;
            if (line.Contains('\t'))
            {
                cols = 0;
                foreach (char c in line) cols += c == '\t' ? _tabWidth - (cols % _tabWidth) : 1;
            }

            if (cols > max) max = cols;
        }

        return max;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = double.IsInfinity(availableSize.Width) ? 800 : availableSize.Width;
        double h = double.IsInfinity(availableSize.Height) ? 500 : availableSize.Height;
        return new Size(w, h);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateScrollInfo();
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateScrollInfo()
    {
        _paneWidth = Math.Max(40, (ActualWidth - 2 * _gutterWidth - MidWidth) / 2);
        var viewport = new Size(_paneWidth, ActualHeight);
        _viewport = viewport;
        _hOffset = Math.Clamp(_hOffset, 0, Math.Max(0, _extent.Width - viewport.Width));
        _vOffset = Math.Clamp(_vOffset, 0, Math.Max(0, _extent.Height - viewport.Height));
        _owner?.InvalidateScrollInfo();
    }

    // -------------------------------------------------------------- render

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(_bg, null, new Rect(0, 0, w, h));
        if (_result is null || _result.Rows.Length == 0 || w < 10 || h < 10) return;

        var palette = ThemeManager.Palette;
        var rows = _result.Rows;

        double leftTextX = _gutterWidth;
        double midX = _gutterWidth + _paneWidth;
        double rightGutterX = midX + MidWidth;
        double rightTextX = rightGutterX + _gutterWidth;
        double rightPaneWidth = Math.Max(10, w - rightTextX);

        int first = Math.Max(0, (int)(_vOffset / _lineHeight));
        int last = Math.Min(rows.Length - 1, (int)((_vOffset + h) / _lineHeight));
        int firstCol = (int)(_hOffset / _charWidth);
        int viewCols = (int)(Math.Max(_paneWidth, rightPaneWidth) / _charWidth) + 3;
        double xShift = _hOffset - firstCol * _charWidth;

        // 1. gutters and middle column backgrounds
        dc.DrawRectangle(_gutterBg, null, new Rect(0, 0, _gutterWidth, h));
        dc.DrawRectangle(_gutterBg, null, new Rect(rightGutterX, 0, _gutterWidth, h));
        dc.DrawRectangle(_gutterBg, null, new Rect(midX, 0, MidWidth, h));

        for (int r = first; r <= last; r++)
        {
            var row = rows[r];
            double y = r * _lineHeight - _vOffset;
            bool comment = row.Category == ChangeCategory.Comment;

            // row backgrounds
            Brush? leftBg = null, rightBg = null, stripe = null;
            switch (row.Kind)
            {
                case RowKind.Modified:
                    leftBg = rightBg = DiffPalette.B(comment ? palette.CommentModified : palette.CodeModified);
                    stripe = DiffPalette.B(comment ? palette.CommentModifiedStrong : palette.CodeModifiedStrong);
                    break;
                case RowKind.Removed:
                    leftBg = DiffPalette.B(comment ? palette.CommentRemoved : palette.CodeRemoved);
                    rightBg = _filler;
                    stripe = DiffPalette.B(comment ? palette.CommentRemovedStrong : palette.CodeRemovedStrong);
                    break;
                case RowKind.Added:
                    rightBg = DiffPalette.B(comment ? palette.CommentAdded : palette.CodeAdded);
                    leftBg = _filler;
                    stripe = DiffPalette.B(comment ? palette.CommentAddedStrong : palette.CodeAddedStrong);
                    break;
                case RowKind.Ignored:
                    if (row.Left < 0) leftBg = _filler;
                    if (row.Right < 0) rightBg = _filler;
                    break;
            }

            if (leftBg is not null) dc.DrawRectangle(leftBg, null, new Rect(leftTextX, y, _paneWidth, _lineHeight));
            if (rightBg is not null) dc.DrawRectangle(rightBg, null, new Rect(rightTextX, y, rightPaneWidth, _lineHeight));

            if (stripe is not null)
            {
                dc.DrawRectangle(stripe, null, new Rect(0, y, 3, _lineHeight));
                dc.DrawRectangle(stripe, null, new Rect(rightGutterX, y, 3, _lineHeight));
                dc.DrawRectangle(stripe, null, new Rect(midX + MidWidth / 2 - 2, y, 4, _lineHeight));
            }
        }

        // 2. text, inline highlights and line numbers
        dc.PushClip(new RectangleGeometry(new Rect(leftTextX, 0, _paneWidth, h)));
        for (int r = first; r <= last; r++)
            DrawSide(dc, r, true, leftTextX - xShift, firstCol, viewCols, palette);
        dc.Pop();

        dc.PushClip(new RectangleGeometry(new Rect(rightTextX, 0, rightPaneWidth, h)));
        for (int r = first; r <= last; r++)
            DrawSide(dc, r, false, rightTextX - xShift, firstCol, viewCols, palette);
        dc.Pop();

        for (int r = first; r <= last; r++)
        {
            var row = rows[r];
            double y = r * _lineHeight - _vOffset;
            if (row.Left >= 0) DrawLineNumber(dc, row.Left + 1, _gutterWidth - 6, y);
            if (row.Right >= 0) DrawLineNumber(dc, row.Right + 1, rightGutterX + _gutterWidth - 6, y);
        }

        // 3. merge arrows for each visible block
        if (AllowMerge)
        {
            int bi = _result.FindBlockAtOrAfter(first);
            while (bi >= 0 && bi < _result.Blocks.Count && _result.Blocks[bi].FirstRow <= last)
            {
                var b = _result.Blocks[bi];
                double y = b.FirstRow * _lineHeight - _vOffset;
                DrawArrow(dc, "◀", midX + 4, y);
                DrawArrow(dc, "▶", midX + MidWidth - 4 - ArrowWidth, y);
                bi++;
            }
        }

        // 4. selection overlay
        if (_caretRow >= 0)
        {
            int from = Math.Min(_anchorRow, _caretRow), to = Math.Max(_anchorRow, _caretRow);
            from = Math.Max(from, first);
            to = Math.Min(to, last);
            if (to >= from)
            {
                double x = _selSide == 0 ? leftTextX : rightTextX;
                double width = _selSide == 0 ? _paneWidth : rightPaneWidth;
                dc.DrawRectangle(_selection, null, new Rect(x, from * _lineHeight - _vOffset, width, (to - from + 1) * _lineHeight));
            }
        }

        // 5. current block outline
        if (_currentBlock >= 0 && _currentBlock < _result.Blocks.Count)
        {
            var b = _result.Blocks[_currentBlock];
            double top = b.FirstRow * _lineHeight - _vOffset;
            double height = b.RowCount * _lineHeight;
            if (top < h && top + height > 0)
                dc.DrawRectangle(null, _blockPen, new Rect(0.8, top, w - 1.6, height));
        }

        // separators
        dc.DrawLine(_sepPen, new Point(midX, 0), new Point(midX, h));
        dc.DrawLine(_sepPen, new Point(rightGutterX, 0), new Point(rightGutterX, h));
    }

    private const double ArrowWidth = 14;

    private void DrawArrow(DrawingContext dc, string glyph, double x, double y)
    {
        var rect = new Rect(x, y + 1, ArrowWidth, _lineHeight - 2);
        dc.DrawRoundedRectangle(_bg, new Pen(_gutterFg, 0.6), rect, 2, 2);
        var ft = MakeText(glyph, _fg);
        ft.SetFontSize(Math.Max(7, _fontSize * 0.7));
        dc.DrawText(ft, new Point(x + (ArrowWidth - ft.Width) / 2, y + (_lineHeight - ft.Height) / 2));
    }

    private void DrawLineNumber(DrawingContext dc, int number, double rightX, double y)
    {
        var ft = MakeText(number.ToString(CultureInfo.InvariantCulture), _gutterFg);
        dc.DrawText(ft, new Point(rightX - ft.Width, y + (_lineHeight - ft.Height) / 2));
    }

    private void DrawSide(DrawingContext dc, int rowIndex, bool left, double originX, int firstCol, int viewCols, DiffPalette palette)
    {
        var res = _result!;
        var row = res.Rows[rowIndex];
        int idx = left ? row.Left : row.Right;
        if (idx < 0) return;

        string line = (left ? res.LeftLines : res.RightLines)[idx];
        if (line.Length == 0) return;

        double y = rowIndex * _lineHeight - _vOffset;
        var slice = BuildSlice(line, firstCol, viewCols);
        if (slice.Text.Length == 0) return;

        // Inline (token level) highlights for modified rows.
        if (row.Kind == RowKind.Modified)
        {
            var inline = res.GetInline(rowIndex);
            var spans = left ? inline.Left : inline.Right;
            foreach (var s in spans)
            {
                int c0 = slice.ColOf(s.Start) - firstCol;
                int c1 = slice.ColOf(s.Start + s.Length) - firstCol;
                c0 = Math.Max(0, c0);
                c1 = Math.Min(viewCols, c1);
                if (c1 <= c0) continue;

                Color color = s.Kind == SegmentKind.Comment
                    ? (left ? palette.CommentRemovedStrong : palette.CommentAddedStrong)
                    : (left ? palette.CodeRemovedStrong : palette.CodeAddedStrong);
                dc.DrawRectangle(DiffPalette.B(color), null, new Rect(originX + c0 * _charWidth, y, (c1 - c0) * _charWidth, _lineHeight));
            }
        }

        var ft = MakeText(slice.Text, _fg);
        ft.MaxLineCount = 1;
        ft.Trimming = TextTrimming.None;

        if (_syntaxColors)
        {
            var scanner = left ? _scanLeft : _scanRight;
            if (scanner.IsActive)
            {
                int state = (left ? res.LeftStates : res.RightStates)[idx];
                scanner.Scan(line, state);
                foreach (var seg in scanner.Segments)
                {
                    if (seg.Kind == SegmentKind.Code) continue;
                    int c0 = Math.Max(0, slice.ColOf(seg.Start) - firstCol);
                    int c1 = Math.Min(slice.Text.Length, slice.ColOf(seg.End) - firstCol);
                    if (c1 > c0)
                        ft.SetForegroundBrush(seg.Kind == SegmentKind.Comment ? _commentFg : _stringFg, c0, c1 - c0);
                }
            }
        }

        dc.DrawText(ft, new Point(originX, y + (_lineHeight - ft.Height) / 2));
    }

    /// <summary>Expands tabs and keeps only the columns that are visible, so very long lines stay cheap.</summary>
    private Slice BuildSlice(string line, int firstCol, int viewCols)
    {
        int limit = firstCol + viewCols;
        var sb = new StringBuilder(Math.Min(line.Length, viewCols) + 4);
        var map = new int[Math.Min(line.Length, limit) + 1];
        int col = 0, i = 0;

        for (; i < line.Length && col < limit; i++)
        {
            map[i] = col;
            char c = line[i];
            if (c == '\t')
            {
                int width = _tabWidth - (col % _tabWidth);
                for (int k = 0; k < width; k++)
                {
                    int cc = col + k;
                    if (cc >= firstCol && cc < limit) sb.Append(' ');
                }

                col += width;
            }
            else
            {
                if (col >= firstCol) sb.Append(c < ' ' ? ' ' : c);
                col++;
            }
        }

        return new Slice(sb.ToString(), map, i, col);
    }

    // -------------------------------------------------------------- input

    private int RowAt(double y)
    {
        if (_result is null) return -1;
        int r = (int)((y + _vOffset) / _lineHeight);
        return Math.Clamp(r, 0, _result.Rows.Length - 1);
    }

    private double MidX => _gutterWidth + _paneWidth;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (_result is null || _result.Rows.Length == 0) return;

        var p = e.GetPosition(this);
        int row = RowAt(p.Y);

        if (p.X >= MidX && p.X < MidX + MidWidth)
        {
            if (AllowMerge && HitArrow(p, row, out int block, out bool toRight))
            {
                CurrentBlock = block;
                CopyBlockRequested?.Invoke(block, toRight);
            }
            else if (_result.Rows[row].Block >= 0)
            {
                CurrentBlock = _result.Rows[row].Block;
            }

            e.Handled = true;
            return;
        }

        _selSide = p.X < MidX ? 0 : 1;
        bool extend = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 && _caretRow >= 0;
        _caretRow = row;
        if (!extend) _anchorRow = row;
        if (_result.Rows[row].Block >= 0) CurrentBlock = _result.Rows[row].Block;

        _dragging = true;
        CaptureMouse();
        InvalidateVisual();
    }

    private bool HitArrow(Point p, int row, out int block, out bool toRight)
    {
        block = -1;
        toRight = false;
        var rowInfo = _result!.Rows[row];
        if (rowInfo.Block < 0) return false;
        var b = _result.Blocks[rowInfo.Block];
        if (b.FirstRow != row) return false;

        double xLeftArrow = MidX + 4;
        double xRightArrow = MidX + MidWidth - 4 - ArrowWidth;
        if (p.X >= xLeftArrow && p.X <= xLeftArrow + ArrowWidth)
        {
            block = rowInfo.Block;
            toRight = false; // right -> left
            return true;
        }

        if (p.X >= xRightArrow && p.X <= xRightArrow + ArrowWidth)
        {
            block = rowInfo.Block;
            toRight = true; // left -> right
            return true;
        }

        return false;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_result is null) return;
        var p = e.GetPosition(this);

        if (_dragging)
        {
            _caretRow = RowAt(p.Y);
            if (p.Y < 0) SetVerticalOffset(_vOffset - _lineHeight);
            else if (p.Y > ActualHeight) SetVerticalOffset(_vOffset + _lineHeight);
            InvalidateVisual();
            return;
        }

        bool overArrow = AllowMerge && p.X >= MidX && p.X < MidX + MidWidth && _result.Rows.Length > 0 && HitArrow(p, RowAt(p.Y), out _, out _);
        Cursor = overArrow ? Cursors.Hand : Cursors.IBeam;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragging)
        {
            _dragging = false;
            ReleaseMouseCapture();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_result is null || _result.Rows.Length == 0) return;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        int rows = _result.Rows.Length;
        int page = Math.Max(1, (int)VisibleRows - 1);
        int caret = _caretRow < 0 ? (int)FirstVisibleRow : _caretRow;
        int target = caret;

        switch (e.Key)
        {
            case Key.Down: target = caret + 1; break;
            case Key.Up: target = caret - 1; break;
            case Key.PageDown: target = caret + page; break;
            case Key.PageUp: target = caret - page; break;
            case Key.Home when ctrl: target = 0; break;
            case Key.End when ctrl: target = rows - 1; break;
            case Key.Left: SetHorizontalOffset(_hOffset - _charWidth * 4); e.Handled = true; return;
            case Key.Right: SetHorizontalOffset(_hOffset + _charWidth * 4); e.Handled = true; return;
            case Key.A when ctrl:
                _anchorRow = 0;
                _caretRow = rows - 1;
                InvalidateVisual();
                e.Handled = true;
                return;
            case Key.C when ctrl:
                var text = GetSelectedText();
                if (text.Length > 0) Clipboard.SetText(text);
                e.Handled = true;
                return;
            default: return;
        }

        target = Math.Clamp(target, 0, rows - 1);
        _caretRow = target;
        if (!shift) _anchorRow = target;
        if (_anchorRow < 0) _anchorRow = target;
        EnsureRowVisible(target, center: false);
        if (_result.Rows[target].Block >= 0) CurrentBlock = _result.Rows[target].Block;
        InvalidateVisual();
        e.Handled = true;
    }

    private void EnsureRowVisible(int row, bool center)
    {
        double top = row * _lineHeight;
        double bottom = top + _lineHeight;
        if (center)
        {
            SetVerticalOffset(top - (_viewport.Height - _lineHeight) / 2);
        }
        else if (top < _vOffset)
        {
            SetVerticalOffset(top);
        }
        else if (bottom > _vOffset + _viewport.Height)
        {
            SetVerticalOffset(bottom - _viewport.Height);
        }
    }

    // ----------------------------------------------------------- IScrollInfo

    public bool CanVerticallyScroll { get; set; } = true;
    public bool CanHorizontallyScroll { get; set; } = true;
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _hOffset;
    public double VerticalOffset => _vOffset;

    public ScrollViewer? ScrollOwner
    {
        get => _owner;
        set => _owner = value;
    }

    public void LineUp() => SetVerticalOffset(_vOffset - _lineHeight);
    public void LineDown() => SetVerticalOffset(_vOffset + _lineHeight);
    public void LineLeft() => SetHorizontalOffset(_hOffset - _charWidth * 3);
    public void LineRight() => SetHorizontalOffset(_hOffset + _charWidth * 3);
    public void PageUp() => SetVerticalOffset(_vOffset - _viewport.Height + _lineHeight);
    public void PageDown() => SetVerticalOffset(_vOffset + _viewport.Height - _lineHeight);
    public void PageLeft() => SetHorizontalOffset(_hOffset - _viewport.Width);
    public void PageRight() => SetHorizontalOffset(_hOffset + _viewport.Width);
    public void MouseWheelUp() => SetVerticalOffset(_vOffset - _lineHeight * 3);
    public void MouseWheelDown() => SetVerticalOffset(_vOffset + _lineHeight * 3);
    public void MouseWheelLeft() => SetHorizontalOffset(_hOffset - _charWidth * 6);
    public void MouseWheelRight() => SetHorizontalOffset(_hOffset + _charWidth * 6);

    public void SetHorizontalOffset(double offset)
    {
        offset = Math.Clamp(offset, 0, Math.Max(0, _extent.Width - _viewport.Width));
        if (Math.Abs(offset - _hOffset) < 0.01) return;
        _hOffset = offset;
        _owner?.InvalidateScrollInfo();
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetVerticalOffset(double offset)
    {
        offset = Math.Clamp(offset, 0, Math.Max(0, _extent.Height - _viewport.Height));
        offset = Math.Round(offset);
        if (Math.Abs(offset - _vOffset) < 0.01) return;
        _vOffset = offset;
        _owner?.InvalidateScrollInfo();
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    public Rect MakeVisible(Visual visual, Rect rectangle) => rectangle;
}
