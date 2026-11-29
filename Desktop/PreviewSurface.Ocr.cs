using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TinyRedaction.Core;

namespace TinyRedaction.Desktop;

// 3.6.0 (specs/03 M2): the OCR tool. A rectangle is chosen with the shared drag or click-click gesture
// (Core/RectangleSelection), in media pixels inside the shown (cropped) picture. MainWindow freezes the composited
// pixels as soon as the selection is made; the dimming, the box and the confirmation drawn here are never read.
public partial class PreviewSurface
{
    private RectangleSelection? ocrGesture;
    private MediaRect? ocrArea;
    private Point ocrLast;
    /// <summary>The selection while it is drawn and once it is made (media pixels), or null.</summary>
    public MediaRect? OcrArea => ocrArea;
    /// <summary>True once the selection is made (released, or the second click).</summary>
    public bool OcrAreaChosen => ocrGesture?.Result != null && ocrArea != null;
    public event Action? OcrAreaChanged;
    public event Action? OcrConfirmRequested;
    public event Action? OcrCancelRequested;
    /// <summary>Words OCR was unsure of, per text item, shaded while the item still holds the text that was read.</summary>
    internal Dictionary<Guid, (string Text, IReadOnlyList<(int Start, int Length)> Ranges)> OcrUncertain { get; } = [];
    private static readonly Brush UncertainFill = Frozen(new SolidColorBrush(Color.FromArgb(90, 255, 170, 0)));
    private static Brush Frozen(Brush b) { b.Freeze(); return b; }

    public void ResetOcr()
    {
        var had = ocrGesture != null || ocrArea != null;
        ocrGesture = null; ocrArea = null;
        if (had) { OcrAreaChanged?.Invoke(); InvalidateVisual(); }
    }
    private (int X, int Y) OcrPoint(Point p)
    {
        var s = Source(p); var v = View;
        return ((int)Math.Clamp(Math.Floor(s.X), v.X, Math.Max(v.X, v.X + v.Width - 1)), (int)Math.Clamp(Math.Floor(s.Y), v.Y, Math.Max(v.Y, v.Y + v.Height - 1)));
    }
    private void SyncOcr()
    {
        ocrArea = ocrGesture?.Rectangle is { IsEmpty: false } r ? new MediaRect(r.X, r.Y, r.Width, r.Height) : null;
        OcrAreaChanged?.Invoke(); InvalidateVisual();
    }
    private void OcrPointerDown(Point p, MouseButton button)
    {
        if (button != MouseButton.Left) return;
        if (ocrGesture is not { IsFinished: false })
        {
            // A new selection replaces a made one (its frozen pixels are dropped by MainWindow).
            var dragX = Math.Max(1, (int)Math.Ceiling(SystemParameters.MinimumHorizontalDragDistance / scale));
            var dragY = Math.Max(1, (int)Math.Ceiling(SystemParameters.MinimumVerticalDragDistance / scale));
            ocrGesture = new RectangleSelection(dragX, dragY);
        }
        var (x, y) = OcrPoint(p); ocrLast = p;
        ocrGesture.Down(x, y); CaptureMouse(); SyncOcr();
    }
    private void OcrPointerMove(Point p)
    {
        Cursor = Cursors.Cross;
        if (ocrGesture is not { IsFinished: false } g) return;
        ocrLast = p; var (x, y) = OcrPoint(p);
        g.Move(x, y); SyncOcr();
    }
    private void OcrPointerUp()
    {
        if (ocrGesture is not { IsFinished: false } g) return;
        var (x, y) = OcrPoint(ocrLast);
        g.Up(x, y); SyncOcr();
    }
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        // Losing the pointer mid-press drops that press (as on the capture screen).
        if (Tool == "Ocr" && ocrGesture is { IsFinished: false } g && Mouse.LeftButton == MouseButtonState.Pressed) { g.CaptureLost(); SyncOcr(); }
    }
    /// <summary>Checks: makes a selection as a drag would (media pixels).</summary>
    internal void ChooseOcrArea(MediaRect area)
    {
        ocrGesture = new RectangleSelection(1, 1);
        int x = (int)area.X, y = (int)area.Y, right = (int)(area.X + area.Width) - 1, bottom = (int)(area.Y + area.Height) - 1;
        ocrGesture.Down(x, y); ocrGesture.Move(right, bottom); ocrGesture.Up(right, bottom); SyncOcr();
    }
    /// <summary>3.6.0 (specs/03 M4): text Grab & Translate left as it was (not translated, by a redaction, on a busy
    /// background, or too long), outlined on screen only: never drawn into the picture, copied or exported.</summary>
    internal List<MediaRect> TranslationWarnings { get; } = [];
    private static readonly Pen WarningPen = FrozenPen(new Pen(new SolidColorBrush(Color.FromRgb(255, 140, 0)), 2) { DashStyle = new DashStyle([3, 2], 0) });
    private static Pen FrozenPen(Pen p) { p.Freeze(); return p; }
    private void DrawOcr(DrawingContext dc)
    {
        foreach (var w in TranslationWarnings) dc.DrawRectangle(null, WarningPen, Screen(w));
        if (Tool != "Ocr" || ocrArea is not { } area) return;
        var all = Screen(View); var box = Screen(area);
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)), null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(all), new RectangleGeometry(box)));
        dc.DrawRectangle(null, new Pen(Brushes.DodgerBlue, 2), box);
    }
}
