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
