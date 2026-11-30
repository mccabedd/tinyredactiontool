using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;

namespace TinyRedaction.Desktop;

// 3.6.0 candidate 5 (owner, 30 Nov 2026): Compare, on a Grab and Translate tab. The untouched original sits on the left,
// read-only, drawn with the editor's own zoom and pan (the translation on the right), so both move together: the wheel,
// Shift+wheel and Ctrl+wheel here do what they do there, and dragging pans both.
internal sealed class CompareSurface : FrameworkElement
{
    private PreviewSurface? preview;
    private Point? dragFrom;
    private BitmapSource? original;
    internal BitmapSource? Original { get => original; set { original = value; InvalidateVisual(); } }
    internal PreviewSurface? Preview
    {
        get => preview;
        set
        {
            if (preview != null) preview.ViewportChanged -= InvalidateVisual;
            preview = value;
            if (preview != null) preview.ViewportChanged += InvalidateVisual;
            InvalidateVisual();
        }
    }
    public CompareSurface() { ClipToBounds = true; Focusable = false; Cursor = Cursors.SizeAll; ToolTip = "The Original (Read Only). The Wheel Scrolls, Ctrl+Wheel Zooms, Dragging Pans: Both Sides Move Together."; }

    // Where the original is drawn: over the whole picture the translation is laid on, as the editor places it.
    internal Rect? Placement => preview?.Project.Media is { } media && Original != null ? preview.ScreenRect(new MediaRect(0, 0, media.Width, media.Height)) : null;

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(TryFindResource("CanvasBackdrop") as Brush ?? new SolidColorBrush(Color.FromRgb(15, 17, 21)), null, new Rect(RenderSize));
        if (Original != null && Placement is { } at)
        {
            RenderOptions.SetBitmapScalingMode(this, at.Width >= Original.PixelWidth ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
            dc.DrawImage(Original, at);
        }
        var label = new FormattedText("Original", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 12, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)), null, new Rect(8, 8, label.Width + 12, label.Height + 6), 3, 3);
        dc.DrawText(label, new Point(14, 11));
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        preview?.Wheel(e.Delta, Keyboard.Modifiers, e.GetPosition(this));
        e.Handled = true;
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (preview == null) return;
        dragFrom = e.GetPosition(this); CaptureMouse(); e.Handled = true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (dragFrom is not { } from || preview == null) return;
        var now = e.GetPosition(this);
        preview.PanBy(now - from); dragFrom = now;
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { dragFrom = null; ReleaseMouseCapture(); }
    protected override void OnLostMouseCapture(MouseEventArgs e) => dragFrom = null;
}
