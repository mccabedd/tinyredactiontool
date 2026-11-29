using System.IO;
using System.Diagnostics;
using TinyRedaction.Desktop;
using TinyRedaction.Desktop.Scrolling;


// 3.5.3 (Scroll Capture): the new capture driven by a made-up page on made-up time. Every result is compared row by row
// with the page it was taken from (header, the whole document so far, footer), so a join that repeats or skips rows,
// or lands a pixel off, is counted, not just "looks fine".
internal static class Release353Checks
{
    public static void Run(string output, Action<bool, string> check)
    {
        var watch = Stopwatch.StartNew();
        var context = SynchronizationContext.Current; SynchronizationContext.SetSynchronizationContext(null);
        // Every check runs and each failure is printed, then the first one stops the run as usual.
        var failures = new List<string>();
        void Soft(bool ok, string name) { if (ok) check(true, name); else { failures.Add(name); Console.WriteLine($"FAILED (3.5.3): {name}"); } }
        try { RunAll(Soft); } finally { SynchronizationContext.SetSynchronizationContext(context); }
        if (failures.Count > 0) check(false, $"{failures.Count} of the 3.5.3 checks; first: {failures[0]}");
        Console.WriteLine($"3.5.3 scroll checks took {watch.ElapsedMilliseconds} ms");
    }

    private static void RunAll(Action<bool, string> check)
    {
        Aligner(check);
        Settler(check);
        Stitcher(check);
        Long(check);                 // R01
        Endings(check);              // R05
        Hard(check);                 // R03/R04: look-alike rows, blank stretches, late pictures, floating parts, animation, smooth scrolling
        Lists(check);                // R02/R06: a file list (owner's hand test of candidate 2: the sides and the header were cut off)
        StopsAndLimits(check);       // R08
        ByHand(check);               // R07
        Prompt(check);               // R08 prompt
        Resources(check);            // R09 (part)
    }

    // ---- The made-up page -------------------------------------------------------------------------------------------

    internal sealed class VirtualClock : IScrollClock
    {
        public long Now { get; set; }
        public Task Delay(int milliseconds) { Now += milliseconds; return Task.CompletedTask; }
    }

    internal enum DriverKind { Uia, Wheel, None, Reverse, Overshoot }

    internal sealed class Page : IFrameSource
    {
        public const int W = 320, H = 400, HeaderH = 40, FooterH = 30, Bar = 10;
        public int ContentH => H - HeaderH - FooterH;
        public long DocHeight = 6000;
        public (int From, int To)? Blank, Repeated;
        public bool Button, Spinner;
        public bool Animated;          // The pictures are animated (a GIF): their middle redraws every 50 ms.
        public int LoadDelay;          // Pictures show grey until this long after they first appear.
        public int SmoothMs;           // Scrolling glides over this long.
        public Func<long, double>? Script; // By hand: the scroll offset at each moment.
        public readonly VirtualClock Clock = new();
        public long MaxOffset => Math.Max(0, DocHeight - ContentH);
        private double target, from; private long glideStart;
        private readonly Dictionary<long, long> seen = [];
        public int Grabs;

        public double Current
        {
            get
            {
                if (Script != null) return Math.Clamp(Script(Clock.Now), 0, MaxOffset);
                if (SmoothMs <= 0) return target;
                var t = Math.Clamp((Clock.Now - glideStart) / (double)SmoothMs, 0, 1);
                return from + (target - from) * (1 - (1 - t) * (1 - t));
            }
        }
        public double Target => target;
        public void ScrollTo(double to) { from = Current; glideStart = Clock.Now; target = Math.Clamp(Math.Round(to), 0, MaxOffset); }

        static uint Hash(long a, long b = 0, long c = 0)
        {
            var h = 2166136261u;
            h = (h ^ (uint)a) * 16777619u; h = (h ^ (uint)(a >> 32)) * 16777619u;
            h = (h ^ (uint)b) * 16777619u; h = (h ^ (uint)(b >> 32)) * 16777619u;
            h = (h ^ (uint)c) * 16777619u; h = (h ^ (uint)(c >> 32)) * 16777619u;
            h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15; return h;
        }
        // The document as it is once everything has loaded, drawn once per row.
        private readonly Dictionary<long, int[]> rows = [];
        public int Doc(long y, int x)
        {
            if (!rows.TryGetValue(y, out var row))
            {
                if (rows.Count > 40_000) rows.Clear();
                row = new int[W]; for (var i = 0; i < W; i++) row[i] = Draw(y, i); rows[y] = row;
            }
            return row[x];
        }
        private int Draw(long y, int x)
        {
            if (Blank is { } b && y >= b.From && y < b.To) return 0xFFFFFF;
            if (Repeated is { } r && y >= r.From && y < r.To)
            {
                var k = (y - r.From) % 24;
                if (k == 0) return 0xB0B0B0;
                return k is >= 8 and < 15 && (x is >= 20 and < 60 || x is >= 100 and < 180 || x is >= 220 and < 260) ? 0x202020 : 0xFFFFFF;
            }
            if (IsPicture(y, out _)) return (int)(0x3060A0 + ((y * 3 + x * 5) & 0x3F) * 0x010101);
            var line = y / 20; var row = (int)(y % 20);
            if (row is < 4 or >= 16) return 0xFFFFFF;
            var seed = Hash(line);
            var x0 = 12 + (int)(seed % 30); var cursor = x0;
            for (var word = 0; word < 12 && cursor < W - 30; word++)
            {
                var len = 12 + (int)(Hash(line, word) % 44);
                if (x >= cursor && x < cursor + len)
                    return (Hash(line, x / 3, row / 3) & 3) != 0 ? 0x101010 + (int)(Hash(line, word, 7) % 0x40) * 0x010101 : 0xFFFFFF;
                cursor += len + 8;
            }
            return 0xFFFFFF;
        }
        static bool IsPicture(long y, out long index) { index = y / 900; var k = y % 900; return k is >= 500 and < 620; }
        public bool AnimatedAt(long docY, int x) => IsPicture(docY, out _) && x is >= 40 and < 200;
        static int HeaderPx(int y, int x) => y == HeaderH - 1 ? 0x404040 : (y is >= 12 and < 28 && x is >= 16 and < 120 && ((x / 4 + y / 4) & 1) == 0) ? 0x2050A0 : 0xE8EEF8;
        static int FooterPx(int y, int x) => y == 0 ? 0x404040 : (y is >= 9 and < 21 && x is >= 180 and < 300 && ((x / 5 + y / 3) & 1) == 0) ? 0x505050 : 0xF0F0F0;

