using System.Runtime.InteropServices;
using TinyRedaction.Core;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace TinyRedaction.Desktop;

internal enum SelectionKind { Rectangle, Freehand, Window, Object }

// The capture selection screen (0.12.0): the screen is frozen at the
// moment of capture and dimmed; the part being chosen shows at full brightness. Rectangle shows a
// crosshair and a magnifier, Freehand draws the outline, Window/Object highlights what is under the
// pointer. Esc or a right-click cancels. It is a per-monitor DPI aware Windows Forms window so its
// pixels are the screen's pixels on every monitor (created inside ScreenCapture.DpiScope).
internal sealed class CaptureOverlay : Forms.Form
{
    private const int Magnification = 4, MagnifierSource = 31;
    private readonly Drawing.Bitmap desktop, dimmed;
    private readonly Drawing.Rectangle screen, hintArea;
    private readonly SelectionKind kind;
    private readonly IReadOnlyList<ScreenCapture.WindowTarget> windows;
    private string hint;
    private readonly List<Drawing.Point> outline = [];
    private readonly List<Drawing.Rectangle> painted = [];
    private Drawing.Point anchor, pointer;
    private bool dragging, pointerKnown;
    private Drawing.Rectangle selection;
    // 3.5.2: Rectangle uses the shared drag or click-click gesture (Core/RectangleSelection).
    private readonly RectangleSelection? gesture;
    private bool Sizing => gesture?.IsSizing ?? dragging;
    private Drawing.Rectangle? hover;
    private float scale = 1;
    private Drawing.Font? font;
    public Drawing.Rectangle SelectedRegion { get; private set; }
    // 3.2.1: the selection is one pane of a web page (from the browser's own layout), not a whole window.
    public bool SelectedWebPane { get; private set; }
    private bool hoverWebPane;
    public Drawing.Point ClickedPoint { get; private set; } // Screen pixels; scrolling capture scrolls the pane under it.
    // 0.22.3 (David): the panes of web pages are highlighted too, as an application's panes are (scrolling capture).
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool FindWebPanes { get; init; }
    private readonly Dictionary<IntPtr, List<Drawing.Rectangle>> webPanes = [];
    private readonly HashSet<IntPtr> scanning = [];
    internal Drawing.Rectangle? Highlighted => hover is { } h ? new(h.X + screen.X, h.Y + screen.Y, h.Width, h.Height) : null; // Screen pixels (checks).
    public IReadOnlyList<Drawing.Point> Outline => outline.Select(p => new Drawing.Point(p.X + screen.X, p.Y + screen.Y)).ToList();

