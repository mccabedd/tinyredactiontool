// TRT 3.6.3 (development only, never in the shipped program): capture resource-lifetime probe (DEF-15).
// `--v363-capture-lifetime <mode> [--cycles N] [--width W --height H]`
// Modes isolate one part of the production capture path at a time, all with TRT's own code:
//   grab      ScreenCapture.Grab + ToBitmapSource only (the picture is dropped)
//   clipboard grab + CaptureController.CopyImage (what every screenshot does first)
//   editor    grab + WritePng + OpenPathInEditorAsync + close the tab (no clipboard)
//   deliver   grab + CaptureController.DeliverAsync (clipboard, capture file, editor tab) + close the tab
// Ordinary samples are taken WITHOUT forced garbage collection. After the cycles and a settle, one separately
// labelled diagnostic sample forces a full collection, to tell managed garbage from unmanaged retention.
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TinyRedaction.Core;
using TinyRedaction.Desktop;

internal static class V363CaptureLifetime
{
    [DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr process, uint flags);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);

    internal static bool SamePixels(BitmapSource a, BitmapSource b)
    {
        if (a.PixelWidth != b.PixelWidth || a.PixelHeight != b.PixelHeight) return false;
        byte[] Pixels(BitmapSource s)
        {
            var c = new FormatConvertedBitmap(s, System.Windows.Media.PixelFormats.Bgr32, null, 0);
            var p = new byte[s.PixelWidth * s.PixelHeight * 4]; c.CopyPixels(p, s.PixelWidth * 4, 0);
            for (var i = 3; i < p.Length; i += 4) p[i] = 0; return p;
        }
        return Pixels(a).AsSpan().SequenceEqual(Pixels(b));
    }

    // `--synthetic`: a made picture of the same size in place of the screen grab, for when the desktop is locked
    // (screen capture is refused then). Everything after the grab is the same production code.
    internal static bool Synthetic;
    internal static BitmapSource SyntheticPicture(int w, int h, int seed)
    {
        var pixels = new byte[checked(w * h * 4)]; var random = new Random(seed); random.NextBytes(pixels);
        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        var image = BitmapSource.Create(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, pixels, w * 4); image.Freeze(); return image;
    }

    private static string Difference(BitmapSource a, BitmapSource? b)
    {
        if (b == null) return "nothing pasted";
        int w = Math.Min(a.PixelWidth, b.PixelWidth), h = Math.Min(a.PixelHeight, b.PixelHeight);
        byte[] P(BitmapSource s) { var c = new FormatConvertedBitmap(s, System.Windows.Media.PixelFormats.Bgr32, null, 0); var p = new byte[s.PixelWidth * s.PixelHeight * 4]; c.CopyPixels(p, s.PixelWidth * 4, 0); return p; }
        var pa = P(a); var pb = P(b); int diff = 0, flipped = 0, maxDelta = 0; var first = "";
        for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) for (var k = 0; k < 3; k++)
        {
            var va = pa[(y * a.PixelWidth + x) * 4 + k]; var vb = pb[(y * b.PixelWidth + x) * 4 + k];
            if (va != vb) { diff++; maxDelta = Math.Max(maxDelta, Math.Abs(va - vb)); if (first == "") first = $"first at {x},{y} ch{k} {va}->{vb}"; }
            if (va != pb[((h - 1 - y) * b.PixelWidth + x) * 4 + k]) flipped++;
        }
        return $"channel differences {diff}, max delta {maxDelta}, {first}, differences if flipped {flipped}";
    }

    internal const string Header = "label,mode,cycle,private_bytes,working_set,handles,gdi_objects,user_objects,managed_bytes,tabs,temp_files";

    internal sealed record Row(string Label, int Cycle, long Private, long WorkingSet, int Handles, uint Gdi, uint User, long Managed, int Tabs, int TempFiles);

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
    internal static void Settle() { for (var i = 0; i < 5; i++) Pump(); }
    private static void Wait(Func<Task> operation, int minutes = 2)
    {
        Task? task = null; var frame = new DispatcherFrame(); var deadline = DateTime.UtcNow.AddMinutes(minutes);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) => { Program.Progress("v363 capture lifetime step"); if (task?.IsCompleted == true || DateTime.UtcNow >= deadline) frame.Continue = false; };
        Dispatcher.CurrentDispatcher.BeginInvoke(() => { task = operation(); }); timer.Start(); Dispatcher.PushFrame(frame); timer.Stop();
        if (task?.IsCompleted != true) throw new TimeoutException("Capture lifetime step timed out.");
        task.GetAwaiter().GetResult();
    }
    private static void Idle(int ms)
    {
        var frame = new DispatcherFrame(); var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; }; timer.Start(); Dispatcher.PushFrame(frame);
    }

    private static Row Measure(string label, int cycle, int tabs, int temp, bool forceGc)
    {
        if (forceGc) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
        using var p = Process.GetCurrentProcess(); p.Refresh();
        return new Row(label, cycle, p.PrivateMemorySize64, p.WorkingSet64, p.HandleCount, GetGuiResources(p.Handle, 0), GetGuiResources(p.Handle, 1), GC.GetTotalMemory(false), tabs, temp);
    }

    /// <summary>Runs one mode in a fresh controller and returns every sample (cycle rows, then "settled" and "forced-gc").</summary>
    internal static List<Row> RunMode(string mode, int cycles, System.Drawing.Rectangle area, string temp, Action<string>? say = null)
    {
        if (Directory.Exists(temp)) Directory.Delete(temp, true); Directory.CreateDirectory(temp);
        var rows = new List<Row>();
        using var controller = new CaptureController(new ManagedPolicy(), false, temp);
        controller.EditorFactory = () => new MainWindow(controller.Policy) { WindowState = WindowState.Normal, Width = 1240, Height = 800, Left = -20000, Top = 0, ShowInTaskbar = false, ConfirmKeepQuestion = (_, _, _) => true };
        controller.Ask = (_, _, _) => true;
        controller.ErrorShown = (_, text) => say?.Invoke("error shown: " + text);
        ThemedMessage.Answer = (text, caption, buttons) => buttons == MessageBoxButton.OK ? MessageBoxResult.OK : MessageBoxResult.No;
        int TempFiles() => Directory.Exists(temp) ? Directory.GetFiles(temp, "*", SearchOption.AllDirectories).Length : 0;
        controller.Start();
        controller.Settings.Output = CaptureOutput.Editor;
        if (controller.Bar is { } bar) { bar.Left = -20000; bar.UpdateLayout(); }
        Settle();
        rows.Add(Measure("start", 0, controller.Tabs.Count, TempFiles(), false));
        var pngFolder = Path.Combine(temp, "probe-png"); Directory.CreateDirectory(pngFolder);
        for (var cycle = 1; cycle <= cycles; cycle++)
        {
            BitmapSource image;
            if (Synthetic) image = SyntheticPicture(area.Width, area.Height, cycle);
            else using (var bitmap = ScreenCapture.Grab(area, false)) image = ScreenCapture.ToBitmapSource(bitmap);
            switch (mode)
            {
                case "grab": break;
                case "clipboard": CaptureController.CopyImage(image); break;
                case "roundtrip":
                case "roundtrip-old":
                    // The copy must still paste as the same picture, here and in other programs (Windows makes the GDI bitmap).
                    // roundtrip-old: the same with the pre-3.6.3 DataObject.SetImage copy, for comparison only.
                    if (mode == "roundtrip") CaptureController.CopyImage(image);
                    else { var o = new DataObject(); o.SetImage(image); Clipboard.SetDataObject(o, true); }
                    var back = Clipboard.GetImage();
                    for (var retry = 1; back == null && retry <= 5; retry++) { say?.Invoke($"{mode} {cycle}: nothing pasted, read again ({retry})"); Idle(100); back = Clipboard.GetImage(); }
                    var same = back != null && SamePixels(image, back);
                    say?.Invoke($"roundtrip {cycle}: contains image {Clipboard.ContainsImage()}, dib {IsClipboardFormatAvailable(8)}, bitmap {IsClipboardFormatAvailable(2)}, same pixels {same}");
                    if (!same)
                    {
                        say?.Invoke($"roundtrip detail: copied {image.PixelWidth}x{image.PixelHeight} {image.Format}, pasted {back?.PixelWidth}x{back?.PixelHeight} {back?.Format}; " + Difference(image, back));
                        // The same check through the old SetImage path, to tell a new difference from WPF's own paste.
                        var old = new DataObject(); old.SetImage(image); Clipboard.SetDataObject(old, true);
                        var oldBack = Clipboard.GetImage();
                        say?.Invoke($"roundtrip old SetImage: pasted {oldBack?.PixelWidth}x{oldBack?.PixelHeight} {oldBack?.Format}, same pixels {oldBack != null && SamePixels(image, oldBack)}; " + Difference(image, oldBack));
                        throw new InvalidOperationException("The clipboard copy did not paste as the same picture.");
                    }
                    break;
                case "editor":
                    var png = Path.Combine(pngFolder, $"c{cycle}.png"); CaptureController.WritePng(image, png);
                    Wait(() => controller.OpenPathInEditorAsync(png)); Settle();
                    foreach (var t in controller.Tabs.ToList()) controller.CloseTab(t); Settle();
                    try { File.Delete(png); } catch (IOException) { }
                    break;
                case "deliver":
                    Wait(() => controller.DeliverAsync(image)); Settle();
                    foreach (var t in controller.Tabs.ToList()) controller.CloseTab(t); Settle();
                    break;
                default: throw new ArgumentException("Unknown mode " + mode);
            }
            Settle();
            rows.Add(Measure("cycle", cycle, controller.Tabs.Count, TempFiles(), false));
            if (cycle % 10 == 0) say?.Invoke($"{mode} cycle {cycle}: gdi {rows[^1].Gdi}, private {rows[^1].Private / 1048576} MB");
        }
        Idle(5000); Settle();
        rows.Add(Measure("settled", cycles, controller.Tabs.Count, TempFiles(), false));
        rows.Add(Measure("forced-gc", cycles, controller.Tabs.Count, TempFiles(), true));
        return rows;
    }

    /// <summary>Growth per cycle over the second half of the cycles (after warm-up): GDI objects and private MB.</summary>
    internal static (double Gdi, double PrivateMb) Slope(List<Row> rows)
    {
        var cyc = rows.Where(r => r.Label == "cycle").ToList();
        var a = cyc[cyc.Count / 2]; var b = cyc[^1]; var n = Math.Max(1, b.Cycle - a.Cycle);
        return (((double)b.Gdi - a.Gdi) / n, (b.Private - a.Private) / 1048576.0 / n);
    }

    public static void Run(string output, string[] modes, int cycles, int width, int height)
    {
        Directory.CreateDirectory(output);
        var c = CultureInfo.InvariantCulture;
        var log = new StreamWriter(Path.Combine(output, "capture-lifetime.log"), false, Encoding.UTF8) { AutoFlush = true };
        void Say(string s) { var line = $"{DateTime.UtcNow:O} {s}"; Console.WriteLine(line); log.WriteLine(line); Program.Progress(s); }
        AppSettings.Path = Path.Combine(output, "probe-settings.json"); if (File.Exists(AppSettings.Path)) File.Delete(AppSettings.Path);
        string? clipboard = null; try { if (Clipboard.ContainsText()) clipboard = Clipboard.GetText(); } catch (COMException) { }
        var area = new System.Drawing.Rectangle(0, 0, width, height);
        using var csv = new StreamWriter(Path.Combine(output, "capture-lifetime.csv"), false, Encoding.UTF8) { AutoFlush = true };
        csv.WriteLine(Header);
        try
        {
            Say($"capture lifetime probe: modes {string.Join(",", modes)}, cycles {cycles}, area {width}x{height}, user {Environment.UserName}");
            foreach (var mode in modes)
            {
                var rows = RunMode(mode, cycles, area, Path.Combine(output, "probe-temp-" + mode), Say);
                foreach (var r in rows)
                    csv.WriteLine(string.Join(",", r.Label, mode, r.Cycle, r.Private.ToString(c), r.WorkingSet.ToString(c), r.Handles.ToString(c), r.Gdi.ToString(c), r.User.ToString(c), r.Managed.ToString(c), r.Tabs, r.TempFiles));
                var (gdi, mb) = Slope(rows); var start = rows[0]; var settled = rows[^2]; var forced = rows[^1];
                Say($"RESULT {mode}: per cycle after warm-up gdi {gdi.ToString("F2", c)}, private {mb.ToString("F2", c)} MB; " +
                    $"gdi start {start.Gdi} settled {settled.Gdi} forced-gc {forced.Gdi}; private MB start {start.Private / 1048576} settled {settled.Private / 1048576} forced-gc {forced.Private / 1048576}; " +
                    $"managed MB forced-gc {forced.Managed / 1048576}; tabs {forced.Tabs}; temp files {forced.TempFiles}");
            }
        }
        finally
        {
            try { if (clipboard != null) Clipboard.SetText(clipboard); } catch (COMException) { }
            log.Dispose();
        }
    }
}