        public PixelFrame Grab()
        {
            Grabs++;
            var off = (long)Math.Round(Current); var px = new int[W * H];
            for (var y = 0; y < H; y++)
                for (var x = 0; x < W; x++)
                {
                    int v;
                    if (y < HeaderH) v = HeaderPx(y, x);
                    else if (y >= H - FooterH) v = FooterPx(y - (H - FooterH), x);
                    else
                    {
                        var dy = off + y - HeaderH;
                        if (x >= W - Bar)
                        {
                            var thumbTop = (int)(MaxOffset == 0 ? 0 : off * (ContentH - 40) / MaxOffset);
                            v = y - HeaderH >= thumbTop && y - HeaderH < thumbTop + 40 ? 0x707070 : 0xDDDDDD;
                        }
                        else
                        {
                            v = Doc(dy, x);
                            if (Animated && AnimatedAt(dy, x)) v = (int)(Hash(Clock.Now / 50, dy / 6, x / 6) & 0xFFFFFF);
                            if (LoadDelay > 0 && IsPicture(dy, out var idx))
                            {
                                if (!seen.TryGetValue(idx, out var first)) seen[idx] = first = Clock.Now;
                                if (Clock.Now - first < LoadDelay) v = 0xC0C0C0;
                            }
                        }
                        if (Button && y >= H - FooterH - 60 && y < H - FooterH - 28 && x >= W - 90 && x < W - 30) v = (y + x) % 7 == 0 ? 0xFFFF00 : 0x0050FF;
                        if (Spinner && y >= HeaderH + 20 && y < HeaderH + 36 && x >= 30 && x < 46) v = (Clock.Now / 100 % 4) switch { 0 => 0xFF0000, 1 => 0x00A000, 2 => 0x0000FF, _ => 0xFF8000 };
                    }
                    px[y * W + x] = v;
                }
            return new(W, H, px);
        }

        // Rows of the result that differ from header + document[0..n) + footer, comparing the columns left of the scroll
        // bar margin (and leaving out the spinner's columns and, in the last screen, the floating button).
        public (int Bad, int DocRows, string First) Compare(System.Drawing.Bitmap bitmap)
        {
            var f = PixelFrame.From(bitmap); var n = f.Height - HeaderH - FooterH; var bad = 0; var first = "";
            for (var y = 0; y < f.Height; y++)
            {
                var lastScreen = y >= f.Height - FooterH - ContentH;
                for (var x = 0; x < W - 24; x++)
                {
                    if (Spinner && x >= 30 && x < 46) continue;
                    if (Button && lastScreen && x >= W - 92) continue;
                    if (Animated && y >= HeaderH && y < HeaderH + n && AnimatedAt(y - HeaderH, x)) continue; // Any of its pictures will do.
                    var want = y < HeaderH ? HeaderPx(y, x) : y >= HeaderH + n ? FooterPx(y - HeaderH - n, x) : Doc(y - HeaderH, x);
                    if ((f.Px[y * f.Width + x] & 0xFFFFFF) != want) { bad++; if (first.Length == 0) first = $"row {y} x {x}"; break; }
                }
            }
            return (bad, n, first);
        }
    }

    internal sealed class Driver(Page page, DriverKind kind) : IScrollDriver
    {
        public int Steps, Backs;
        public string Name => kind.ToString();
        public double InitialAmount => kind == DriverKind.Uia ? Math.Max(0.5, page.ContentH * 0.45 * 100 / Math.Max(1, page.MaxOffset)) : 120;
        public double MinAmount => kind == DriverKind.Uia ? 0.01 : 30;
        public double MaxAmount => kind == DriverKind.Uia ? Math.Max(1, page.ContentH * 0.9 * 100 / Math.Max(1, page.MaxOffset)) : 240;
        public double Quantum => kind == DriverKind.Uia ? 0 : 30;
        public double? Position => kind == DriverKind.Uia ? page.Target * 100.0 / Math.Max(1, page.MaxOffset) : null;
        public bool? AtEnd => kind == DriverKind.Uia ? page.Target >= page.MaxOffset : null;
        private double Px(double amount) => kind == DriverKind.Uia ? amount * page.MaxOffset / 100 : amount * 100 / 120;
        public Task<bool> StepAsync(double amount)
        {
            Steps++;
            switch (kind)
            {
                case DriverKind.Uia: case DriverKind.Wheel: page.ScrollTo(page.Target + Px(amount)); break;
                case DriverKind.Reverse: page.ScrollTo(page.Target - Px(amount)); break;
                case DriverKind.Overshoot: page.ScrollTo(page.Target + 3 * page.ContentH); break;
            }
            return Task.FromResult(true);
        }
        public Task<bool> BackAsync(double amount)
        {
            Backs++;
            switch (kind)
            {
                case DriverKind.Uia: case DriverKind.Wheel: page.ScrollTo(page.Target - Px(amount)); break;
                case DriverKind.Reverse: page.ScrollTo(page.Target + Px(amount)); break;
                case DriverKind.Overshoot: page.ScrollTo(page.Target - 3 * page.ContentH); break;
            }
            return Task.FromResult(true);
        }
        public bool Disposed;
        public void Dispose() => Disposed = true;
    }

    internal sealed class Target(Func<string?> lost) : IScrollTarget { public string? Lost() => lost(); }

    private static ScrollOptions Options(Page page, Func<bool>? stop = null, long budget = 256L << 20, int maxSteps = 1500, List<string>? notes = null) => new()
    {
        Clock = page.Clock, StopRequested = stop ?? (() => false), ModifierHeld = () => false, BudgetBytes = budget, MaxSteps = maxSteps,
        DetectPane = false, Notify = notes == null ? null : notes.Add, ManualIdleMilliseconds = 20_000,
    };