    public CaptureOverlay(Drawing.Bitmap frozen, Drawing.Rectangle virtualScreen, SelectionKind selectionKind, IReadOnlyList<ScreenCapture.WindowTarget>? targets, string instructions)
    {
        desktop = frozen; screen = virtualScreen; kind = selectionKind; windows = targets ?? []; hint = instructions;
        if (kind == SelectionKind.Rectangle) gesture = new(Forms.SystemInformation.DragSize.Width, Forms.SystemInformation.DragSize.Height);
        dimmed = new Drawing.Bitmap(desktop);
        using (var g = Drawing.Graphics.FromImage(dimmed)) using (var shade = new Drawing.SolidBrush(Drawing.Color.FromArgb(105, 0, 0, 0))) g.FillRectangle(shade, 0, 0, dimmed.Width, dimmed.Height);
        var monitor = ScreenCapture.MonitorAt(ScreenCapture.CursorPosition);
        hintArea = new(monitor.X - screen.X, monitor.Y - screen.Y, monitor.Width, monitor.Height);
        AutoScaleMode = Forms.AutoScaleMode.None; FormBorderStyle = Forms.FormBorderStyle.None; StartPosition = Forms.FormStartPosition.Manual;
        Bounds = screen; TopMost = true; ShowInTaskbar = false; KeyPreview = true; Text = "TinyRedactionTool capture";
        Cursor = kind is SelectionKind.Window or SelectionKind.Object ? Forms.Cursors.Hand : Forms.Cursors.Cross;
        SetStyle(Forms.ControlStyles.AllPaintingInWmPaint | Forms.ControlStyles.OptimizedDoubleBuffer | Forms.ControlStyles.UserPaint | Forms.ControlStyles.Opaque, true);
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { scale = Math.Max(1, GetDpiForWindow(Handle) / 96f); } catch (EntryPointNotFoundException) { }
        font = new Drawing.Font("Segoe UI", 12.5f * scale, Drawing.GraphicsUnit.Pixel);
    }
    // Keep screen pixels: never let Windows resize this window for a monitor's scaling.
    protected override void WndProc(ref Forms.Message m) { if (m.Msg == 0x02E0) { m.Result = IntPtr.Zero; return; } base.WndProc(ref m); }
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e); Activate(); Focus();
        var p = ScreenCapture.CursorPosition; Track(new(p.X - screen.X, p.Y - screen.Y));
    }
    // ---- 3.6.0 (specs/03 M2): OCR asks before reading. Under the selection: Confirm OCR, Cancel OCR and the language
    // of the text, kept on the selection's monitor. The text is read from the frozen screen, never from this window,
    // so the box, the dimming and these buttons are never in what is read. ----
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal IReadOnlyList<(string Setting, string Name)>? OcrLanguages { get; init; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string OcrLanguage { get; set; } = AppSettings.AutomaticOcrLanguage;
    // Candidate 5 (owner, 30 Nov 2026): what Confirm does, chosen beside it and remembered; without translation (policy)
    // only Copy Text is offered.
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal OcrAction Action { get; set; } = OcrAction.CopyText;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool OffersTranslation { get; init; } = true;
    internal static string ActionName(OcrAction action) => action switch { OcrAction.TranslateText => "Translate Text", OcrAction.TranslatePicture => "Translate Picture", _ => "Copy Text" };
    internal static string ActionTip(OcrAction action) => action switch
    {
        OcrAction.TranslateText => "Read the Text and Translate It into a New Text Tab",
        OcrAction.TranslatePicture => "Read the Text and Put the Translation Back in the Picture (Grab and Translate)",
        _ => "Read the Text and Copy It (a New Text Tab, and the Clipboard)",
    };
    private Forms.Control? confirm;
    internal bool Confirming => confirm != null;
    internal Drawing.Rectangle? ConfirmBounds => confirm?.Bounds; // Client pixels (checks).
    internal void ConfirmOcr() { if (confirm != null) DialogResult = Forms.DialogResult.OK; }
    internal void CancelOcr() => DialogResult = Forms.DialogResult.Cancel;
    private void ShowConfirm(Drawing.Rectangle client)
    {
        var panel = new Forms.FlowLayoutPanel { AutoSize = true, AutoSizeMode = Forms.AutoSizeMode.GrowAndShrink, WrapContents = false, BackColor = Drawing.Color.FromArgb(248, 248, 248), Padding = new((int)(6 * scale)) };
        Forms.Button Make(string text, Drawing.Color back, Drawing.Color edge, string tip)
        {
            var b = new Forms.Button { Text = text, AutoSize = true, FlatStyle = Forms.FlatStyle.Flat, BackColor = back, ForeColor = Drawing.Color.White, Font = font, Padding = new((int)(8 * scale), (int)(2 * scale), (int)(8 * scale), (int)(2 * scale)), Margin = new((int)(3 * scale)), UseVisualStyleBackColor = false };
            b.FlatAppearance.BorderColor = edge; new Forms.ToolTip().SetToolTip(b, tip);
            return b;
        }
        var ok = Make("Confirm OCR", Drawing.Color.FromArgb(0x2E, 0x7D, 0x32), Drawing.Color.FromArgb(0x1B, 0x5E, 0x20), "Read the text in the selection (Enter)");
        var cancel = Make("Cancel OCR", Drawing.Color.FromArgb(0xB3, 0x26, 0x1E), Drawing.Color.FromArgb(0x7F, 0x1A, 0x15), "Stop (Esc)");
        ok.Click += (_, _) => ConfirmOcr(); cancel.Click += (_, _) => CancelOcr();
        if (!OffersTranslation) Action = OcrAction.CopyText;
        var actions = new List<Forms.Control>();
        if (OffersTranslation)
            foreach (var action in Enum.GetValues<OcrAction>())
            {
                var choice = new Forms.RadioButton
                {
                    Text = ActionName(action), Appearance = Forms.Appearance.Button, AutoSize = true, FlatStyle = Forms.FlatStyle.Flat, Font = font, Checked = action == Action, Tag = action,
                    TextAlign = Drawing.ContentAlignment.MiddleCenter, Padding = new((int)(6 * scale), (int)(2 * scale), (int)(6 * scale), (int)(2 * scale)), Margin = new((int)(1 * scale), (int)(3 * scale), (int)(1 * scale), (int)(3 * scale)),
                    BackColor = Drawing.Color.White, ForeColor = Drawing.Color.FromArgb(32, 32, 32), UseVisualStyleBackColor = false,
                };
                choice.FlatAppearance.CheckedBackColor = Drawing.Color.FromArgb(0xC8, 0xE6, 0xC9);
                choice.FlatAppearance.BorderColor = Drawing.Color.FromArgb(0x9E, 0x9E, 0x9E);
                choice.CheckedChanged += (_, _) => { if (choice.Checked) { Action = (OcrAction)choice.Tag!; ok.Focus(); } };
                new Forms.ToolTip().SetToolTip(choice, ActionTip(action));
                actions.Add(choice);
            }
        if (actions.Count > 0) ((Forms.Control)actions[^1]).Margin = new((int)(1 * scale), (int)(3 * scale), (int)(10 * scale), (int)(3 * scale));
        var box = new Forms.ComboBox { DropDownStyle = Forms.ComboBoxStyle.DropDownList, Font = font, Width = (int)(190 * scale), Margin = new((int)(8 * scale), (int)(5 * scale), (int)(3 * scale), (int)(3 * scale)) };
        var choices = OcrLanguages!;
        foreach (var c in choices) box.Items.Add(c.Name);
        var index = choices.ToList().FindIndex(c => c.Setting == OcrLanguage);
        box.SelectedIndex = Math.Max(0, index); OcrLanguage = choices[box.SelectedIndex].Setting;
        box.SelectedIndexChanged += (_, _) => { if (box.SelectedIndex >= 0) OcrLanguage = choices[box.SelectedIndex].Setting; };
        new Forms.ToolTip().SetToolTip(box, "The language of the text");
        panel.Controls.AddRange([.. actions, ok, cancel, box]);
        Controls.Add(panel); panel.PerformLayout();
        var center = new Drawing.Point(client.X + client.Width / 2 + screen.X, client.Y + client.Height / 2 + screen.Y);
        var monitor = ScreenCapture.MonitorAt(center); monitor.Offset(-screen.X, -screen.Y);
        panel.Location = PlaceBelow(client, panel.Size, monitor, (int)(10 * scale));
        confirm = panel;
        hint = OffersTranslation ? "Choose Copy Text, Translate Text or Translate Picture. Confirm OCR (Enter) does it; Cancel OCR (Esc) stops."
            : "Confirm OCR (Enter) reads the text in the selection. Cancel OCR (Esc) stops.";
        Invalidate(); ok.Focus();
    }
    /// <summary>Where the confirmation goes: centred under the selection; above it if there is no room below; inside its
    /// bottom edge if there is room for neither; always within the monitor.</summary>
    internal static Drawing.Point PlaceBelow(Drawing.Rectangle selection, Drawing.Size size, Drawing.Rectangle monitor, int gap)
    {
        var x = selection.X + selection.Width / 2 - size.Width / 2;
        var y = selection.Bottom + gap;
        if (y + size.Height > monitor.Bottom - gap) y = selection.Top - gap - size.Height;
        if (y < monitor.Top + gap) y = Math.Min(selection.Bottom, monitor.Bottom) - gap - size.Height;
        x = Math.Clamp(x, monitor.Left + gap, Math.Max(monitor.Left + gap, monitor.Right - gap - size.Width));
        y = Math.Clamp(y, monitor.Top + gap, Math.Max(monitor.Top + gap, monitor.Bottom - gap - size.Height));
        return new(x, y);
    }
    protected override void OnKeyDown(Forms.KeyEventArgs e)
    {
        if (confirm != null && e.KeyCode == Forms.Keys.Enter) { ConfirmOcr(); e.Handled = true; }
        if (e.KeyCode == Forms.Keys.Escape) { gesture?.Cancel(); DialogResult = Forms.DialogResult.Cancel; e.Handled = true; }
        base.OnKeyDown(e);
    }
    protected override void OnMouseDown(Forms.MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == Forms.MouseButtons.Right) { DialogResult = Forms.DialogResult.Cancel; return; }
        if (confirm != null) return; // The selection is fixed; Cancel OCR and try again for another.
        if (e.Button != Forms.MouseButtons.Left || kind is SelectionKind.Window or SelectionKind.Object) return;
        if (gesture != null)
        {
            var at = Clamp(e.Location); gesture.Down(at.X, at.Y); Capture = true;
            Track(at); return;
        }
        anchor = Clamp(e.Location); dragging = true; Capture = true;
        selection = Drawing.Rectangle.Empty; outline.Clear(); outline.Add(anchor);
        Track(anchor);
    }
    protected override void OnMouseMove(Forms.MouseEventArgs e) { base.OnMouseMove(e); if (confirm == null) Track(Clamp(e.Location)); }
    protected override void OnMouseUp(Forms.MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != Forms.MouseButtons.Left || confirm != null) return;
        if (kind is SelectionKind.Window or SelectionKind.Object)
        {
            var at = Clamp(e.Location); Track(at);
            ClickedPoint = new(at.X + screen.X, at.Y + screen.Y);
            if (hover is { } picked) Finish(picked);
            return;
        }
        if (gesture != null)
        {
            var at = Clamp(e.Location); Track(at);
            var committed = gesture.Up(at.X, at.Y); Capture = false;
            if (committed && gesture.Result is { } r) Finish(new(r.X, r.Y, r.Width, r.Height));
            else { SyncSelection(); Invalidate(); }
            return;
        }
        if (!dragging) return;
        dragging = false; Capture = false; Track(Clamp(e.Location));
        if (kind == SelectionKind.Freehand)
        {
            var bounds = outline.Count >= 3 ? ScreenCapture.Bounds(outline) : Drawing.Rectangle.Empty;
            if (bounds.Width < 3 || bounds.Height < 3) { outline.Clear(); Invalidate(); return; }
            Finish(bounds);
        }
        else if (selection.Width < 2 || selection.Height < 2) { selection = Drawing.Rectangle.Empty; Invalidate(); }
        else Finish(selection);
    }
    // Client pixels to screen pixels; the virtual screen may start left of or above the main monitor (negative origin).
    internal static Drawing.Rectangle ToScreen(Drawing.Rectangle client, Drawing.Rectangle virtualScreen) =>
        new(client.X + virtualScreen.X, client.Y + virtualScreen.Y, client.Width, client.Height);
    private void SyncSelection() => selection = gesture?.Rectangle is { } r ? new(r.X, r.Y, r.Width, r.Height) : Drawing.Rectangle.Empty;
    // Losing the pointer mid-press drops that press; losing focus (another window comes forward) cancels, so nothing
    // is captured by accident.
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (gesture != null && !Capture && !gesture.IsFinished && Forms.Control.MouseButtons.HasFlag(Forms.MouseButtons.Left)) { gesture.CaptureLost(); SyncSelection(); Invalidate(); }
    }
    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        // The language list dropping down is part of this screen, not leaving it.
        if (confirm != null && confirm.Controls.OfType<Forms.ComboBox>().Any(c => c.DroppedDown || c.Focused)) return;
        if (gesture != null && DialogResult == Forms.DialogResult.None && Visible) { gesture.Cancel(); DialogResult = Forms.DialogResult.Cancel; }
    }
    private void Finish(Drawing.Rectangle client)
    {
        SelectedRegion = ToScreen(client, screen);
        SelectedWebPane = hoverWebPane && hover == client;
        if (OcrLanguages != null) { if (confirm == null) ShowConfirm(client); return; }
        DialogResult = Forms.DialogResult.OK;
    }
    private Drawing.Point Clamp(Drawing.Point p) => new(Math.Clamp(p.X, 0, screen.Width - 1), Math.Clamp(p.Y, 0, screen.Height - 1));

    // Moves the pointer state and repaints only what changed (the frozen screen can be very large).
    internal void Track(Drawing.Point p)
    {
        pointer = p; pointerKnown = true;
        if (gesture != null) { gesture.Move(p.X, p.Y); SyncSelection(); }
        if (dragging && kind == SelectionKind.Freehand && (outline.Count == 0 || Math.Abs(outline[^1].X - p.X) + Math.Abs(outline[^1].Y - p.Y) >= 2)) outline.Add(p);
        if (kind is SelectionKind.Window or SelectionKind.Object)
        {
            var at = new Drawing.Point(p.X + screen.X, p.Y + screen.Y);
            var picked = ScreenCapture.Pick(windows, at, kind == SelectionKind.Object); hoverWebPane = false;
            if (FindWebPanes && windows.FirstOrDefault(w => w.Bounds.Contains(at)) is { } window && WebPanes.IsBrowser(window.Handle))
            {
                if (webPanes.TryGetValue(window.Handle, out var panes) && WebPanes.At(panes, at) is { } pane) { picked = Drawing.Rectangle.Intersect(pane, window.Bounds); hoverWebPane = true; }
                else ScanWebPanes(window.Handle);
            }
            hover = picked is { } r ? new Drawing.Rectangle(r.X - screen.X, r.Y - screen.Y, r.Width, r.Height) : null;
        }
        foreach (var area in painted) Invalidate(area);
        painted.Clear(); painted.AddRange(DirtyAreas());
        foreach (var area in painted) Invalidate(area);
    }
    // Asks the browser for its page's panes in the background (up to a second the first time); the window stays
    // highlighted until they are known. The frozen screen is only read on this thread.
    private void ScanWebPanes(IntPtr handle)
    {
        if (!scanning.Add(handle)) return;
        Drawing.Bitmap? Picture(Drawing.Rectangle area)
        {
            try { return (Drawing.Bitmap?)Invoke(() => IsDisposed ? null : ScreenCapture.Crop(desktop, new(area.X - screen.X, area.Y - screen.Y, area.Width, area.Height))); }
            catch (Exception exception) when (exception is ObjectDisposedException or InvalidOperationException) { return null; }
        }
        Task.Run(() => WebPanes.Scan(handle, Picture)).ContinueWith(task =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(() => { if (IsDisposed) return; webPanes[handle] = task.IsCompletedSuccessfully ? task.Result : []; if (pointerKnown) Track(pointer); }); }
            catch (InvalidOperationException) { }
        });
    }
    private IEnumerable<Drawing.Rectangle> DirtyAreas()
    {
        var margin = (int)(40 * scale);
        if (!selection.IsEmpty) yield return Inflate(selection, margin);
        if (hover is { } h) yield return Inflate(h, margin);
        if (outline.Count > 0) yield return Inflate(ScreenCapture.Bounds(outline), margin);
        if (!pointerKnown) yield break;
        if (kind is SelectionKind.Rectangle && !Sizing)
        { yield return new(0, pointer.Y - 2, screen.Width, 5); yield return new(pointer.X - 2, 0, 5, screen.Height); }
        if (kind is SelectionKind.Rectangle or SelectionKind.Freehand) yield return Inflate(MagnifierArea(), 4);
        yield return Inflate(HintBox(), 4);
    }
    private static Drawing.Rectangle Inflate(Drawing.Rectangle r, int by) { r.Inflate(by, by); return r; }
    private Drawing.Rectangle HintBox()
    {
        var width = (int)(520 * scale); var height = (int)(30 * scale);
        return new(hintArea.X + (hintArea.Width - width) / 2, hintArea.Y + (int)(14 * scale), width, height);
    }
    private Drawing.Rectangle MagnifierArea()
    {
        var size = (int)(MagnifierSource * Magnification * Math.Min(scale, 1.5f)); var label = (int)(22 * scale); var gap = (int)(22 * scale);
        var monitor = ScreenCapture.MonitorAt(new(pointer.X + screen.X, pointer.Y + screen.Y));
        var left = monitor.X - screen.X; var top = monitor.Y - screen.Y;
        var x = pointer.X + gap; var y = pointer.Y + gap;
        if (x + size > left + monitor.Width) x = pointer.X - gap - size;
        if (y + size + label > top + monitor.Height) y = pointer.Y - gap - size - label;
        return new(x, y, size, size + label);
    }

    protected override void OnPaint(Forms.PaintEventArgs e)
    {
        var g = e.Graphics; var clip = e.ClipRectangle;
        g.DrawImage(dimmed, clip, clip, Drawing.GraphicsUnit.Pixel);
        Drawing.Rectangle? bright = !selection.IsEmpty ? selection : hover;
        if (bright is { } area)
        {
            var visible = Drawing.Rectangle.Intersect(area, clip);
            if (!visible.IsEmpty) g.DrawImage(desktop, visible, visible, Drawing.GraphicsUnit.Pixel);
            using var pen = new Drawing.Pen(kind is SelectionKind.Window or SelectionKind.Object ? Drawing.Color.FromArgb(224, 72, 72) : Drawing.Color.FromArgb(30, 144, 255), Math.Max(2, 2 * scale));
            g.DrawRectangle(pen, area.X, area.Y, Math.Max(1, area.Width - 1), Math.Max(1, area.Height - 1));
            Label(g, $"{area.Width} × {area.Height}", new(area.X, area.Y - (int)(24 * scale) < 0 ? area.Bottom + (int)(4 * scale) : area.Y - (int)(24 * scale)));
        }
        if (outline.Count > 1)
        {
            using var pen = new Drawing.Pen(Drawing.Color.FromArgb(224, 72, 72), Math.Max(2, 2 * scale));
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.DrawLines(pen, outline.ToArray());
            if (!dragging) g.DrawLine(pen, outline[^1], outline[0]);
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.None;
        }
        if (pointerKnown && kind == SelectionKind.Rectangle && !Sizing && confirm == null)
        {
            using var pen = new Drawing.Pen(Drawing.Color.FromArgb(220, 255, 255, 255), 1) { DashStyle = Drawing.Drawing2D.DashStyle.Dash };
            g.DrawLine(pen, 0, pointer.Y, screen.Width, pointer.Y); g.DrawLine(pen, pointer.X, 0, pointer.X, screen.Height);
        }
        if (pointerKnown && kind is SelectionKind.Rectangle or SelectionKind.Freehand && confirm == null) Magnifier(g);

        var box = HintBox();
        using (var back = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 220, 65))) g.FillRectangle(back, box);
        Forms.TextRenderer.DrawText(g, hint, font, box, Drawing.Color.Black, Forms.TextFormatFlags.HorizontalCenter | Forms.TextFormatFlags.VerticalCenter | Forms.TextFormatFlags.EndEllipsis);
    }
    private void Magnifier(Drawing.Graphics g)
    {
        var area = MagnifierArea(); var size = area.Width;
        var lens = new Drawing.Rectangle(area.X, area.Y, size, size);
        var source = new Drawing.Rectangle(pointer.X - MagnifierSource / 2, pointer.Y - MagnifierSource / 2, MagnifierSource, MagnifierSource);
        g.FillRectangle(Drawing.Brushes.Black, lens);
        g.InterpolationMode = Drawing.Drawing2D.InterpolationMode.NearestNeighbor; g.PixelOffsetMode = Drawing.Drawing2D.PixelOffsetMode.Half;
        g.DrawImage(desktop, lens, source, Drawing.GraphicsUnit.Pixel);
        g.InterpolationMode = Drawing.Drawing2D.InterpolationMode.Default; g.PixelOffsetMode = Drawing.Drawing2D.PixelOffsetMode.Default;
        var cell = size / (float)MagnifierSource; var centre = lens.X + size / 2f;
        using (var cross = new Drawing.Pen(Drawing.Color.FromArgb(200, 30, 144, 255), Math.Max(1, cell / 3)))
        { g.DrawLine(cross, centre, lens.Y, centre, lens.Bottom); g.DrawLine(cross, lens.X, lens.Y + size / 2f, lens.Right, lens.Y + size / 2f); }
        g.DrawRectangle(Drawing.Pens.White, lens.X, lens.Y, size - 1, size - 1);
        var text = Sizing && kind == SelectionKind.Rectangle ? $"{selection.Width} × {selection.Height}" : $"{pointer.X + screen.X}, {pointer.Y + screen.Y}";
        var label = new Drawing.Rectangle(lens.X, lens.Bottom, size, area.Height - size);
        g.FillRectangle(Drawing.Brushes.Black, label);
        Forms.TextRenderer.DrawText(g, text, font, label, Drawing.Color.White, Forms.TextFormatFlags.HorizontalCenter | Forms.TextFormatFlags.VerticalCenter);
    }
    private void Label(Drawing.Graphics g, string text, Drawing.Point at)
    {
        var size = Forms.TextRenderer.MeasureText(g, text, font);
        var box = new Drawing.Rectangle(at.X, at.Y, size.Width + (int)(8 * scale), (int)(20 * scale));
        g.FillRectangle(Drawing.Brushes.Black, box);
        Forms.TextRenderer.DrawText(g, text, font, box, Drawing.Color.White, Forms.TextFormatFlags.HorizontalCenter | Forms.TextFormatFlags.VerticalCenter);
    }
    protected override void Dispose(bool disposing) { if (disposing) { dimmed.Dispose(); font?.Dispose(); } base.Dispose(disposing); }
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr handle);
}
