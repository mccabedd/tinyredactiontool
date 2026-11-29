using System.Diagnostics;
using Drawing = System.Drawing;

namespace TinyRedaction.Desktop.Scrolling;

// 3.5.3: the pieces a scrolling capture talks to, so the checks can drive it with a made-up page on made-up time.
internal interface IScrollClock { long Now { get; } Task Delay(int milliseconds); }
internal sealed class RealClock : IScrollClock
{
    private readonly Stopwatch watch = Stopwatch.StartNew();
    public long Now => watch.ElapsedMilliseconds;
    public Task Delay(int milliseconds) => Task.Delay(milliseconds);
}

internal interface IFrameSource { PixelFrame Grab(); }
internal sealed class ScreenFrameSource(Drawing.Rectangle area) : IFrameSource
{
    public PixelFrame Grab() { using var shot = ScreenCapture.Grab(area, false); return PixelFrame.From(shot); }
}

// Whether the window being captured is still there, the same size and in the same place.
internal interface IScrollTarget { string? Lost(); }
internal sealed class AlwaysThere : IScrollTarget { public string? Lost() => null; }

// One way of scrolling. Amounts are in the driver's own units (percent, lines, wheel units or key presses). Position and
// AtEnd are null when the driver cannot tell. A driver that cannot scroll the window returns false from StepAsync.
internal interface IScrollDriver : IDisposable
{
    string Name { get; }
    double InitialAmount { get; }
    double MinAmount { get; }
    double MaxAmount { get; }
    double Quantum { get; }
    double? Position { get; }
    bool? AtEnd { get; }
    Task<bool> StepAsync(double amount);
    Task<bool> BackAsync(double amount);
}

internal enum SettleKind { Settled, NoMotion, Unsettled }

// 3.5.3 (specs/02): waits for the screen to come to rest after a scroll, polling more slowly as it goes (30 ms at
// first, then up to 150 ms), at most about 0.9 s for anything to move and 2 s in all. "At rest" is no change for 120 ms
// but for a few pixels (a spinner or blinking caret), so an animation does not hold it up for long.
// An animation bigger than that (a GIF or a video on a web page) is told from scrolling by where it changes: the same
// small part of the screen, look after look. That part is marked live on the frame (and left out when screens are
// compared), and the rest of the screen decides whether it is at rest. Changes inside the parts already live on the
// screen the scroll started from are not taken for movement.
internal static class FrameSettler
{
    internal static readonly int[] Polls = [30, 40, 60, 80, 100, 150];
    internal const int FirstMotionLimit = 900, Limit = 2000, Quiet = 120;
    internal const double SmallChange = 0.005; // Share of pixels that may differ and still count as the same screen.
    internal const int MaxLiveShare = 3;       // An animation covers at most a third of the screen.
    internal const int LiveReach = 16;         // How far an animation's changes may wander between looks (pixels).

    public static async Task<(SettleKind Kind, PixelFrame Frame, int Waited)> SettleAsync(IFrameSource source, PixelFrame reference, IScrollClock clock, Func<PixelFrame, PixelFrame>? shape = null)
    {
        var start = clock.Now; PixelFrame? previous = null; var changedAt = start;
        Drawing.Rectangle? animating = null; bool[]? live = null, lastChange = null;
        PixelFrame Rest(PixelFrame f) { f.Live = Grown(f, live); return f; }
        for (var i = 0; ; i++)
        {
            await clock.Delay(Polls[Math.Min(i, Polls.Length - 1)]);
            var frame = source.Grab(); if (shape != null) frame = shape(frame);
            var waited = (int)(clock.Now - start);
            var moved = !Near(frame, reference, reference.Live);
            if (moved)
            {
                // At rest: the same as the last look, and nothing has changed for a moment (a picture that loads just
                // after the scroll is waited for).
                if (previous != null && Near(frame, previous)) { if (clock.Now - changedAt >= Quiet) return (SettleKind.Settled, Rest(frame), waited); }
                else
                {
                    var (blocks, box) = previous != null ? Changes(frame, previous) : (null, Drawing.Rectangle.Empty);
                    var small = blocks != null && box.Width * box.Height * MaxLiveShare <= frame.Width * frame.Height;
                    if (small && animating is { } a && Drawing.Rectangle.Inflate(a, LiveReach, LiveReach).IntersectsWith(box)
                        && Drawing.Rectangle.Union(a, box) is var all && all.Width * all.Height * MaxLiveShare <= frame.Width * frame.Height)
                    {
                        // The same small part changed again: an animation. It does not count as the screen moving.
                        live ??= lastChange; Or(ref live, blocks!); animating = all; previous = frame;
                        if (clock.Now - changedAt >= Quiet) return (SettleKind.Settled, Rest(frame), waited);
                    }
                    else
                    {
                        // A change: the scroll, or the first sign of an animation (remembered, in case it changes again).
                        animating = small ? box : null; lastChange = small ? blocks : null;
                        live = null; previous = frame; changedAt = clock.Now;
                    }
                }
            }
            else if (previous == null && waited >= FirstMotionLimit) return (SettleKind.NoMotion, frame, waited);
            if (waited >= Limit) return previous != null ? (SettleKind.Unsettled, Rest(previous), waited) : (SettleKind.NoMotion, frame, waited);
        }
    }