    private static (ScrollResult Result, System.Drawing.Bitmap? Bitmap, ScrollSession Session) Auto(Page page, ScrollOptions options, IScrollTarget? target = null, params DriverKind[] kinds)
    {
        var session = new ScrollSession(page, target ?? new AlwaysThere(), options);
        var drivers = kinds.Select(k => (Func<IScrollDriver?>)(() => new Driver(page, k))).ToList();
        var result = session.RunAutoAsync(drivers).GetAwaiter().GetResult();
        return (result, session.Picture(), session);
    }

    private static string Show(ScrollResult r) => $"{r.Status} ({r.Reason}) joins {r.Joins}, {r.Strategy}";
    private static string Tail(ScrollResult r) => string.Join(" | ", r.Evidence.TakeLast(4));

    // ---- The parts ----------------------------------------------------------------------------------------------------

    private static void Aligner(Action<bool, string> check)
    {
        var page = new Page { DocHeight = 4000 };
        var a = new AlignFrame(page.Grab(), 24);
        foreach (var shift in new[] { 1, 7, 50, 133, 200, 280 })
        {
            page.ScrollTo(shift);
            var b = new AlignFrame(page.Grab(), 24);
            var r = ScrollAligner.Align(a, b, Page.HeaderH, Page.FooterH);
            check(r.Ok && r.Shift == shift, $"3.5.3: the aligner finds a {shift}-pixel scroll exactly ({r})");
            page.ScrollTo(0);
        }
        var (h, f) = ScrollAligner.StickyMargins([a, new AlignFrame(Scrolled(page, 130), 24)]);
        check(h == Page.HeaderH && f == Page.FooterH, $"3.5.3: the sticky header and footer are measured ({h}, {f})");
        check(ScrollAligner.Align(a, new AlignFrame(page.Grab(), 24), h, f).Kind == AlignKind.NoMotion, "3.5.3: an unchanged screen is no motion");
        var spin = new Page { DocHeight = 4000, Spinner = true };
        var s0 = new AlignFrame(spin.Grab(), 24); spin.Clock.Now += 100;
        check(ScrollAligner.Align(s0, new AlignFrame(spin.Grab(), 24), h, f).Kind == AlignKind.NoMotion, "3.5.3: a spinner alone is not a scroll");
        var blank = new Page { DocHeight = 4000, Blank = (0, 2000) };
        var b0 = new AlignFrame(blank.Grab(), 24); blank.ScrollTo(100);
        var br = ScrollAligner.Align(b0, new AlignFrame(blank.Grab(), 24), h, f);
        check(br.Kind == AlignKind.NoMotion, $"3.5.3: a blank page scrolled is not mistaken for a join ({br.Kind})");
        var rep = new Page { DocHeight = 4000, Repeated = (0, 3000) };
        var r0 = new AlignFrame(rep.Grab(), 24); rep.ScrollTo(130);
        var rr = ScrollAligner.Align(r0, new AlignFrame(rep.Grab(), 24), h, f);
        check(rr.Kind == AlignKind.Ambiguous, $"3.5.3: identical table rows are reported as ambiguous, not guessed ({rr})");
        var rp = ScrollAligner.Align(r0, new AlignFrame(rep.Grab(), 24), h, f, 130, 5);
        check(rp.Ok && rp.Shift == 130 && rp.Corroborated, $"3.5.3: the reported scroll position chooses between look-alike rows ({rp})");
        var rw = ScrollAligner.Align(r0, new AlignFrame(rep.Grab(), 24), h, f, 145, 5);
        check(!rw.Ok, $"3.5.3: a position that fits none of the matches is not forced ({rw.Kind})");
        // The 3.2 joiner, kept for comparison (decision 04.1), on the same look-alike pair.
        using var ba = r0.Frame.ToBitmap(); using var bb = new AlignFrame(rep.Grab(), 24).Frame.ToBitmap();
        Console.WriteLine($"3.5.3 comparison: the 3.2 joiner on look-alike rows (true shift 130) answered {ScrollingCapture.FindShift(ba, bb, h, f)}");
    }
    private static PixelFrame Scrolled(Page page, int to) { page.ScrollTo(to); var f = page.Grab(); page.ScrollTo(0); return f; }

