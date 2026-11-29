using Drawing = System.Drawing;

namespace TinyRedaction.Desktop.Scrolling;

// 3.5.3 (specs/02, 04): one scrolling capture. It scrolls the window step by step with the first way of scrolling that
// is seen to move it (UI Automation, the window's scroll bar, the mouse wheel, the keyboard), waits for the screen to
// come to rest, and joins only what each verified scroll newly showed. Every join is checked; a join that cannot be
// checked is retried (wait for late content, then go back and take a smaller step), and failing that the capture stops
// with the reason, keeping what was joined. Nothing is ever written to disk. The user can carry on by hand
// (ContinueManuallyAsync) from the last screen joined, or start by hand.
internal sealed class ScrollSession
{
    internal const double PaneShare = 0.45;
    private readonly IFrameSource source;
    private readonly IScrollTarget target;
    private readonly ScrollOptions o;
    private readonly List<string> evidence = [];
    private Drawing.Rectangle? crop;
    private PixelFrame? above, first;
    private ScrollStitcher? stitcher;
    private int header, footer, joins, offset;
    private double minScore = 1;
    private string strategy = "";
    private long started = -1;
    private bool composed;
    public IReadOnlyList<string> Evidence => evidence;
    public int Joins => joins;
    public int Rows => stitcher?.Rows + stitcher?.Footer ?? first?.Height ?? 0;
    public ScrollStitcher? Stitcher => stitcher;

    public ScrollSession(IFrameSource source, IScrollTarget target, ScrollOptions options) { this.source = source; this.target = target; o = options; }

    private void Log(string line) { evidence.Add($"{(started < 0 ? 0 : o.Clock.Now - started),6} ms  {line}"); }
    private PixelFrame Shape(PixelFrame frame) => crop is { } c ? frame.Crop(c) : frame;
    private PixelFrame Grab() => Shape(source.Grab());
    private PixelFrame Last => stitcher?.Current ?? first!;
    private AlignFrame A(PixelFrame frame) => new(frame, o.RightMargin);
    private int Content => (Last.Height - header - footer);
    private Task<(SettleKind Kind, PixelFrame Frame, int Waited)> SettleAsync(PixelFrame reference) => FrameSettler.SettleAsync(source, reference, o.Clock, crop == null ? null : Shape);

    private async Task KeysReleasedAsync()
    {
        var from = o.Clock.Now;
        if (!o.ModifierHeld()) return;
        while (o.ModifierHeld() && o.Clock.Now - from < 10_000 && !o.StopRequested()) await o.Clock.Delay(50);
        await o.Clock.Delay(100);
        Log($"waited {o.Clock.Now - from} ms for Shift, Ctrl and Alt to be let go");
    }

    // The first scroll: find the pane that moved (once), the sticky header and footer, and the first join.
    private (AlignResult Result, PixelFrame C0, PixelFrame C1, Drawing.Rectangle? Crop, PixelFrame? Above, int Header, int Footer) Begin(PixelFrame f0, PixelFrame f1)
    {
        PixelFrame c0 = f0, c1 = f1; Drawing.Rectangle? pane = crop; PixelFrame? top = above;
        if (o.DetectPane && pane == null)
        {
            using var b0 = f0.ToBitmap(); using var b1 = f1.ToBitmap();
            var at = o.ScrollPoint ?? new(f0.Width / 2, f0.Height / 2);
            if (ScrollingCapture.PartToKeep(b0, b1, at, o.KeepPaneTop) is { } moved && moved.Size != new Drawing.Size(f0.Width, f0.Height))
            {
                pane = moved;
                var lead = o.KeepPaneTop ? moved.Y : ScrollingCapture.PageAbove(b0, b1, moved);
                if (lead == 0 && !o.KeepPaneTop) lead = ScrollingCapture.BarAbove(b0, b1, moved);
                if (lead > 0) top = f0.Crop(new(moved.X, moved.Y - lead, moved.Width, lead));
                c0 = f0.Crop(moved); c1 = f1.Crop(moved);
            }
        }
        var (h, f) = ScrollAligner.StickyMargins([A(c0), A(c1)]);
        return (ScrollAligner.Align(A(c0), A(c1), h, f), c0, c1, pane, top, h, f);
    }
    private bool Start(PixelFrame f0, PixelFrame f1, string how, out AlignResult result)
    {
        var b = Begin(f0, f1); result = b.Result;
        if (!b.Result.Ok) return false;
        crop = b.Crop; above = b.Above; header = b.Header; footer = b.Footer; first = b.C0;
        if (crop is { } c) Log($"the part that scrolls: {c.X},{c.Y} {c.Width}x{c.Height}{(above != null ? $", {above.Height} rows above it kept" : "")}");
        Log($"header {header} rows, footer {footer} rows");
        stitcher = new(b.C0, header, footer, o.BudgetBytes, above);
        if (!stitcher.Fits(b.Result.Shift)) return true; // A single screen already fills the budget; the caller stops.
        stitcher.Append(b.C1, b.Result.Shift); joins = 1; offset = b.Result.Shift; minScore = b.Result.Score; strategy = how;
        Log($"join 1 ({how}): {b.Result}");
        return true;
    }

