using TinyRedaction.Core;
using TinyRedaction.Desktop;
using Drawing = System.Drawing;

// 3.5.2 (specs/01, approved by David): Crop starts with the whole picture, one drag or click-click rectangle gesture
// for screen capture, and combined fill and stroke shapes. `--release-352-only` runs these (with the crop window checks).
// The gesture is checked through its state machine; the overlay itself still needs a person at the screen (C03–C05).
internal static class Release352Checks
{
    public static void Run(string output, Action<bool, string> check)
    {
        Selection(check);
    }
    private static void Selection(Action<bool, string> check)
    {
        const int drag = 4; // As SM_CXDRAG/SM_CYDRAG at 100%.
        RectangleSelection New() => new(drag, drag);
        // C03: drag in all four directions gives the same rectangle, including both corner pixels.
        var expected = new SelectionRect(10, 20, 31, 21);
        foreach (var (from, to) in new[] { ((10, 20), (40, 40)), ((40, 40), (10, 20)), ((40, 20), (10, 40)), ((10, 40), (40, 20)) })
        {
            var s = New(); s.Down(from.Item1, from.Item2); s.Move(from.Item1 + 1, from.Item2); s.Move(to.Item1, to.Item2);
            var committed = s.Up(to.Item1, to.Item2);
            check(committed && s.Result == expected, $"3.5.2: drag from {from} to {to} selects the same rectangle (C03)");
            check(!s.Up(to.Item1, to.Item2) && s.Result == expected, $"3.5.2: a repeated mouse-up after the drag from {from} does not commit again (C03)");
        }
        // C03: click-click in all four directions.
        foreach (var (from, to) in new[] { ((10, 20), (40, 40)), ((40, 40), (10, 20)), ((40, 20), (10, 40)), ((10, 40), (40, 20)) })
        {
            var s = New(); s.Down(from.Item1, from.Item2);
            check(!s.Up(from.Item1 + 1, from.Item2) && s.Phase == SelectionPhase.FirstCorner, $"3.5.2: a click at {from} fixes the first corner (C03)");
            s.Move(25, 30); check(s.Rectangle is { IsEmpty: false } && s.IsSizing, "3.5.2: the rectangle follows the pointer after the first corner (C03)");
            s.Move(to.Item1, to.Item2); s.Down(to.Item1, to.Item2);
            check(s.Up(to.Item1, to.Item2) && s.Result == expected, $"3.5.2: click-click from {from} to {to} selects the rectangle once (C03)");
            s.Down(1, 1); check(!s.Up(90, 90) && s.Result == expected, "3.5.2: clicks after the selection is made change nothing (C03)");
        }
        // C04: a double click on the first corner, a press too small to drag, and a tiny drag do not capture.
        var d = New(); d.Down(10, 10); d.Up(10, 10); d.Down(11, 10);
        check(!d.Up(11, 10) && d.Phase == SelectionPhase.FirstCorner && d.Result == null, "3.5.2: a double click is not a second corner (C04)");
        var tiny = New(); tiny.Down(10, 10); tiny.Move(12, 8);
        check(tiny.Phase == SelectionPhase.Pressed, "3.5.2: moving less than the system drag distance is still a click (C04)");
        var thin = new RectangleSelection(0, 0); thin.Down(10, 10); thin.Move(20, 10);
        check(!thin.Up(20, 10) && thin.Phase == SelectionPhase.Idle && thin.Result == null, "3.5.2: a zero-height drag captures nothing and starts again (C04)");
        // C04: Escape and focus loss cancel every state; a lost pointer capture drops the press.
        foreach (var setup in new Action<RectangleSelection>[] { _ => { }, s => s.Down(5, 5), s => { s.Down(5, 5); s.Move(30, 30); }, s => { s.Down(5, 5); s.Up(5, 5); }, s => { s.Down(5, 5); s.Up(5, 5); s.Down(40, 40); } })
        {
            var s = New(); setup(s); s.Cancel();
            check(s.Phase == SelectionPhase.Cancelled && s.Rectangle == null && !s.Up(60, 60) && s.Result == null, "3.5.2: Esc or focus loss cancels at any stage (C04)");
        }
        var lost = New(); lost.Down(5, 5); lost.Move(40, 40); lost.CaptureLost();
        check(lost.Phase == SelectionPhase.Idle && !lost.Up(40, 40) && lost.Result == null, "3.5.2: losing the pointer mid-drag captures nothing (C04)");
        var done = New(); done.Down(5, 5); done.Move(30, 30); done.Up(30, 30); done.Cancel();
        check(done.Result == new SelectionRect(5, 5, 26, 26), "3.5.2: a committed selection is not undone by a late cancel");
        // C05: client pixels map to screen pixels with a virtual screen that starts left of and above the main monitor.
        var screen = new Drawing.Rectangle(-2560, -400, 6400, 1840);
        check(CaptureOverlay.ToScreen(new(100, 50, 300, 200), screen) == new Drawing.Rectangle(-2460, -350, 300, 200), "3.5.2: a selection on a monitor at a negative origin maps to the right screen pixels (C05)");
    }
}