    // The same screen but for a few pixels (leaving out blocks that are live on b).
    internal static bool Near(PixelFrame a, PixelFrame b, bool[]? live = null)
    {
        if (a.Width != b.Width || a.Height != b.Height) return false;
        var allowed = (int)(a.Px.Length * SmallChange); var differing = 0;
        if (live == null) { for (var i = 0; i < a.Px.Length; i++) if (((a.Px[i] ^ b.Px[i]) & 0xFFFFFF) != 0 && ++differing > allowed) return false; return true; }
        for (var y = 0; y < a.Height; y++)
            for (int x = 0, i = y * a.Width; x < a.Width; x++, i++)
                if (((a.Px[i] ^ b.Px[i]) & 0xFFFFFF) != 0 && !b.LiveAt(x, y) && ++differing > allowed) return false;
        return true;
    }

    // The blocks that differ between two looks, and the box around them.
    internal static (bool[] Blocks, Drawing.Rectangle Box) Changes(PixelFrame a, PixelFrame b)
    {
        int cols = a.LiveColumns, rows = a.LiveRows; var blocks = new bool[cols * rows];
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (var y = 0; y < a.Height; y++)
            for (int x = 0, i = y * a.Width; x < a.Width; x++, i++)
                if (((a.Px[i] ^ b.Px[i]) & 0xFFFFFF) != 0)
                {
                    blocks[y / PixelFrame.LiveBlock * cols + x / PixelFrame.LiveBlock] = true;
                    if (x < left) left = x; if (x > right) right = x; if (y < top) top = y; if (y > bottom) bottom = y;
                }
        return (blocks, right < 0 ? Drawing.Rectangle.Empty : Drawing.Rectangle.FromLTRB(left, top, right + 1, bottom + 1));
    }
    private static void Or(ref bool[]? into, bool[] blocks)
    {
        if (into == null) { into = (bool[])blocks.Clone(); return; }
        for (var i = 0; i < into.Length; i++) into[i] |= blocks[i];
    }
    // Live blocks and their neighbours (an animation's edge may not have changed in the looks taken).
    private static bool[]? Grown(PixelFrame f, bool[]? live)
    {
        if (live == null) return null;
        int cols = f.LiveColumns, rows = f.LiveRows; var grown = new bool[live.Length];
        for (var by = 0; by < rows; by++)
            for (var bx = 0; bx < cols; bx++)
                if (live[by * cols + bx])
                    for (var dy = -1; dy <= 1; dy++) for (var dx = -1; dx <= 1; dx++)
                    {
                        int x = bx + dx, y = by + dy;
                        if (x >= 0 && y >= 0 && x < cols && y < rows) grown[y * cols + x] = true;
                    }
        return grown;
    }
}

// The settings of one capture. The checks swap the clock, the stop and modifier tests, the budget and the limits.
internal sealed class ScrollOptions
{
    public IScrollClock Clock { get; init; } = new RealClock();
    public Func<bool> StopRequested { get; init; } = () => false;
    public Func<bool> ModifierHeld { get; init; } = () => ScrollingCapture.ModifierHeld();
    public long BudgetBytes { get; init; } = ScrollStitcher.DefaultBudget();
    public int MaxSteps { get; init; } = 1500;
    public int MaxMilliseconds { get; init; } = 10 * 60_000;
    public bool DetectPane { get; init; } = true;
    public bool KeepPaneTop { get; init; }
    public Drawing.Point? ScrollPoint { get; init; }       // Where the user clicked, inside the area.
    public Func<IDisposable?>? PointerAway { get; init; }  // Moves the pointer off the window for an automatic capture; disposing puts it back.
    public Action<string>? Notify { get; init; }            // A short message for the user (a toast).
    public int ManualPollMilliseconds { get; init; } = 80;
    public int ManualIdleMilliseconds { get; init; } = 120_000;
    public int RightMargin { get; init; } = ScrollingCapture.ScrollbarMargin;
}