    public async Task<ScrollResult> RunAutoAsync(IEnumerable<Func<IScrollDriver?>> drivers)
    {
        started = o.Clock.Now;
        await KeysReleasedAsync();
        // The pointer rests where the user clicked, and the row under it lights up (a file list, a link): that lit row
        // stays put while the page moves, or goes dark at the first scroll, and spoils the join and the choice of pane.
        // It waits outside the window for the whole capture, and the window is given time to put the row out.
        using var away = o.PointerAway?.Invoke();
        first = source.Grab();
        if (away != null && !o.StopRequested()) { var (kind, rested, waited) = await FrameSettler.SettleAsync(source, first, o.Clock); first = rested; Log($"pointer moved off the window ({(kind == SettleKind.NoMotion ? "nothing changed" : $"the window redrew in {waited} ms")})"); }
        if (o.StopRequested()) return Report(ScrollStatus.Cancelled, "Stopped before scrolling.");
        IScrollDriver? driver = null;
        try
        {
            foreach (var make in drivers)
            {
                if (o.StopRequested()) return Report(ScrollStatus.Cancelled, "Stopped before scrolling.");
                if (target.Lost() is { } gone) return Report(ScrollStatus.TargetLost, gone);
                IScrollDriver? candidate;
                try { candidate = make(); } catch (Exception ex) { Log($"a way of scrolling failed to start: {ex.Message}"); continue; }
                if (candidate == null) continue;
                Log($"trying {candidate.Name}");
                if (candidate.AtEnd == true && candidate.Position is { } p && p <= 0.0001) { Log($"{candidate.Name}: nothing to scroll"); candidate.Dispose(); return Report(ScrollStatus.Completed, "The window has nothing to scroll; this is all of it."); }
                if (await ProbeAsync(candidate)) { driver = candidate; break; }
                candidate.Dispose();
            }
            if (driver == null) return Report(ScrollStatus.ScrollFailed, "None of the ways of scrolling moved this window.");
            if (joins == 0) return Report(ScrollStatus.SizeLimitReached, "One screen of this window already fills the size limit.");
            return await LoopAsync(driver);
        }
        finally { driver?.Dispose(); }
    }

