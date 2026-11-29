using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using TinyRedaction.Desktop;
using TinyRedaction.Desktop.Scrolling;
using Drawing = System.Drawing;

// 3.5.3: `--scroll-live` runs the new scrolling capture on the real screen, against a real window (on its own UI
// thread, so UI Automation can talk to it): a header, a pane of 400 numbered lines and a footer. Each line carries its
// number as a bar code, so the joined picture can be read back: every line once, in order, evenly spaced, and the
// header and footer once each. Needs an unlocked desktop; it moves the pointer for the wheel run.
internal static class Release353Live
{
    private const int Lines = 400, LineDip = 26, Bits = 12, BitDip = 10, BarX = 20, MarkerX = 4, MarkerW = 8;

    public static void Run(string output, Action<bool, string> check)
    {
        var context = SynchronizationContext.Current; SynchronizationContext.SetSynchronizationContext(null);
        Window? window = null; ScrollViewer? viewer = null; using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            window = Build(out viewer);
            window.ContentRendered += (_, _) => ready.Set();
            window.Show(); window.Activate();
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.IsBackground = true; thread.Start();
        try
        {
            if (!ready.Wait(15_000)) { check(false, "3.5.3 live: the test window did not appear"); return; }
            Thread.Sleep(600);
            var (area, at, scale) = window!.Dispatcher.Invoke(() =>
            {
                var tl = window.PointToScreen(new Point(0, 0)); var br = window.PointToScreen(new Point(window.ActualWidth, window.ActualHeight));
                var c = viewer!.PointToScreen(new Point(viewer.ActualWidth / 2 - 20, viewer.ActualHeight / 2));
                var m = PresentationSource.FromVisual(window)!.CompositionTarget!.TransformToDevice.M11;
                return (new Drawing.Rectangle((int)Math.Round(tl.X), (int)Math.Round(tl.Y), (int)Math.Round(br.X - tl.X), (int)Math.Round(br.Y - tl.Y)), new Drawing.Point((int)c.X, (int)c.Y), m);
            });
            Console.WriteLine($"3.5.3 live: window {area}, scroll point {at}, scale {scale:0.##}, {Environment.OSVersion.VersionString}");

            void Top() { window.Dispatcher.Invoke(() => viewer!.ScrollToTop()); Thread.Sleep(400); }
            ScrollResult Capture(string name, IEnumerable<Func<IScrollDriver?>> drivers, out Drawing.Bitmap? bitmap)
            {
                Top();
                var watch = Stopwatch.StartNew();
                var session = new ScrollSession(new ScreenFrameSource(area), WindowTarget3.At(at), new ScrollOptions
                {
                    StopRequested = ScrollingCapture.EscapePressed, ScrollPoint = new(at.X - area.X, at.Y - area.Y), MaxMilliseconds = 75_000,
                });
                var result = session.RunAutoAsync(drivers).GetAwaiter().GetResult();
                bitmap = session.Picture();
                Console.WriteLine($"3.5.3 live {name}: {result.Status} ({result.Reason}) by {result.Strategy}, {result.Joins} joins, {bitmap?.Width}×{bitmap?.Height}, {watch.ElapsedMilliseconds} ms, confidence {result.Confidence:0.000}, peak {result.PeakWorkingBytes / 1024} KiB");
                foreach (var line in result.Evidence.TakeLast(3)) Console.WriteLine($"    {line}");
                return result;
            }

            var uia = Capture("UI Automation", ScrollDrivers.For(at), out var ub);
            using (ub)
            {
                var read = Read(ub, scale); Save(ub, output, "scroll-live-uia.png");
                check(uia.Status == ScrollStatus.Completed && uia.Strategy == "UI Automation", $"3.5.3 R06 live: a real WPF pane scrolled by UI Automation ends verified ({uia.Status}, {uia.Strategy})");
                check(read.Exact, $"3.5.3 R06 live: UI Automation picture holds lines 0–{Lines - 1} once each, evenly spaced, header and footer once ({read.Summary})");
            }
            // Probe: does an injected wheel turn reach the pane at all, with the pointer resting on it?
            Top();
            double Offset() => window.Dispatcher.Invoke(() => viewer!.VerticalOffset);
            var hwnd = window.Dispatcher.Invoke(() => new System.Windows.Interop.WindowInteropHelper(window).Handle);
            var under = ScrollDrivers.GetAncestor(ScrollDrivers.WindowFromPoint(at), 2);
            var o0 = Offset(); using (new ScreenCapture.DpiScope()) ScrollingCapture.SetCursorPos(at.X, at.Y); Thread.Sleep(200);
            var pos = ScreenCapture.CursorPosition; ScrollingCapture.Wheel(-120); Thread.Sleep(500); var o1 = Offset();
            Console.WriteLine($"3.5.3 live wheel probe: window under the point is ours {under == hwnd}, pointer at {pos}, offset {o0} → {o1}, foreground ours {ScrollDrivers.GetForegroundWindow() == hwnd}");
            var wheel = Capture("wheel", [() => new WheelDriver(at)], out var wb);
            using (wb)
            {
                var read = Read(wb, scale); Save(wb, output, "scroll-live-wheel.png");
                check(wheel.Status == ScrollStatus.EndInferred, $"3.5.3 R06 live: with the real mouse wheel the end is inferred ({wheel.Status}: {wheel.Reason})");
                check(read.Exact, $"3.5.3 R06 live: wheel picture holds every line once, evenly spaced ({read.Summary})");
            }
            ProductPath(window, viewer!, area, at, scale, output, check);
            // The 3.2 capture on the same window, for comparison only (decision 04.1).
            Top();
            var old = Stopwatch.StartNew();
            using (var baseline = ScrollingCapture.RunAsync(area, ScrollingCapture.EscapePressed, scrollAt: at).GetAwaiter().GetResult())
            {
                var read = Read(baseline, scale); Save(baseline, output, "scroll-live-baseline.png");
                Console.WriteLine($"3.5.3 live comparison: the 3.2 capture took {old.ElapsedMilliseconds} ms, {baseline.Width}×{baseline.Height}: {read.Summary}");
            }
        }
        finally
        {
            try { window?.Dispatcher.Invoke(() => window.Close()); } catch (Exception) { }
            window?.Dispatcher.InvokeShutdown();
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }

    // The product's own path, from a WPF UI thread with its dispatcher context, as TRT runs it. The first 3.5.3 candidate
    // froze here (owner's report: the notice showed, nothing scrolled, Esc did nothing, only Task Manager ended TRT): the
    // checks above drove the engine from a plain thread, where the UI-thread deadlock could not happen.
    private static void ProductPath(Window window, ScrollViewer viewer, Drawing.Rectangle area, Drawing.Point at, double scale, string output, Action<bool, string> check)
    {
        void Top() { window.Dispatcher.Invoke(() => viewer.ScrollToTop()); Thread.Sleep(400); }
        Dispatcher? trt = null; using var up = new ManualResetEventSlim();
        var ui = new Thread(() =>
        {
            trt = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(trt));
            up.Set(); Dispatcher.Run();
        });
        ui.SetApartmentState(ApartmentState.STA); ui.IsBackground = true; ui.Start(); up.Wait();
        var stuck = false;
        try
        {
            Top();
            var attach = trt!.InvokeAsync(() => { using var d = UiaDriver.TryAttach(at); return d != null; }).Task;
            stuck = !attach.Wait(10_000);
            check(!stuck && attach.Result, $"3.5.3 live: UI Automation attaches from TRT's UI thread without freezing it ({(stuck ? "the UI thread froze" : attach.Result ? "attached" : "no scroll pattern")})");
            if (stuck) return; // The UI thread is gone for good; leave it alone.

            // Runs the product's capture from the UI thread; meanwhile the UI thread must keep answering.
            (ScrollResult? Result, ScrollSession? Session, long Ms, long WorstUiMs) Run(int escAfterMs)
            {
                Top();
                ScrollSession? session = null; var watch = Stopwatch.StartNew();
                var run = trt.InvokeAsync(() => { session = CaptureController.NewScrollSession(area, at, false, _ => { }); return CaptureController.RunScrollingAsync(session, at); }).Task.Unwrap();
                long worst = 0; var pressed = false;
                while (!run.Wait(100) && watch.ElapsedMilliseconds < 90_000)
                {
                    var ping = Stopwatch.StartNew();
                    if (!trt.InvokeAsync(() => { }).Task.Wait(5_000)) { stuck = true; return (null, session, watch.ElapsedMilliseconds, ping.ElapsedMilliseconds); }
                    worst = Math.Max(worst, ping.ElapsedMilliseconds);
                    if (escAfterMs > 0 && !pressed && watch.ElapsedMilliseconds > escAfterMs)
                    {
                        pressed = true; watch.Restart(); // From here: how long Esc takes to stop it.
                        keybd_event(0x1B, 0, 0, UIntPtr.Zero); Thread.Sleep(400); keybd_event(0x1B, 0, 2, UIntPtr.Zero);
                    }
                }
                return (run.IsCompleted ? run.Result : null, session, watch.ElapsedMilliseconds, worst);
            }

            var full = Run(0);
            using (var picture = full.Session?.Picture())
            {
                var read = Read(picture, scale); Save(picture, output, "scroll-live-product.png");
                Console.WriteLine($"3.5.3 live product path: {full.Result?.Status} by {full.Result?.Strategy}, {full.Result?.Joins} joins, {full.Ms} ms, slowest UI answer {full.WorstUiMs} ms; {read.Summary}");
                check(full.Result?.Status == ScrollStatus.Completed && read.Exact, $"3.5.3 live: started from TRT's UI thread, the capture scrolls and ends verified with every line once ({full.Result?.Status}; {read.Summary})");
                check(!stuck && full.WorstUiMs < 1000, $"3.5.3 live: TRT's UI thread keeps answering during the capture (slowest {full.WorstUiMs} ms)");
            }
            if (stuck) return;
            var esc = Run(2500);
            esc.Session?.Picture()?.Dispose();
            Console.WriteLine($"3.5.3 live product path, Esc: {esc.Result?.Status} ({esc.Result?.Reason}), {esc.Result?.Joins} joins, stopped {esc.Ms} ms after Esc went down");
            check(esc.Result?.Status == ScrollStatus.Cancelled && esc.Ms < 3000, $"3.5.3 live: a real Esc stops a capture started from TRT's UI thread ({esc.Result?.Status}, {esc.Ms} ms after Esc)");
        }
        finally { if (!stuck) trt?.InvokeShutdown(); }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);