    private static void Settler(Action<bool, string> check)
    {
        var page = new Page { DocHeight = 4000 }; var reference = page.Grab();
        var (kind, _, waited) = FrameSettler.SettleAsync(page, reference, page.Clock).GetAwaiter().GetResult();
        check(kind == SettleKind.NoMotion && waited >= FrameSettler.FirstMotionLimit && waited < FrameSettler.Limit, $"3.5.3: no motion is decided after about 0.9 s ({kind}, {waited} ms)");
        page.ScrollTo(150);
        var (k2, f2, w2) = FrameSettler.SettleAsync(page, reference, page.Clock).GetAwaiter().GetResult();
        check(k2 == SettleKind.Settled && w2 < 400 && f2.SameAs(page.Grab()), $"3.5.3: an instant scroll settles quickly ({k2}, {w2} ms)");
        var smooth = new Page { DocHeight = 4000, SmoothMs = 350 }; var r0 = smooth.Grab(); smooth.ScrollTo(180);
        var (k3, f3, w3) = FrameSettler.SettleAsync(smooth, r0, smooth.Clock).GetAwaiter().GetResult();
        check(k3 == SettleKind.Settled && w3 >= 350 && Math.Abs(smooth.Current - 180) < 0.5, $"3.5.3: a gliding scroll is waited out ({k3}, {w3} ms)");
        var late = new Page { DocHeight = 4000, LoadDelay = 100 }; var l0 = late.Grab(); late.ScrollTo(300);
        var (k4, f4, _) = FrameSettler.SettleAsync(late, l0, late.Clock).GetAwaiter().GetResult();
        late.Clock.Now += 1000;
        check(k4 == SettleKind.Settled && f4.SameAs(late.Grab()), "3.5.3: a picture that loads just after the scroll is waited for");
        var spin = new Page { DocHeight = 4000, Spinner = true }; var p0 = spin.Grab(); spin.ScrollTo(100);
        var (k5, _, w5) = FrameSettler.SettleAsync(spin, p0, spin.Clock).GetAwaiter().GetResult();
        check(k5 == SettleKind.Settled && w5 < 600, $"3.5.3: a spinner does not hold the scroll up ({k5}, {w5} ms)");
        // An animated picture (a GIF on a web page) changes the screen all the time: it is told from scrolling by staying
        // in one place, marked live and left out (candidate 3, Firefox: every join failed at 0.91).
        var gif = new Page { DocHeight = 4000, Animated = true }; gif.ScrollTo(200); var g0 = gif.Grab(); gif.ScrollTo(350);
        var (k6, f6, w6) = FrameSettler.SettleAsync(gif, g0, gif.Clock).GetAwaiter().GetResult();
        var liveRight = f6.Live != null && f6.LiveAt(100, 250) && !f6.LiveAt(100, 100) && !f6.LiveAt(260, 250);
        check(k6 == SettleKind.Settled && w6 < 600 && liveRight, $"3.5.3 R04: an animated picture does not hold the scroll up and is marked as changing by itself ({k6}, {w6} ms, live {liveRight})");
        var (k7, _, w7) = FrameSettler.SettleAsync(gif, f6, gif.Clock).GetAwaiter().GetResult();
        check(k7 == SettleKind.NoMotion, $"3.5.3 R04: an animated picture alone, with nothing scrolled, is not taken for a scroll ({k7}, {w7} ms)");
        var a0 = new AlignFrame(f6, 24); gif.ScrollTo(450); var (_, f8, _) = FrameSettler.SettleAsync(gif, f6, gif.Clock).GetAwaiter().GetResult();
        var ar = ScrollAligner.Align(a0, new AlignFrame(f8, 24), Page.HeaderH, Page.FooterH);
        var bare = new PixelFrame(f8.Width, f8.Height, f8.Px); var plain = new PixelFrame(f6.Width, f6.Height, f6.Px);
        var old = ScrollAligner.Align(new AlignFrame(plain, 24), new AlignFrame(bare, 24), Page.HeaderH, Page.FooterH);
        check(ar.Ok && ar.Shift == 100 && !old.Ok, $"3.5.3 R04: screens with an animated picture join once it is left out ({ar}; without: {old.Kind} {old.Score:0.000})");
    }

    private static void Stitcher(Action<bool, string> check)
    {
        var page = new Page { DocHeight = 2000 };
        var first = page.Grab();
        var s = new ScrollStitcher(first, Page.HeaderH, Page.FooterH, 64L << 20);
        var total = 0;
        foreach (var step in new[] { 100, 150, 37, 200 }) { total += step; page.ScrollTo(total); s.Append(page.Grab(), step); }
        check(s.Rows + s.Footer == Page.H + total, $"3.5.3: the stitcher holds exactly the rows the scrolls showed ({s.Rows + s.Footer})");
        using var bitmap = s.Finish();
        var (bad, rows, at) = page.Compare(bitmap);
        check(bad == 0 && rows == Page.H - Page.HeaderH - Page.FooterH + total, $"3.5.3: stitched rows match the page with no repeat or gap ({bad} bad, first at {at})");
        var small = new ScrollStitcher(first, Page.HeaderH, Page.FooterH, (long)Page.W * 4 * 600);
        check(small.MaxRows == 600 && small.Fits(200) && !small.Fits(201), $"3.5.3: the size limit counts the footer still to come ({small.MaxRows})");
        var threw = false; try { small.Append(Scrolled(page, 201), 201); } catch (InvalidOperationException) { threw = true; }
        check(threw, "3.5.3: the stitcher never cuts a strip silently at the limit");
    }

    // ---- Whole captures -----------------------------------------------------------------------------------------------

    private static void Long(Action<bool, string> check)
    {
        var page = new Page { DocHeight = 30_000 };
        var (r, bmp, _) = Auto(page, Options(page), null, DriverKind.Uia);
        using (bmp)
        {
            var (bad, rows, at) = page.Compare(bmp!);
            check(r.Status == ScrollStatus.Completed && r.VerifiedComplete, $"3.5.3 R01: a 30,000-pixel page ends verified ({Show(r)})");
            check(rows == 30_000 && bad == 0, $"3.5.3 R01: all 30,000 rows, none repeated or skipped ({rows} rows, {bad} bad, {at})");
            check(r.Joins > 120 && bmp!.Height > 20_000, $"3.5.3 R01: past the old 120-step and 20,000-pixel limits ({r.Joins} joins, {bmp!.Height} px)");
            check(r.Confidence >= ScrollAligner.MatchScore && r.CapturedExtent == bmp.Height && r.LastVerifiedPosition == page.MaxOffset, $"3.5.3: the result reports extent, position and confidence ({r.CapturedExtent}, {r.LastVerifiedPosition}, {r.Confidence:0.000})");
        }
        var wheel = new Page { DocHeight = 8000 };
        var (w, wb, _) = Auto(wheel, Options(wheel), null, DriverKind.Wheel);
        using (wb)
        {
            var (bad, rows, at) = wheel.Compare(wb!);
            check(w.Status == ScrollStatus.EndInferred && !w.VerifiedComplete && !w.Incomplete, $"3.5.3 R05: with the wheel the end is inferred, and said so ({Show(w)})");
            check(rows == 8000 && bad == 0, $"3.5.3: the wheel capture is still exact ({rows} rows, {bad} bad, {at})");
        }
    }

