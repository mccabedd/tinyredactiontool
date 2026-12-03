// Post-3.6.3 supplementary validation (development only, never in the shipped program): resource lifetime by capture mode.
// `--v364-capture-modes <mode,...> [--cycles N]`
// Each mode runs TRT's own CaptureController.CaptureAsync (or, for scrolling, the joined picture from a ScrollSession over a
// made page, then DeliverAsync), in a fresh controller, and samples the process after every cycle WITHOUT forced garbage
// collection. After the cycles: a settled sample, a separately labelled forced-GC diagnostic, and a sample after the
// controller is disposed (shutdown). The selection screen is answered by the probe (a timer finds the CaptureOverlay and
// sets the selection the user would make, or cancels it).
//   fullscreen-clipboard  Full Screen, output Clipboard
//   fullscreen-editor     Full Screen, output Editor, then the tab is closed
//   rectangle             Rectangular Region (640x400 selection), output Editor, tab closed
//   freehand              Freehand (a polygon outline), output Clipboard
//   object                Object/Window selection (a 500x300 area), output Clipboard
//   cancel                Rectangular Region, selection screen cancelled (Esc)
//   failed                Scrolling capture with a 10x10 selection: refused ("too small") and reported
//   scrolling             a 6000-pixel page joined by ScrollSession (fake page and driver), DeliverAsync to the editor, tab closed;
//                         plus a second session that is cancelled and its picture disposed, as the product does
//   editor-copy           one picture open in the editor with a redaction; Copy (CopyPictureAsync) every cycle
// Screen pictures stay in memory and in the probe's own temporary folder, which is deleted at the end; none are saved.
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TinyRedaction.Core;
using TinyRedaction.Desktop;
using TinyRedaction.Desktop.Scrolling;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