    internal static void Probe(string output, Drawing.Rectangle area, Drawing.Point at)
    {
        ScrollingCapture.PaneTrace = line => Console.WriteLine("  pane: " + line);
        try
        {
            if (Environment.GetEnvironmentVariable("TRT_PROBE_STEP") == "1")
            {
                var source = new ScreenFrameSource(area); var f0 = source.Grab();
                using (var wheel = new WheelDriver(at)) { wheel.StepAsync(120).GetAwaiter().GetResult(); Thread.Sleep(700); }
                var f1 = source.Grab();
                using var b0 = f0.ToBitmap(); using var b1 = f1.ToBitmap(); Save(b0, output, "probe-f0.png"); Save(b1, output, "probe-f1.png");
                var point = new Drawing.Point(at.X - area.X, at.Y - area.Y);
                var part = ScrollingCapture.PartToKeep(b0, b1, point, false);
                Console.WriteLine($"probe step: part to keep {part}");
                foreach (var (name, c0, c1) in new[] { ("whole", f0, f1), ("part", part is { } p ? f0.Crop(p) : f0, part is { } q ? f1.Crop(q) : f1) })
                {
                    var a0 = new AlignFrame(c0, ScrollingCapture.ScrollbarMargin); var a1 = new AlignFrame(c1, ScrollingCapture.ScrollbarMargin);
                    var (h, f) = ScrollAligner.StickyMargins([a0, a1]);
                    Console.WriteLine($"probe step {name} {c0.Width}x{c0.Height}: header {h} footer {f}: {ScrollAligner.Align(a0, a1, h, f)}");
                    if (name == "whole")
                    {
                        const int B = AlignFrame.Bands; var s = 114;
                        for (var y = h; y < c1.Height - f - s; y += 3)
                        {
                            var sb = new System.Text.StringBuilder();
                            for (var k = 0; k < B; k++)
                            {
                                int i = y * B + k, j = (y + s) * B + k;
                                char ch;
                                if (a1.CellHash[i] == a0.CellHash[i] && a1.CellDetail[i]) ch = 's';
                                else if (a0.CellHash[j] == a1.CellHash[j] && a0.CellDetail[j]) ch = 'p';
                                else if (!a1.CellDetail[i] && !a0.CellDetail[j]) ch = Math.Abs(a1.CellMean[i] - a0.CellMean[j]) > 16 ? 'B' : '.';
                                else ch = a1.CellHash[i] == a0.CellHash[j] ? '=' : 'x';
                                sb.Append(ch);
                            }
                            Console.WriteLine($"  y{y,4} {sb}");
                        }
                    }
                }
                return;
            }
            var session = CaptureController.NewScrollSession(area, at, false, text => Console.WriteLine("  notice: " + text));
            var watch = Stopwatch.StartNew();
            var result = (Environment.GetEnvironmentVariable("TRT_PROBE_WHEEL") == "1"
                ? Task.Run(() => session.RunAutoAsync([() => new WheelDriver(at)]))
                : CaptureController.RunScrollingAsync(session, at)).GetAwaiter().GetResult();
            using var picture = session.Picture();
            Console.WriteLine($"probe: {result.Status} ({result.Reason}) by {result.Strategy}, {result.Joins} joins, {picture?.Width}x{picture?.Height}, {watch.ElapsedMilliseconds} ms");
            foreach (var line in (result.Evidence.Count > 24 ? result.Evidence.Take(8).Concat(result.Evidence.TakeLast(16)) : result.Evidence)) Console.WriteLine("    " + line);
            Save(picture, output, "scroll-probe.png");
        }
        finally { ScrollingCapture.PaneTrace = null; }
    }