    private static void Endings(Action<bool, string> check)
    {
        var none = new Page { DocHeight = 8000 };
        var (n, nb, _) = Auto(none, Options(none), null, DriverKind.None);
        using (nb) check(n.Status == ScrollStatus.ScrollFailed && nb != null && nb.Height == Page.H, $"3.5.3 R05: a window that does not scroll is ScrollFailed, with the one screen ({Show(n)})");
        var rev = new Page { DocHeight = 8000 }; rev.ScrollTo(3000);
        var (v, vb, _) = Auto(rev, Options(rev), null, DriverKind.Reverse);
        vb?.Dispose();
        check(v.Status == ScrollStatus.ScrollFailed && v.Evidence.Any(e => e.Contains("wrong way")), $"3.5.3 R05: content moving the wrong way is caught ({Show(v)})");
        var fall = new Page { DocHeight = 5000 };
        var (fb, fbb, _) = Auto(fall, Options(fall), null, DriverKind.None, DriverKind.Reverse, DriverKind.Wheel);
        using (fbb) check(fb.Status == ScrollStatus.EndInferred && fb.Strategy == "Wheel" && fall.Compare(fbb!).Bad == 0, $"3.5.3: a way of scrolling that fails falls through to the next ({Show(fb)})");
        var over = new Page { DocHeight = 8000 };
        var (o, ob, _) = Auto(over, Options(over), null, DriverKind.Overshoot);
        ob?.Dispose();
        check(o.Status is ScrollStatus.ScrollFailed or ScrollStatus.AlignmentFailed && o.Incomplete, $"3.5.3 R05: a scroll that jumps past the screen is not joined ({Show(o)})");
        var fits = new Page { DocHeight = 300 };
        var (ft, ftb, _) = Auto(fits, Options(fits), null, DriverKind.Uia);
        using (ftb) check(ft.Status == ScrollStatus.Completed && ftb!.Height == Page.H, $"3.5.3: a window with nothing to scroll is complete at once ({Show(ft)})");
        var statuses = new[] { ScrollStatus.Completed, ScrollStatus.EndInferred, ScrollStatus.ScrollFailed, ScrollStatus.AlignmentFailed, ScrollStatus.SizeLimitReached, ScrollStatus.Cancelled, ScrollStatus.TargetLost };
        check(statuses.Select(ScrollResult.Describe).Distinct().Count() == statuses.Length, "3.5.3 R05: every ending has its own description");
    }

    private static void Hard(Action<bool, string> check)
    {
        // Look-alike table rows: the position chooses; without a position the capture stops rather than guessing.
        var table = new Page { DocHeight = 6000, Repeated = (1000, 3000) };
        var (t, tb, _) = Auto(table, Options(table), null, DriverKind.Uia);
        using (tb) { var c = table.Compare(tb!); check(t.Status == ScrollStatus.Completed && c.Bad == 0 && c.DocRows == 6000, $"3.5.3 R03: 2,000 pixels of identical table rows join exactly using the position ({Show(t)}, {c.Bad} bad)"); }
        var table2 = new Page { DocHeight = 6000, Repeated = (1000, 3000) };
        var (t2, t2b, _) = Auto(table2, Options(table2), null, DriverKind.Wheel);
        using (t2b)
        {
            var c = table2.Compare(t2b!);
            check(t2.Status == ScrollStatus.AlignmentFailed && c.Bad == 0, $"3.5.3 R03: without a position, look-alike rows stop the capture and what was joined is exact ({Show(t2)}, {c.Bad} bad)");
        }
        // A blank stretch taller than the screen.
        var blank = new Page { DocHeight = 6000, Blank = (1500, 2600) };
        var (b, bb, _) = Auto(blank, Options(blank), null, DriverKind.Uia);
        using (bb) { var c = blank.Compare(bb!); check(b.Status == ScrollStatus.Completed && c.Bad == 0 && c.DocRows == 6000, $"3.5.3 R03: a blank stretch taller than the screen is crossed using the position ({Show(b)}, {c.Bad} bad, {c.DocRows} rows)"); }
        // Pictures that load late, a floating button, a spinner, gliding scrolls.
        foreach (var (name, page) in new (string, Page)[]
        {
            ("late pictures", new Page { DocHeight = 6000, LoadDelay = 100 }),
            ("a floating button", new Page { DocHeight = 6000, Button = true }),
            ("a spinner", new Page { DocHeight = 6000, Spinner = true }),
            ("gliding scrolls", new Page { DocHeight = 6000, SmoothMs = 300 }),
            ("an animated picture", new Page { DocHeight = 6000, Animated = true }),
        })
        {
            var (r, rb, _) = Auto(page, Options(page), null, DriverKind.Uia);
            using (rb) { var c = page.Compare(rb!); check(r.Status == ScrollStatus.Completed && c.Bad == 0 && c.DocRows == 6000, $"3.5.3 R04: {name}: complete and exact ({Show(r)}, {c.Bad} bad, first at {c.First}; {Tail(r)})"); }
            var wpage = new Page { DocHeight = 6000, LoadDelay = page.LoadDelay, Button = page.Button, Spinner = page.Spinner, SmoothMs = page.SmoothMs, Animated = page.Animated };
            var (wr, wrb, _) = Auto(wpage, Options(wpage), null, DriverKind.Wheel);
            using (wrb) { var c = wpage.Compare(wrb!); check(wr.Status == ScrollStatus.EndInferred && c.Bad == 0 && c.DocRows == 6000, $"3.5.3 R04: {name} with the wheel: exact ({Show(wr)}, {c.Bad} bad, first at {c.First})"); }
        }
    }