internal static class V364CaptureModes
{
    [DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr process, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snap, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snap, ref ProcessEntry entry);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId; public IntPtr DefaultHeap; public uint ModuleId, Threads, ParentProcessId; public int PriClassBase; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }
    private static int Children()
    {
        var self = (uint)Environment.ProcessId; var n = 0;
        var snap = CreateToolhelp32Snapshot(2, 0); if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return -1;
        try
        {
            var e = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e)) if (e.ParentProcessId == self) n++;
        }
        finally { CloseHandle(snap); }
        return n;
    }

    private const string Header = "label,mode,cycle,private_bytes,working_set,handles,gdi_objects,user_objects,threads,children,managed_bytes,tabs,temp_files,errors";
    private sealed record Row(string Label, int Cycle, long Private, long WorkingSet, int Handles, uint Gdi, uint User, int Threads, int Children, long Managed, int Tabs, int Temp, int Errors);

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
    private static void Settle() { for (var i = 0; i < 5; i++) Pump(); }
    private static void Idle(int ms)
    {
        var frame = new DispatcherFrame(); var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; }; timer.Start(); Dispatcher.PushFrame(frame);
    }
    private static T Wait<T>(Func<Task<T>> operation, int minutes = 2)
    {
        Task<T>? task = null; var frame = new DispatcherFrame(); var deadline = DateTime.UtcNow.AddMinutes(minutes);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) => { Program.Progress("v364 capture modes step"); if (task?.IsCompleted == true || DateTime.UtcNow >= deadline) frame.Continue = false; };
        Dispatcher.CurrentDispatcher.BeginInvoke(() => { task = operation(); }); timer.Start(); Dispatcher.PushFrame(frame); timer.Stop();
        if (task?.IsCompleted != true) throw new TimeoutException("Capture mode step timed out.");
        return task.GetAwaiter().GetResult();
    }
    private static void Wait(Func<Task> operation) => Wait(async () => { await operation(); return true; });

    // Answers the selection screen as the user would: a selection (rectangle, outline) and OK, or Cancel.
    private sealed class OverlayAnswer : IDisposable
    {
        private readonly Forms.Timer timer = new() { Interval = 30 };
        public int Answered;
        public OverlayAnswer(Action<CaptureOverlay> answer)
        {
            timer.Tick += (_, _) =>
            {
                foreach (var overlay in Forms.Application.OpenForms.OfType<CaptureOverlay>().ToList())
                    if (overlay.Visible && overlay.DialogResult == Forms.DialogResult.None) { answer(overlay); Answered++; }
            };
            timer.Start();
        }
        public void Dispose() { timer.Stop(); timer.Dispose(); }
    }
    private static void Select(CaptureOverlay overlay, Drawing.Rectangle area)
    {
        typeof(CaptureOverlay).GetProperty(nameof(CaptureOverlay.SelectedRegion))!.GetSetMethod(true)!.Invoke(overlay, [area]);
        typeof(CaptureOverlay).GetProperty(nameof(CaptureOverlay.ClickedPoint))!.GetSetMethod(true)!.Invoke(overlay, [new Drawing.Point(area.X + area.Width / 2, area.Y + area.Height / 2)]);
        overlay.DialogResult = Forms.DialogResult.OK;
    }
    private static void Outline(CaptureOverlay overlay, int shift)
    {
        var outline = (List<Drawing.Point>)typeof(CaptureOverlay).GetField("outline", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(overlay)!;
        var screen = ScreenCapture.VirtualScreen; var cx = 400 + shift - screen.X; var cy = 300 - screen.Y; // Client pixels.
        for (var a = 0; a < 360; a += 6) outline.Add(new(cx + (int)(250 * Math.Cos(a * Math.PI / 180)), cy + (int)(160 * Math.Sin(a * Math.PI / 180))));
        overlay.DialogResult = Forms.DialogResult.OK;
    }

    private static Row Measure(string label, int cycle, int tabs, int temp, int errors, bool forceGc)
    {
        if (forceGc) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
        using var p = Process.GetCurrentProcess(); p.Refresh();
        return new Row(label, cycle, p.PrivateMemorySize64, p.WorkingSet64, p.HandleCount, GetGuiResources(p.Handle, 0), GetGuiResources(p.Handle, 1), p.Threads.Count, Children(), GC.GetTotalMemory(false), tabs, temp, errors);
    }

    private static List<Row> RunMode(string mode, int cycles, string temp, Action<string> say)
    {
        if (Directory.Exists(temp)) Directory.Delete(temp, true); Directory.CreateDirectory(temp);
        var rows = new List<Row>(); var errors = 0; var answered = 0; var lastError = "";
        int TempFiles() => Directory.Exists(temp) ? Directory.GetFiles(temp, "*", SearchOption.AllDirectories).Length : 0;
        var controller = new CaptureController(new ManagedPolicy(), false, temp);
        try
        {
            controller.EditorFactory = () => new MainWindow(controller.Policy) { WindowState = WindowState.Normal, Width = 1240, Height = 800, Left = -20000, Top = 0, ShowInTaskbar = false, ShowActivated = false, ConfirmKeepQuestion = (_, _, _) => true };
            controller.Ask = (_, _, _) => true;
            controller.ErrorShown = (_, text) => { errors++; lastError = text; };
            ThemedMessage.Answer = (text, caption, buttons) => { if (buttons == MessageBoxButton.OK) { errors++; lastError = caption + ": " + text; } return buttons == MessageBoxButton.OK ? MessageBoxResult.OK : MessageBoxResult.No; };
            controller.Start();
            controller.Settings.CaptureDelaySeconds = 0;
            controller.Settings.FullScreenAllMonitors = false;
            controller.Settings.Output = mode is "fullscreen-clipboard" or "freehand" or "object" or "cancel" or "failed" ? CaptureOutput.Clipboard : CaptureOutput.Editor;
            if (controller.Bar is { } bar) { bar.Left = -20000; bar.UpdateLayout(); }
            Settle();
            MainWindow? copyTab = null; BitmapSource? copySource = null;
            if (mode is "editor-copy" or "copy-image" or "render-copy" or "snapshot")
            {
                var png = Path.Combine(temp, "copy-source.png");
                CaptureController.WritePng(V363CaptureLifetime.SyntheticPicture(1600, 1000, 7), png);
                Wait(() => controller.OpenPathInEditorAsync(png)); Settle();
                copyTab = controller.Tabs.Single();
                var box = new Region { Shape = RegionShape.Rectangle, Effect = RedactionEffect.Opaque, Color = "#000000", Start = 0, End = 0 };
                box.PutManual(0, new(200, 150, 600, 300)); copyTab.Preview.Project.Regions.Add(box);
                copyTab.Preview.Project.Annotations.Add(new Annotation { Kind = AnnotationKind.Rectangle, Box = new(900, 500, 300, 200), Color = "#FF0000", Width = 4, Order = 1 });
                Settle();
            }
            rows.Add(Measure("start", 0, controller.Tabs.Count, TempFiles(), errors, false));
            for (var cycle = 1; cycle <= cycles; cycle++)
            {
                var shift = cycle % 40 * 3;
                switch (mode)
                {
                    case "fullscreen-clipboard":
                    case "fullscreen-editor":
                        Wait(() => controller.CaptureAsync(CaptureMode.FullScreen)); break;
                    case "rectangle":
                    case "cancel":
                    case "object":
                    case "freehand":
                    case "failed":
                        using (var answer = new OverlayAnswer(o =>
                        {
                            if (mode == "cancel") o.DialogResult = Forms.DialogResult.Cancel;
                            else if (mode == "freehand") Outline(o, shift);
                            else if (mode == "object") Select(o, new(150 + shift, 120, 500, 300));
                            else if (mode == "failed") Select(o, new(100 + shift, 100, 10, 10));
                            else Select(o, new(100 + shift, 80, 640, 400));
                        }))
                        {
                            Wait(() => controller.CaptureAsync(mode switch { "freehand" => CaptureMode.Freehand, "object" => CaptureMode.Object, "failed" => CaptureMode.Scrolling, _ => CaptureMode.Rectangle }));
                            answered += answer.Answered;
                        }
                        break;
                    case "scrolling":
                        {
                            var page = new Release353Checks.Page { DocHeight = 6000 + shift };
                            var options = new ScrollOptions { Clock = page.Clock, StopRequested = () => false, ModifierHeld = () => false, DetectPane = false, ManualIdleMilliseconds = 20_000 };
                            var session = new ScrollSession(page, new AlwaysThere(), options);
                            var result = session.RunAutoAsync([() => new Release353Checks.Driver(page, Release353Checks.DriverKind.Uia)]).GetAwaiter().GetResult();
                            BitmapSource image;
                            using (var picture = session.Picture() ?? throw new InvalidOperationException("No joined picture: " + result.Status)) image = ScreenCapture.ToBitmapSource(picture);
                            if (cycle == 1) say($"scrolling: {result.Status}, joins {result.Joins}, picture {image.PixelWidth}x{image.PixelHeight}");
                            Wait(() => controller.DeliverAsync(image));
                            // A second capture stopped part-way: the product disposes the partial picture (Discard / Esc).
                            var stopAfter = 0; var page2 = new Release353Checks.Page { DocHeight = 6000 };
                            var stopped = new ScrollSession(page2, new AlwaysThere(), new ScrollOptions { Clock = page2.Clock, StopRequested = () => ++stopAfter > 6, ModifierHeld = () => false, DetectPane = false, ManualIdleMilliseconds = 20_000 });
                            stopped.RunAutoAsync([() => new Release353Checks.Driver(page2, Release353Checks.DriverKind.Uia)]).GetAwaiter().GetResult();
                            stopped.Picture()?.Dispose();
                            break;
                        }
                    case "editor-copy":
                        if (!Wait(() => copyTab!.CopyPictureAsync())) { errors++; lastError = "copy failed: " + copyTab!.Status.Text; }
                        break;
                    // Parts of editor Copy on their own, to find what keeps kernel handles.
                    case "copy-image":
                        if (!CaptureController.CopyImage(copySource ??= V363CaptureLifetime.SyntheticPicture(1600, 1000, 7))) { errors++; lastError = "clipboard busy"; }
                        break;
                    case "render-copy":
                        {
                            var frame = copyTab!.Preview.Image!; var snap = ProjectStore.Deserialize(ProjectStore.Serialize(copyTab.Preview.Project));
                            Task.Run(() => MainWindow.RenderForCopy(frame, snap, 0, null, CancellationToken.None)).GetAwaiter().GetResult();
                            break;
                        }
                    case "sta-render":
                    case "sta-render-shutdown":
                        {
                            var thread = new Thread(() =>
                            {
                                var visual = new System.Windows.Media.DrawingVisual();
                                using (var dc = visual.RenderOpen()) dc.DrawRectangle(System.Windows.Media.Brushes.Red, null, new Rect(0, 0, 300, 200));
                                var rtb = new RenderTargetBitmap(300, 200, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); rtb.Render(visual);
                                if (mode == "sta-render-shutdown") Dispatcher.CurrentDispatcher.InvokeShutdown();
                            });
                            thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
                            break;
                        }
                    case "snapshot":
                        ProjectStore.Deserialize(ProjectStore.Serialize(copyTab!.Preview.Project)); break;
                    default: throw new ArgumentException("Unknown mode " + mode);
                }
                Settle();
                if (copyTab == null) foreach (var t in controller.Tabs.ToList()) controller.CloseTab(t);
                Settle();
                rows.Add(Measure("cycle", cycle, controller.Tabs.Count, TempFiles(), errors, false));
                if (cycle % 10 == 0) say($"{mode} cycle {cycle}: gdi {rows[^1].Gdi}, user {rows[^1].User}, private {rows[^1].Private / 1048576} MB, threads {rows[^1].Threads}, errors {errors}");
            }
            if (copyTab != null) { controller.CloseTab(copyTab); Settle(); }
            Idle(5000); Settle();
            rows.Add(Measure("settled", cycles, controller.Tabs.Count, TempFiles(), errors, false));
            if (TempFiles() > 0) say($"{mode}: files left in the temporary folder: " + string.Join(", ", Directory.GetFiles(temp, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(temp, f))));
            rows.Add(Measure("forced-gc", cycles, controller.Tabs.Count, TempFiles(), errors, true));
        }
        finally
        {
            controller.EndSession(); controller.Dispose(); Settle(); Idle(2000); Settle(); // Shutdown as at sign-out: wipe the captures, then dispose.
        }
        rows.Add(Measure("disposed", cycles, 0, TempFiles(), errors, false));
        var folders = Directory.Exists(temp) ? Directory.GetDirectories(temp).Length : 0;
        if (folders > 0 || TempFiles() > 0) say($"{mode}: after shutdown {folders} folders and {TempFiles()} files remain in the temporary folder");
        say($"{mode}: selection screens answered {answered}, errors {errors}{(lastError == "" ? "" : " (last: " + lastError + ")")}");
        return rows;
    }

    public static int Run(string output, string[] modes, int cycles)
    {
        Directory.CreateDirectory(output);
        var c = CultureInfo.InvariantCulture;
        using var log = new StreamWriter(Path.Combine(output, "capture-modes.log"), false, Encoding.UTF8) { AutoFlush = true };
        void Say(string s) { var line = $"{DateTime.UtcNow:O} {s}"; Console.WriteLine(line); log.WriteLine(line); Program.Progress(s); }
        AppSettings.Path = Path.Combine(output, "probe-settings.json"); if (File.Exists(AppSettings.Path)) File.Delete(AppSettings.Path);
        string? clipboard = null; try { if (Clipboard.ContainsText()) clipboard = Clipboard.GetText(); } catch (COMException) { }
        using var csv = new StreamWriter(Path.Combine(output, "capture-modes.csv"), false, Encoding.UTF8) { AutoFlush = true };
        csv.WriteLine(Header);
        var failures = 0;
        try
        {
            Say($"capture modes probe: {string.Join(",", modes)}, cycles {cycles}, screen {ScreenCapture.VirtualScreen}, monitors {Forms.Screen.AllScreens.Length}, user {Environment.UserName}");
            foreach (var mode in modes)
            {
                var temp = Path.Combine(output, "probe-temp-" + mode);
                List<Row> rows;
                try { rows = RunMode(mode, cycles, temp, Say); }
                catch (Exception ex) { failures++; Say($"RESULT {mode}: FAILED {ex.GetType().Name}: {ex.Message}"); continue; }
                finally { try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
                foreach (var r in rows)
                    csv.WriteLine(string.Join(",", r.Label, mode, r.Cycle, r.Private.ToString(c), r.WorkingSet.ToString(c), r.Handles.ToString(c), r.Gdi.ToString(c), r.User.ToString(c), r.Threads, r.Children, r.Managed.ToString(c), r.Tabs, r.Temp, r.Errors));
                var cyc = rows.Where(r => r.Label == "cycle").ToList(); var a = cyc[cyc.Count / 2]; var b = cyc[^1]; var n = Math.Max(1, b.Cycle - a.Cycle);
                var start = rows[0]; var settled = rows.Single(r => r.Label == "settled"); var forced = rows.Single(r => r.Label == "forced-gc"); var disposed = rows[^1];
                Say($"RESULT {mode}: second-half per cycle gdi {((double)b.Gdi - a.Gdi) / n:F2}, user {((double)b.User - a.User) / n:F2}, handles {((double)b.Handles - a.Handles) / n:F2}, private {(b.Private - a.Private) / 1048576.0 / n:F2} MB; " +
                    $"gdi start/settled/forced/disposed {start.Gdi}/{settled.Gdi}/{forced.Gdi}/{disposed.Gdi}; user {start.User}/{settled.User}/{forced.User}/{disposed.User}; " +
                    $"private MB {start.Private / 1048576}/{settled.Private / 1048576}/{forced.Private / 1048576}/{disposed.Private / 1048576}; threads {start.Threads}/{settled.Threads}/{disposed.Threads}; " +
                    $"children max {rows.Max(r => r.Children)}; tabs settled {settled.Tabs}; temp files settled {settled.Temp} disposed {disposed.Temp}; errors {settled.Errors}");
            }
        }
        finally
        {
            try { if (clipboard != null) Clipboard.SetText(clipboard); } catch (COMException) { }
        }
        return failures == 0 ? 0 : 1;
    }
}