    private static void Save(Drawing.Bitmap? bitmap, string output, string name)
    {
        if (bitmap == null) return;
        Directory.CreateDirectory(output); bitmap.Save(System.IO.Path.Combine(output, name), Drawing.Imaging.ImageFormat.Png);
    }

    private static Window Build(out ScrollViewer viewer)
    {
        var lines = new StackPanel { Background = Brushes.White };
        var words = "alpha bravo charlie delta echo foxtrot golf hotel india juliet kilo lima mike november oscar papa quebec romeo".Split(' ');
        for (var n = 0; n < Lines; n++)
        {
            var canvas = new Canvas { Height = LineDip };
            Place(canvas, new Rectangle { Width = MarkerW, Height = 14, Fill = new SolidColorBrush(Color.FromRgb(255, 0, 0)) }, MarkerX, 6);
            for (var i = 0; i < Bits; i++)
            {
                var on = ((n >> (Bits - 1 - i)) & 1) != 0;
                Place(canvas, new Rectangle { Width = BitDip, Height = 14, Fill = on ? Brushes.Black : new SolidColorBrush(Color.FromRgb(0xE0, 0xE0, 0xE0)) }, BarX + i * BitDip, 6);
            }
            var text = $"Line {n:0000}  " + string.Join(' ', Enumerable.Range(0, 3 + n % 5).Select(k => words[(n * 7 + k * 3) % words.Length]));
            Place(canvas, new TextBlock { Text = text, FontSize = 13, Foreground = Brushes.Black }, BarX + Bits * BitDip + 12, 4);
            lines.Children.Add(canvas);
        }
        viewer = new ScrollViewer { Content = lines, VerticalScrollBarVisibility = ScrollBarVisibility.Visible, CanContentScroll = false };
        var header = new Border { Height = 48, Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xF0, 0xE8)), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(0, 0, 0, 1) };
        var hc = new Canvas(); Place(hc, new Rectangle { Width = 10, Height = 20, Fill = new SolidColorBrush(Color.FromRgb(0, 0xC0, 0)) }, 4, 14);
        Place(hc, new TextBlock { Text = "TRT 3.5.3 live scroll fixture (header)", FontSize = 15, FontWeight = FontWeights.SemiBold }, 24, 13); header.Child = hc;
        var footer = new Border { Height = 30, Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0)), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(0, 1, 0, 0) };
        var fc = new Canvas(); Place(fc, new Rectangle { Width = 10, Height = 14, Fill = new SolidColorBrush(Color.FromRgb(0, 0, 0xFF)) }, 4, 8);
        Place(fc, new TextBlock { Text = "Footer: status bar", FontSize = 12 }, 24, 7); footer.Child = fc;
        var dock = new DockPanel();
        DockPanel.SetDock(header, Dock.Top); dock.Children.Add(header);
        DockPanel.SetDock(footer, Dock.Bottom); dock.Children.Add(footer);
        dock.Children.Add(viewer);
        return new Window
        {
            Title = "TRT scroll fixture", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true, ShowInTaskbar = false,
            Left = 120, Top = 90, Width = 520, Height = 620, Content = dock, UseLayoutRounding = true, SnapsToDevicePixels = true, Background = Brushes.White,
        };
    }
    private static void Place(Canvas canvas, UIElement child, double x, double y) { Canvas.SetLeft(child, x); Canvas.SetTop(child, y); canvas.Children.Add(child); }

    // Reads the bar codes back. Exact: lines 0..Lines-1 in order, each once, spaced LineDip apart (±1.5 pixels), and one
    // header marker and one footer marker.
    internal static (bool Exact, string Summary) Read(Drawing.Bitmap? bitmap, double scale)
    {
        if (bitmap == null) return (false, "no picture");
        var f = PixelFrame.From(bitmap); var band = (int)Math.Ceiling(40 * scale);
        int Px(int x, int y) => f.Px[y * f.Width + x] & 0xFFFFFF;
        static bool Is(int c, int r, int g, int b) => Math.Abs((c >> 16 & 255) - r) < 50 && Math.Abs((c >> 8 & 255) - g) < 50 && Math.Abs((c & 255) - b) < 50;
        List<(int Y, int X)> Runs(int r, int g, int b)
        {
            var runs = new List<(int, int)>(); int start = -1, sumX = 0;
            for (var y = 0; y <= f.Height; y++)
            {
                var x = -1;
                if (y < f.Height) for (var i = 0; i < Math.Min(band, f.Width); i++) if (Is(Px(i, y), r, g, b)) { x = i; break; }
                if (x >= 0) { if (start < 0) { start = y; sumX = x; } }
                else if (start >= 0) { runs.Add(((start + y - 1) / 2, sumX)); start = -1; }
            }
            return runs;
        }
        var numbers = new List<(int Y, int N)>(); var unreadable = 0;
        foreach (var (y, x0) in Runs(255, 0, 0))
        {
            var n = 0; var ok = true;
            for (var i = 0; i < Bits; i++)
            {
                var x = (int)Math.Round(x0 + (BarX - MarkerX + (i + 0.5) * BitDip) * scale);
                if (x >= f.Width) { ok = false; break; }
                var c = Px(x, y); var luma = ((c >> 16 & 255) * 3 + (c >> 8 & 255) * 6 + (c & 255)) / 10;
                if (luma < 90) n = n * 2 + 1; else if (luma > 170) n *= 2; else { ok = false; break; }
            }
            if (ok) numbers.Add((y, n)); else unreadable++;
        }
        var headers = Runs(0, 0xC0, 0).Count; var footers = Runs(0, 0, 255).Count;
        var expected = Enumerable.Range(0, Lines).ToList(); var got = numbers.Select(p => p.N).ToList();
        var duplicates = got.GroupBy(n => n).Count(g => g.Count() > 1); var missing = expected.Except(got).Count();
        var ordered = got.SequenceEqual(expected);
        var pitch = LineDip * scale; var spacingBad = 0;
        for (var i = 1; i < numbers.Count; i++) if (Math.Abs(numbers[i].Y - numbers[i - 1].Y - pitch * (numbers[i].N - numbers[i - 1].N)) > 1.5) spacingBad++;
        var exact = ordered && spacingBad == 0 && unreadable == 0 && headers == 1 && footers == 1;
        return (exact, $"{got.Count} lines read, {missing} missing, {duplicates} repeated, {unreadable} unreadable, {spacingBad} uneven gaps, in order {ordered}, header ×{headers}, footer ×{footers}");
    }
}