    // A dark file list like Directory Opus or Explorer's Details view: a still column header, then rows 19 pixels apart,
    // each with a chevron, a folder icon and a name of its own, and Size, Type and Modified columns that read the same
    // on every row ("empty", "File Folder", "Today 16:14"), and the list's scroll bar. While the pointer rests on the
    // list the row under it is lit. Those same-on-every-row columns look unmoved after a scroll of whole rows; that and
    // the lit row cut the picture down to the name column, without the header, in candidate 2.
    internal sealed class FileList : IFrameSource
    {
        public const int W = 460, H = 500, HeaderH = 22, Pitch = 19, Bar = 14, Rows = 200, PointerY = 300;
        public int ContentH => H - HeaderH;
        public long MaxOffset => Rows * Pitch - ContentH;
        public readonly VirtualClock Clock = new();
        public bool Hovered = true;     // The pointer rests on the list.
        public int GrabsHovered;
        public int Offset;
        // Directory Opus at the end of the list: a wheel step that moves nothing makes it redraw a patch for a moment.
        public bool BlipOnStall; public long BlipUntil = -1; public int Blips;
        static uint Hash(long a, long b = 0, long c = 0) { var h = 2166136261u; foreach (var v in new[] { a, b, c }) { h = (h ^ (uint)v) * 16777619u; h = (h ^ (uint)(v >> 32)) * 16777619u; } h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15; return h; }
        static bool Text(long seed, int x, int y) => y is >= 5 and < 14 && (Hash(seed, x / 2, y / 3) & 3) != 0 && x % 7 != 6;
        public static int HeaderPx(int y, int x) => y == HeaderH - 1 ? 0x505050 : x is 220 or 270 or 370 ? 0x404040
            : x is >= 6 and < 40 && Text(901, x, y - 3) || x is >= 228 and < 256 && Text(902, x, y - 3) || x is >= 276 and < 304 && Text(903, x, y - 3) || x is >= 376 and < 428 && Text(904, x, y - 3) ? 0xD0D0D0 : 0x202020;
        // A row as it looks with nothing lit.
        public static int RowPx(long row, int y, int x)
        {
            if (x is >= 4 and < 10 && y is >= 6 and < 13 && Math.Abs(x - 4 - Math.Abs(y - 9)) <= 1) return 0x4090E0;   // Chevron
            if (x is >= 18 and < 33 && y is >= 4 and < 15) return y < 6 && x > 25 ? 0x1E1E1E : 0xF0C040;              // Folder icon
            if (x is >= 36 and < 36 + 120 && Text(row + 1000, x, y)) return 0xE0E0E0;                                  // Name, its own per row
            if (x is >= 228 and < 262 && Text(1, x, y) || x is >= 276 and < 340 && Text(2, x, y) || x is >= 380 and < 444 && Text(3, x, y)) return 0xC8C8C8;
            return 0x1E1E1E;
        }
        public void ScrollTo(double to) => Offset = (int)Math.Clamp(Math.Round(to), 0, MaxOffset);
        public PixelFrame Grab()
        {
            if (Hovered) GrabsHovered++;
            var px = new int[W * H]; var litRow = Hovered ? (Offset + PointerY - HeaderH) / Pitch : -1;
            for (var y = 0; y < H; y++)
                for (var x = 0; x < W; x++)
                {
                    int v;
                    if (y < HeaderH) v = HeaderPx(y, x);
                    else if (x >= W - Bar) { var thumb = (int)(Offset * (ContentH - 60L) / MaxOffset); v = y - HeaderH >= thumb && y - HeaderH < thumb + 60 ? 0x808080 : 0x2A2A2A; }
                    else
                    {
                        var doc = Offset + y - HeaderH; long row = doc / Pitch;
                        v = RowPx(row, doc % Pitch, x);
                        if (row == litRow && v == 0x1E1E1E) v = x is 16 or 300 || doc % Pitch is 0 or 18 && x is >= 16 and <= 300 ? 0x6080B0 : 0x26364A;
                    }
                    px[y * W + x] = v;
                }
            if (Clock.Now < BlipUntil)
                for (var y = 200; y < 240; y++) for (var x = 160; x < 280; x++) px[y * W + x] = 0x3050A0;
            return new(W, H, px);
        }
        // Rows of the picture that differ from the header and the list with nothing lit (columns 0 to `width`).
        public (int Bad, int DocRows, string First) Compare(System.Drawing.Bitmap bitmap, int width)
        {
            var f = PixelFrame.From(bitmap); var bad = 0; var first = "";
            for (var y = 0; y < f.Height; y++)
                for (var x = 0; x < Math.Min(width, f.Width); x++)
                {
                    var want = y < HeaderH ? HeaderPx(y, x) : RowPx((y - HeaderH) / Pitch, (y - HeaderH) % Pitch, x);
                    if ((f.Px[y * f.Width + x] & 0xFFFFFF) != want) { bad++; if (first.Length == 0) first = $"row {y} x {x}"; break; }
                }
            return (bad, f.Height - HeaderH, first);
        }
    }
    // The mouse wheel on the list: 120 is six rows; no position and no end.
    internal sealed class ListWheel(FileList list) : IScrollDriver
    {
        public string Name => "wheel";
        public double InitialAmount => 120; public double MinAmount => 20; public double MaxAmount => 400; public double Quantum => 20;
        public double? Position => null; public bool? AtEnd => null;
        public Task<bool> StepAsync(double amount)
        {
            var was = list.Offset; list.ScrollTo(list.Offset + amount * 19 / 20);
            if (list.Offset == was && list.BlipOnStall) { list.BlipUntil = list.Clock.Now + 600; list.Blips++; }
            return Task.FromResult(true);
        }
        public Task<bool> BackAsync(double amount) { list.ScrollTo(list.Offset - amount * 19 / 20); return Task.FromResult(true); }
        public void Dispose() { }
    }
    private sealed class Parking(FileList list) : IDisposable { public bool Back; public void Dispose() { list.Hovered = true; Back = true; } }

