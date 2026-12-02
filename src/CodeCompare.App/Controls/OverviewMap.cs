using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using CodeCompare.App.Services;
using CodeCompare.Core.Text;

namespace CodeCompare.App.Controls;

/// <summary>A narrow ruler next to the scroll bar that shows where the changes are (code vs comments) and the visible area.</summary>
public sealed class OverviewMap : FrameworkElement
{
    private TextDiffResult? _result;
    private double _viewTop, _viewHeight;
    private bool _dragging;

    public OverviewMap()
    {
        Width = 16;
        ClipToBounds = true;
        ThemeManager.Changed += () => Dispatcher.Invoke(InvalidateVisual);
    }

    /// <summary>Raised with a value in [0,1] when the user clicks or drags on the map.</summary>
    public event Action<double>? Navigate;

    public void SetResult(TextDiffResult? result)
    {
        _result = result;
        InvalidateVisual();
    }

    /// <summary>Visible region as fractions of the whole document.</summary>
    public void SetViewport(double top, double height)
    {
        _viewTop = top;
        _viewHeight = height;
        InvalidateVisual();
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);

    protected override void OnRender(DrawingContext dc)
    {
        var palette = ThemeManager.Palette;
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(DiffPalette.B(palette.GutterBackground), null, new Rect(0, 0, w, h));
        if (_result is null || _result.Rows.Length == 0 || h <= 0) return;

        double total = _result.Rows.Length;
        double lastBottom = -1;
        Brush code = DiffPalette.B(palette.CodeModifiedStrong);
        Brush comment = DiffPalette.B(palette.CommentModifiedStrong);
        Brush added = DiffPalette.B(palette.CodeAddedStrong);
        Brush removed = DiffPalette.B(palette.CodeRemovedStrong);

        foreach (var b in _result.Blocks)
        {
            double y = b.FirstRow / total * h;
            double height = Math.Max(2, b.RowCount / total * h);
            if (y + height <= lastBottom) continue; // already covered at this pixel density
            lastBottom = y + height;

            Brush brush = b.Category == ChangeCategory.Comment ? comment
                : b.LeftCount == 0 ? added
                : b.RightCount == 0 ? removed
                : code;

            // Left half: left side exists; right half: right side exists. Colored halves hint what happened.
            dc.DrawRectangle(brush, null, new Rect(2, y, w - 4, height));
        }

        double vt = _viewTop * h;
        double vh = Math.Max(6, _viewHeight * h);
        var overlay = new SolidColorBrush(Color.FromArgb(0x38, palette.EditorForeground.R, palette.EditorForeground.G, palette.EditorForeground.B));
        dc.DrawRectangle(overlay, new Pen(DiffPalette.B(palette.GutterForeground), 0.8), new Rect(0.5, vt, w - 1, vh));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _dragging = true;
        CaptureMouse();
        Report(e.GetPosition(this).Y);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging) Report(e.GetPosition(this).Y);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        _dragging = false;
        ReleaseMouseCapture();
    }

    private void Report(double y)
    {
        if (ActualHeight <= 0) return;
        Navigate?.Invoke(Math.Clamp(y / ActualHeight, 0, 1));
    }
}