    // A first step with this driver; kept only if the content moved up and the screens join.
    private async Task<bool> ProbeAsync(IScrollDriver d)
    {
        var amount = d.InitialAmount;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var pos0 = d.Position;
            if (!await d.StepAsync(amount)) { Log($"{d.Name}: cannot scroll"); return false; }
            var (kind, f1, waited) = await SettleAsync(first!);
            var pos1 = d.Position;
            if (kind == SettleKind.NoMotion)
            {
                Log($"{d.Name}: {amount:0.##} moved nothing ({waited} ms)");
                if (d.AtEnd == true) { Log($"{d.Name}: reports the end already"); return false; }
                amount = Math.Min(d.MaxAmount, amount * 2); continue;
            }
            if (Start(first!, f1, d.Name, out var result)) { Calibrate(d, amount, pos0, pos1, result.Shift); probeAmount = amount; return true; }
            var b = Begin(first!, f1);
            var wrongWay = ScrollAligner.Align(A(b.C1), A(b.C0), b.Header, b.Footer).Ok;
            Log($"{d.Name}: {(wrongWay ? "the content moved the wrong way" : $"the screens do not join: {result}")}");
            await d.BackAsync(amount);
            var (_, back, _) = await SettleAsync(f1);
            first = back;
            return false;
        }
        return false;
    }

    private double probeAmount;
    private double? unitsPx; // Pixels moved per driver unit (per position unit when the driver reports one).
    private void Calibrate(IScrollDriver d, double amount, double? pos0, double? pos1, int shift)
    {
        var units = pos0 is { } a && pos1 is { } b && b > a ? b - a : amount;
        if (units > 0 && shift > 0) unitsPx = shift / units;
    }
    private double Adapt(IScrollDriver d, double amount, double? pos0, double? pos1, int shift)
    {
        var wanted = PaneShare * Content;
        return Quantize(d, shift > 0 ? amount * wanted / shift : amount);
    }
    private static double Quantize(IScrollDriver d, double amount)
    {
        var q = d.Quantum > 0 ? Math.Max(1, Math.Round(amount / d.Quantum)) * d.Quantum : amount;
        return Math.Clamp(q, d.MinAmount, d.MaxAmount);
    }
    private int? Predict(double? pos0, double? pos1) =>
        pos0 is { } a && pos1 is { } b && unitsPx is { } px ? (int)Math.Round((b - a) * px) : null;
    private static int Tolerance(int? predicted) => predicted is { } p ? Math.Max(3, Math.Abs(p) / 20) : 0;

    private async Task<ScrollResult> LoopAsync(IScrollDriver d)
    {
        var amount = Quantize(d, probeAmount * PaneShare * Content / Math.Max(1, offset));
        var biggerTried = false; var steps = 1;
        while (true)
        {
            if (o.StopRequested()) return Report(ScrollStatus.Cancelled, "You stopped the capture.");
            if (target.Lost() is { } gone) return Report(ScrollStatus.TargetLost, gone);
            if (d.AtEnd == true) return Report(ScrollStatus.Completed, $"{d.Name} reports the end of the content.");
            if (steps++ >= o.MaxSteps) return Report(ScrollStatus.SizeLimitReached, $"The step limit ({o.MaxSteps} scrolls) was reached.");
            if (o.Clock.Now - started > o.MaxMilliseconds) return Report(ScrollStatus.SizeLimitReached, $"The time limit ({o.MaxMilliseconds / 60000} minutes) was reached.");
            var pos0 = d.Position;
            if (!await d.StepAsync(amount)) return Report(ScrollStatus.ScrollFailed, $"{d.Name} could not scroll any further.");
            var (kind, next, waited) = await SettleAsync(Last);
            var pos1 = d.Position; var predicted = Predict(pos0, pos1);
            if (kind == SettleKind.NoMotion)
            {
                if (d.AtEnd == true) { Log($"step {steps}: nothing moved; {d.Name} reports the end"); return Report(ScrollStatus.Completed, $"{d.Name} reports the end of the content."); }
                if (pos0 is { } a && pos1 is { } b && b > a && predicted is { } blank && blank > 0)
                {
                    // The position moved but the screen did not: a blank stretch. Its rows are blank whatever the distance.
                    if (blank <= Content - Math.Max(24, Content / 8))
                    {
                        if (!stitcher!.Fits(blank)) return Report(ScrollStatus.SizeLimitReached, SizeReason());
                        stitcher.Append(next, blank); joins++; offset += blank; Log($"join {joins}: blank stretch, {blank} px from the reported position");
                        biggerTried = false; continue;
                    }
                    Log($"step {steps}: blank stretch of {blank} px is too far to join safely; a smaller step");
                    if (!await BackAsync(d, amount)) return Report(ScrollStatus.AlignmentFailed, "Could not return to the last joined screen after a blank stretch.");
                    amount = Quantize(d, amount / 2); continue;
                }
                if (Stalled(waited) is { } end) return end;
                continue;
            }
            var r = ScrollAligner.Align(A(Last), A(next), header, footer, predicted, Tolerance(predicted));
            for (var attempt = 1; !r.Ok && attempt <= 3; attempt++)
            {
                if (attempt == 1 && ScrollAligner.Align(A(next), A(Last), header, footer).Ok) return Report(ScrollStatus.ScrollFailed, "The content moved the wrong way.");
                Log($"step {steps}: try {attempt}: {r}");
                if (o.StopRequested()) return Report(ScrollStatus.Cancelled, "You stopped the capture.");
                if (attempt == 1)
                {
                    await o.Clock.Delay(400); // Late content (a picture loading): look again.
                    var (againKind, again, againWaited) = await SettleAsync(Last); next = again; pos1 = d.Position; predicted = Predict(pos0, pos1);
                    // 3.5.3 (Directory Opus at the end of a list, wheel only): the window redrew a little and then showed the
                    // last joined screen again, so nothing scrolled. Going back a step here would move it up from a screen
                    // it never left; it is the same as a step that moved nothing.
                    if ((againKind == SettleKind.NoMotion || ScrollAligner.Align(A(Last), A(again), header, footer).Kind == AlignKind.NoMotion) && !(pos0 is { } p0 && pos1 is { } p1 && p1 > p0))
                    {
                        Log($"step {steps}: the change went away; nothing scrolled");
                        if (Stalled(againWaited) is { } end) return end;
                        goto nextStep;
                    }
                }
                else
                {
                    if (!await BackAsync(d, amount)) return Report(ScrollStatus.AlignmentFailed, $"The screens could not be joined ({r.Reason}) and the window did not return to the last joined screen.");
                    amount = Quantize(d, amount / 2);
                    pos0 = d.Position;
                    if (!await d.StepAsync(amount)) return Report(ScrollStatus.ScrollFailed, $"{d.Name} could not scroll any further.");
                    (kind, next, _) = await SettleAsync(Last); pos1 = d.Position; predicted = Predict(pos0, pos1);
                    if (kind == SettleKind.NoMotion) break;
                }
                r = ScrollAligner.Align(A(Last), A(next), header, footer, predicted, Tolerance(predicted));
            }
            if (!r.Ok) return Report(ScrollStatus.AlignmentFailed, $"The next screen could not be joined safely: {r.Reason}.");
            if (!stitcher!.Fits(r.Shift)) return Report(ScrollStatus.SizeLimitReached, SizeReason());
            stitcher.Append(next, r.Shift); joins++; biggerTried = false; offset += r.Shift; minScore = Math.Min(minScore, r.Score);
            Log($"join {joins}: {amount:0.##} → {r}{(kind == SettleKind.Unsettled ? " (still animating)" : "")}");
            Calibrate(d, amount, pos0, pos1, r.Shift);
            amount = Adapt(d, amount, pos0, pos1, r.Shift);
        nextStep:;
        }

        // A step that moved nothing: once a bigger step, then the end (inferred, unless the window says otherwise).
        ScrollResult? Stalled(int waited)
        {
            if (!biggerTried && amount < d.MaxAmount) { biggerTried = true; Log($"step {steps}: {amount:0.##} moved nothing ({waited} ms); a bigger step"); amount = Quantize(d, Math.Min(d.MaxAmount, amount * 2)); return null; }
            if (d.AtEnd == false) return Report(ScrollStatus.ScrollFailed, $"The window stopped moving although {d.Name} says it is not at the end.");
            Log($"step {steps}: nothing moved again; the end is inferred");
            return Report(ScrollStatus.EndInferred, "The content stopped moving. The window could not confirm this is the end.");
        }
    }

    // Goes back one step and checks the screen is the last one joined again.
    private async Task<bool> BackAsync(IScrollDriver d, double amount)
    {
        if (!await d.BackAsync(amount)) return false;
        var (_, back, _) = await SettleAsync(Last);
        if (FrameSettler.Near(back, Last)) return true;
        var r = ScrollAligner.Align(A(Last), A(back), header, footer);
        Log($"back: not where the last join was ({r})");
        return r.Kind == AlignKind.NoMotion;
    }

    private string SizeReason() => $"The picture reached the size limit ({stitcher!.MaxRows:N0} pixels tall at this width).";

    // By hand: the user scrolls, and each screen at rest is joined when it lines up below the last one. Esc finishes.
    public async Task<ScrollResult> ContinueManuallyAsync()
    {
        if (started < 0) started = o.Clock.Now;
        var from = o.Clock.Now;
        while (o.StopRequested() && o.Clock.Now - from < 5000) await o.Clock.Delay(50); // Let go of Esc first.
        if (!composed && stitcher == null && first == null) first = source.Grab();
        if (composed) throw new InvalidOperationException("The picture was already taken.");
        strategy = joins > 0 ? strategy + " then by hand" : "by hand";
        o.Notify?.Invoke("Scroll down at your own pace. Press Esc when you are done.");
        Log("scrolling by hand");
        var idleSince = o.Clock.Now; PixelFrame? moving = null, rejected = null; var noticeAt = -10_000L; string? noticeText = null;
        while (true)
        {
            if (o.StopRequested()) return Report(ScrollStatus.EndInferred, "You finished scrolling by hand.");
            if (target.Lost() is { } gone) return Report(ScrollStatus.TargetLost, gone);
            if (o.Clock.Now - idleSince > o.ManualIdleMilliseconds) return Report(ScrollStatus.EndInferred, $"Nothing was scrolled for {o.ManualIdleMilliseconds / 1000} seconds.");
            if (joins >= o.MaxSteps) return Report(ScrollStatus.SizeLimitReached, $"The step limit ({o.MaxSteps} joins) was reached.");
            await o.Clock.Delay(o.ManualPollMilliseconds);
            var f = Grab();
            if (FrameSettler.Near(f, Last) || (rejected != null && FrameSettler.Near(f, rejected))) { moving = null; continue; }
            idleSince = o.Clock.Now;
            if (moving == null || !FrameSettler.Near(f, moving)) { moving = f; continue; } // Still moving.
            moving = null;
            void Notice(string text) { if (text != noticeText || o.Clock.Now - noticeAt > 3000) { o.Notify?.Invoke(text); noticeAt = o.Clock.Now; noticeText = text; } Log(text); }
            if (stitcher == null)
            {
                if (Start(first!, f, "by hand", out var started1)) { if (joins == 0) return Report(ScrollStatus.SizeLimitReached, "One screen of this window already fills the size limit."); continue; }
                rejected = f; Notice(started1.Kind == AlignKind.NoMotion ? "Scroll the window down." : "Scroll down a little less at a time."); continue;
            }
            var r = ScrollAligner.Align(A(Last), A(f), header, footer);
            if (r.Ok)
            {
                if (!stitcher.Fits(r.Shift)) return Report(ScrollStatus.SizeLimitReached, SizeReason());
                stitcher.Append(f, r.Shift); joins++; offset += r.Shift; minScore = Math.Min(minScore, r.Score); rejected = null;
                Log($"join {joins} (by hand): {r}");
                continue;
            }
            if (r.Kind == AlignKind.NoMotion) continue;
            rejected = f;
            if (ScrollAligner.Align(A(f), A(Last), header, footer).Ok) Notice("That went up. Scroll down to carry on from where the capture is.");
            else Notice("Too far to join. Scroll back up a little.");
        }
    }

    private ScrollResult Report(ScrollStatus status, string reason)
    {
        Log($"{status}: {reason}");
        var lost = status == ScrollStatus.TargetLost;
        return new()
        {
            Status = status, Reason = reason, Strategy = strategy, Joins = joins, Confidence = minScore,
            CapturedExtent = Rows, LastVerifiedPosition = offset, Elapsed = TimeSpan.FromMilliseconds(o.Clock.Now - started),
            PeakWorkingBytes = stitcher?.PeakBytes ?? 0, Evidence = evidence.ToList(), TargetAlive = !lost,
            ContinueBlocked = lost ? "The window is no longer there as it was." : status == ScrollStatus.SizeLimitReached ? "The picture is at its size limit." : null,
        };
    }

    // The joined picture (or the one screen taken when nothing was joined). Once only: the joined rows are let go.
    public Drawing.Bitmap? Picture()
    {
        if (composed) throw new InvalidOperationException("The picture was already taken.");
        composed = true;
        try
        {
            if (stitcher != null) return stitcher.Finish();
            return first?.ToBitmap();
        }
        catch (Exception ex) when (ex is OutOfMemoryException or ArgumentException) { Log($"the picture could not be made: {ex.Message}"); return null; }
        finally { stitcher = null; first = null; above = null; }
    }
}