    private static void Lists(Action<bool, string> check)
    {
        // The pane, from a lit first picture and an unlit second one six rows on (as Directory Opus draws them).
        var list = new FileList(); var f0 = list.Grab(); list.Hovered = false; list.ScrollTo(6 * FileList.Pitch); var f1 = list.Grab();
        using (var b0 = f0.ToBitmap()) using (var b1 = f1.ToBitmap())
        {
            var pane = ScrollingCapture.PartToKeep(b0, b1, new(200, FileList.PointerY), false);
            check(pane is { } p && p.X <= 4 && p.Right >= 444 && p.Right <= FileList.W - FileList.Bar,
                $"3.5.3 R02: a file list's pane takes in its chevrons, icons and the columns that read the same on every row, not its scroll bar ({pane})");
            var above = pane is { } q ? ScrollingCapture.BarAbove(b0, b1, q) : -1;
            check(pane is { } r && r.Y - above == 0 && r.Y <= FileList.HeaderH,
                $"3.5.3 R02: the column header right above the list is taken in ({pane}, {above} rows above)");
        }
        // The whole capture: the pointer is moved off the list first, the list comes out whole, header once, nothing lit.
        var whole = new FileList(); Parking? parking = null;
        var options = new ScrollOptions
        {
            Clock = whole.Clock, ModifierHeld = () => false, ScrollPoint = new(200, FileList.PointerY),
            PointerAway = () => { whole.Hovered = false; return parking = new Parking(whole); },
        };
        var session = new ScrollSession(whole, new AlwaysThere(), options);
        var result = session.RunAutoAsync([() => new ListWheel(whole)]).GetAwaiter().GetResult();
        using var picture = session.Picture();
        var c = picture == null ? (Bad: -1, DocRows: 0, First: "") : whole.Compare(picture, 444);
        check(result.Status == ScrollStatus.EndInferred && picture != null && picture.Width >= 444 && c.Bad == 0 && c.DocRows == FileList.Rows * FileList.Pitch,
            $"3.5.3 R06: a file list with the wheel comes out whole: full width, header once, every row once ({Show(result)}, {picture?.Width}x{picture?.Height}, {c.Bad} bad, first at {c.First}; {Tail(result)})");
        // At the end, a wheel step that moves nothing but makes the list redraw a patch for a moment (Directory Opus): the
        // end is inferred, not "could not join" from going back a step the list never took (candidate 3, live).
        var blipping = new FileList { Hovered = false, BlipOnStall = true };
        var blipSession = new ScrollSession(blipping, new AlwaysThere(), new ScrollOptions { Clock = blipping.Clock, ModifierHeld = () => false, ScrollPoint = new(200, FileList.PointerY) });
        var blipResult = blipSession.RunAutoAsync([() => new ListWheel(blipping)]).GetAwaiter().GetResult();
        using (var blipPicture = blipSession.Picture())
        {
            var bc = blipPicture == null ? (Bad: -1, DocRows: 0, First: "") : blipping.Compare(blipPicture, 444);
            check(blipResult.Status == ScrollStatus.EndInferred && blipping.Blips > 0 && bc.Bad == 0 && bc.DocRows == FileList.Rows * FileList.Pitch,
                $"3.5.3 R06: a list that redraws a patch when the wheel can go no further still ends EndInferred, whole ({Show(blipResult)}, {blipping.Blips} redraws, {bc.Bad} bad, {bc.DocRows} rows; {Tail(blipResult)})");
        }
        check(whole.GrabsHovered == 0 && parking?.Back == true,
            $"3.5.3: the pointer is moved off the window before the first picture and put back after ({whole.GrabsHovered} pictures with a lit row)");
    }

    private static void StopsAndLimits(Action<bool, string> check)
    {
        var page = new Page { DocHeight = 20_000 };
        var (c, cb, _) = Auto(page, Options(page, stop: () => page.Clock.Now > 4000), null, DriverKind.Uia);
        using (cb)
        {
            var cmp = page.Compare(cb!);
            check(c.Status == ScrollStatus.Cancelled && c.Incomplete && c.ContinueBlocked == null && cmp.Bad == 0 && c.Joins > 2, $"3.5.3 R08: Esc stops with an exact partial picture ({Show(c)}, {cmp.Bad} bad)");
        }
        var lostAfter = 0; var lostPage = new Page { DocHeight = 20_000 };
        var (l, lb, _) = Auto(lostPage, Options(lostPage), new Target(() => ++lostAfter > 6 ? "The window was closed." : null), DriverKind.Uia);
        using (lb) check(l.Status == ScrollStatus.TargetLost && !l.TargetAlive && l.ContinueBlocked != null && lostPage.Compare(lb!).Bad == 0, $"3.5.3 R08: a window that closes ends the capture and blocks Continue ({Show(l)})");
        var feed = new Page { DocHeight = 50_000_000 };
        var (f, fb, _) = Auto(feed, Options(feed, budget: (long)Page.W * 4 * 5000), null, DriverKind.Wheel);
        using (fb)
        {
            var cmp = feed.Compare(fb!);
            check(f.Status == ScrollStatus.SizeLimitReached && fb!.Height <= 5000 && fb.Height > 4000 && cmp.Bad == 0 && f.ContinueBlocked != null, $"3.5.3 R08: an endless feed stops at the memory limit with an exact picture, footer included ({Show(f)}, {fb!.Height} px, {cmp.Bad} bad)");
        }
        var steps = new Page { DocHeight = 50_000_000 };
        var (s, sb, _) = Auto(steps, Options(steps, maxSteps: 25), null, DriverKind.Wheel);
        using (sb) check(s.Status == ScrollStatus.SizeLimitReached && s.Joins <= 25 && steps.Compare(sb!).Bad == 0, $"3.5.3 R08: the step limit stops an endless feed ({Show(s)})");
        var early = new Page { DocHeight = 6000 };
        var drv = new Driver(early, DriverKind.Uia);
        var session = new ScrollSession(early, new AlwaysThere(), Options(early, stop: () => true));
        var er = session.RunAutoAsync([() => drv]).GetAwaiter().GetResult();
        session.Picture()?.Dispose();
        check(er.Status == ScrollStatus.Cancelled && drv.Steps == 0, "3.5.3 R08: Esc before the first scroll sends no input at all");
        var stopAt = new Page { DocHeight = 20_000 }; var stopDriver = new Driver(stopAt, DriverKind.Uia); var stopped = false;
        var ss = new ScrollSession(stopAt, new AlwaysThere(), Options(stopAt, stop: () => stopped));
        var sr = ss.RunAutoAsync([() => { var d = stopDriver; return d; }]).ContinueWith(t => t.Result);
        stopped = true; // Already finished on made-up time; the driver is let go either way.
        sr.GetAwaiter().GetResult(); ss.Picture()?.Dispose();
        check(stopDriver.Disposed, "3.5.3 R08: the way of scrolling is always let go (the pointer put back)");
    }

    private static void ByHand(Action<bool, string> check)
    {
        // The user scrolls 150 pixels every half second, goes up once, jumps too far once and comes back, then presses Esc.
        var page = new Page { DocHeight = 6000 }; var notes = new List<string>();
        double Script(long t)
        {
            var step = t / 500;
            if (step < 8) return step * 150;            // 0..1050
            if (step == 8) return 900;                  // Up.
            if (step < 12) return 1050 + (step - 9) * 150; // 1050..1350
            if (step == 12) return 1350 + 600;          // Too far.
            if (step == 13) return 1350 + 200;          // Back.
            return Math.Min(1350 + 200 + (step - 13) * 150, 2500);
        }
        page.Script = Script;
        var session = new ScrollSession(page, new AlwaysThere(), Options(page, stop: () => page.Clock.Now > 15_000, notes: notes));
        var r = session.ContinueManuallyAsync().GetAwaiter().GetResult();
        using (var bmp = session.Picture())
        {
            var c = page.Compare(bmp!);
            check(r.Status == ScrollStatus.EndInferred && r.Reason.Contains("by hand") && c.Bad == 0 && c.DocRows == 2500 + page.ContentH, $"3.5.3 R07: scrolling by hand joins exactly to where the user stopped ({Show(r)}, {c.Bad} bad, {c.DocRows} rows)");
        }
        check(notes.Any(n => n.Contains("went up")) && notes.Any(n => n.Contains("Too far")), $"3.5.3 R07: going up or too far is pointed out ({string.Join(" / ", notes)})");

        // Resume: the automatic capture is stopped part-way, then carried on by hand to the end.
        var page2 = new Page { DocHeight = 6000 }; var manual = false; long handFrom = 0; double handStart = 0;
        var s2 = new ScrollSession(page2, new AlwaysThere(), Options(page2, stop: () => !manual ? page2.Clock.Now > 3000 : page2.Clock.Now > handFrom + 20_000));
        var auto = s2.RunAutoAsync([() => new Driver(page2, DriverKind.Uia)]).GetAwaiter().GetResult();
        manual = true; handFrom = page2.Clock.Now; handStart = page2.Target;
        page2.Script = t => handStart + Math.Max(0, (t - handFrom - 1000) / 400) * 140;
        var done = s2.ContinueManuallyAsync().GetAwaiter().GetResult();
        using (var bmp = s2.Picture())
        {
            var c = page2.Compare(bmp!);
            check(auto.Status == ScrollStatus.Cancelled && done.Status == ScrollStatus.EndInferred && c.Bad == 0 && c.DocRows == 6000 && done.Strategy.Contains("then by hand"), $"3.5.3 R07: a stopped capture carries on by hand to the end, exact ({Show(auto)} then {Show(done)}, {c.Bad} bad, {c.DocRows} rows)");
        }
        var idle = new Page { DocHeight = 6000 };
        var s3 = new ScrollSession(idle, new AlwaysThere(), Options(idle));
        var ir = s3.ContinueManuallyAsync().GetAwaiter().GetResult(); s3.Picture()?.Dispose();
        check(ir.Status == ScrollStatus.EndInferred && ir.Reason.Contains("Nothing was scrolled"), $"3.5.3 R07: scrolling by hand ends by itself when nothing happens ({Show(ir)})");
    }

    private static void Prompt(Action<bool, string> check)
    {
        var lost = new ScrollResult { Status = ScrollStatus.TargetLost, Reason = "The window was closed.", ContinueBlocked = "The window is no longer there as it was.", Joins = 3, CapturedExtent = 900 };
        var window = new ScrollIncompleteWindow(lost);
        var resume = (System.Windows.Controls.Button)Find(window, "ContinueManually")!;
        var keep = (System.Windows.Controls.Button)Find(window, "Keep")!;
        check(!resume.IsEnabled && keep.IsDefault && keep.IsCancel && Find(window, "ContinueBlocked") != null, "3.5.3 R08: Continue Manually is greyed out with the reason when the window is gone; Keep is the default and Esc");
        window.Close();
        var cancelled = new ScrollResult { Status = ScrollStatus.Cancelled, Reason = "You stopped the capture.", Joins = 5, CapturedExtent = 2000 };
        var w2 = new ScrollIncompleteWindow(cancelled);
        check(((System.Windows.Controls.Button)Find(w2, "ContinueManually")!).IsEnabled && Find(w2, "Discard") != null, "3.5.3 R08: after Esc the prompt offers Keep, Continue Manually and Discard");
        w2.Close();
        ScrollIncompleteWindow.Answer = _ => IncompleteChoice.Discard;
        try { check(ScrollIncompleteWindow.Ask(cancelled) == IncompleteChoice.Discard && ScrollIncompleteWindow.LastText!.Contains("Stopped"), "3.5.3: the prompt states the status and reason"); }
        finally { ScrollIncompleteWindow.Answer = null; }
    }
    private static System.Windows.FrameworkElement? Find(System.Windows.DependencyObject root, string name)
    {
        if (root is System.Windows.FrameworkElement fe && fe.Name == name) return fe;
        foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(root).OfType<System.Windows.DependencyObject>())
            if (Find(child, name) is { } found) return found;
        return null;
    }

    // In its own method so that nothing of the captures is still referenced when memory is measured.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (long Peak, int Height) FiveCaptures()
    {
        long peak = 0; int height = 0;
        for (var run = 0; run < 5; run++)
        {
            var page = new Page { DocHeight = 12_000 };
            var (r, bmp, _) = Auto(page, Options(page), null, DriverKind.Uia);
            peak = Math.Max(peak, r.PeakWorkingBytes); height = bmp!.Height; bmp.Dispose();
        }
        return (peak, height);
    }

    private static void Resources(Action<bool, string> check)
    {
        var temp = Path.GetTempPath();
        static int Ours(string dir) => Directory.EnumerateFiles(dir).Count(f => Path.GetFileName(f).Contains("TinyRedaction", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(f).Contains("scroll", StringComparison.OrdinalIgnoreCase));
        var before = Ours(temp);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var handles = Process.GetCurrentProcess().HandleCount; var memory = GC.GetTotalMemory(true);
        var (peak, height) = FiveCaptures();
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var handlesAfter = Process.GetCurrentProcess().HandleCount; var memoryAfter = GC.GetTotalMemory(true);
        var joined = (long)height * Page.W * 4;
        check(peak <= joined + (long)Page.W * 4 * Page.H, $"3.5.3 R09: the joined rows are held once ({peak / 1024} KiB held at the peak for a {joined / 1024} KiB picture)");
        check(handlesAfter - handles < 50 && memoryAfter - memory < 8L << 20, $"3.5.3 R09/P09: five captures in a row leave no handles or memory behind (handles {handles} → {handlesAfter}, managed {memory / 1024} → {memoryAfter / 1024} KiB)");
        check(Ours(temp) == before, "3.5.3 R09: a scrolling capture writes no files");
    }
}
