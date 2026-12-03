// TRT post-3.6.3 supplementary validation (development only, never in the shipped program): clipboard compatibility.
// `--v364-clipboard-put <case>`    copies a synthetic picture with TRT's own CaptureController.CopyImage, writes what a
//                                  paste must give (expected.png, and source.png for a transparent case), lists the
//                                  clipboard formats, and exits, so other programs and processes read it afterwards.
// `--v364-clipboard-get <case>`    in a separate process, reads every image format Windows offers (CF_DIB, CF_DIBV5,
//                                  CF_BITMAP, PNG) and TRT's own paste, and compares each with expected.png.
// `--v364-clipboard-repeat <n>`    n copy-then-paste cycles in one process, sampling GDI objects and private memory.
// Cases: odd 63x31, tiny 1x1, small 3x2, uhd 3840x2160, tall 1366x9000 (scrolling size), clear 101x57 (transparent),
// redacted 400x300 (a secret pattern under an opaque redaction and an annotation, rendered as Copy Picture renders it).
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;
using TinyRedaction.Desktop;

internal static class V364Clipboard
{
    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClipboardFormatName(uint format, StringBuilder name, int size);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr memory);
    [DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr process, uint flags);

    internal static readonly string[] Cases = ["odd", "tiny", "small", "uhd", "tall", "clear", "redacted"];

    // The picture copied, and what a plain (opaque) paste must give.
    internal static (BitmapSource Copied, BitmapSource Expected, string Note) Make(string name)
    {
        switch (name)
        {
            case "odd": { var p = V363CaptureLifetime.SyntheticPicture(63, 31, 1); return (p, p, "odd width: rows padded to 4 bytes"); }
            case "tiny": { var p = V363CaptureLifetime.SyntheticPicture(1, 1, 2); return (p, p, "smallest picture"); }
            case "small": { var p = V363CaptureLifetime.SyntheticPicture(3, 2, 3); return (p, p, "3 px rows (9 bytes, padded to 12)"); }
            case "uhd": { var p = V363CaptureLifetime.SyntheticPicture(3840, 2160, 4); return (p, p, "4K screen"); }
            case "tall": { var p = V363CaptureLifetime.SyntheticPicture(1366, 9000, 5); return (p, p, "scrolling-capture size"); }
            case "clear":
            {
                const int w = 101, h = 57; var px = new byte[w * h * 4];
                for (var y = 0; y < h; y++) for (var x = 0; x < w; x++)
                {
                    var i = (y * w + x) * 4; px[i] = (byte)(x * 2); px[i + 1] = (byte)(y * 4); px[i + 2] = 200;
                    px[i + 3] = x < 25 ? (byte)255 : x < 50 ? (byte)0 : (byte)(x * 2); // opaque, clear, partly clear
                }
                var see = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4); see.Freeze();
                return (see, Transparency.Flatten(see, Colors.White), "transparent: plain copy on white, PNG transparent");
            }
            case "redacted":
            {
                var frame = Secret(400, 300);
                var project = new RedactionProject { Media = new("synthetic-secret.png", 0, "0", 400, 300, 0, false) };
                var box = new Region { Shape = RegionShape.Rectangle, Effect = RedactionEffect.Opaque, Color = "#000000", Start = 0, End = 0 };
                box.PutManual(0, new(50, 40, 200, 120)); project.Regions.Add(box);
                project.Annotations.Add(new Annotation { Kind = AnnotationKind.Rectangle, Box = new(30, 200, 150, 60), Color = "#FF0000", Width = 4, Order = 1 });
                var rendered = MainWindow.RenderForCopy(frame, project, 0, null, CancellationToken.None);
                return (rendered, rendered, "opaque redaction over a secret pattern, plus a red annotation (Copy Picture's composite)");
            }
            default: throw new ArgumentException("Unknown case " + name);
        }
    }

    // The secret: a pattern of one exact colour, so any copy of it in a pasted picture is found.
    internal static readonly byte[] SecretBgr = [0x13, 0xF7, 0x5A];
    internal static BitmapSource Secret(int w, int h)
    {
        var px = new byte[w * h * 4];
        for (var y = 0; y < h; y++) for (var x = 0; x < w; x++)
        {
            var i = (y * w + x) * 4; var secret = x >= 50 && x < 250 && y >= 40 && y < 160 && (x / 4 + y / 4) % 2 == 0;
            px[i] = secret ? SecretBgr[0] : (byte)(x % 256); px[i + 1] = secret ? SecretBgr[1] : (byte)(y % 256); px[i + 2] = secret ? SecretBgr[2] : (byte)91; px[i + 3] = 255;
        }
        var s = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4); s.Freeze(); return s;
    }
    internal static int SecretPixels(BitmapSource image)
    {
        var p = Bgr32(image); var n = 0;
        for (var i = 0; i < p.Length; i += 4) if (p[i] == SecretBgr[0] && p[i + 1] == SecretBgr[1] && p[i + 2] == SecretBgr[2]) n++;
        return n;
    }

    internal static byte[] Bgr32(BitmapSource s)
    {
        var c = new FormatConvertedBitmap(s, PixelFormats.Bgr32, null, 0); var p = new byte[checked(s.PixelWidth * s.PixelHeight * 4)];
        c.CopyPixels(p, s.PixelWidth * 4, 0); for (var i = 3; i < p.Length; i += 4) p[i] = 0; return p;
    }
    private static void SavePng(BitmapSource image, string path)
    {
        var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(image)); using var f = File.Create(path); e.Save(f);
    }
    private static BitmapSource LoadPng(string path)
    {
        using var f = File.OpenRead(path); var d = new PngBitmapDecoder(f, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var s = d.Frames[0]; s.Freeze(); return s;
    }

    private static string Formats()
    {
        var names = new List<string>();
        if (!Open()) return "clipboard busy";
        try
        {
            for (uint f = EnumClipboardFormats(0); f != 0; f = EnumClipboardFormats(f))
            {
                var b = new StringBuilder(128); var named = GetClipboardFormatName(f, b, 128) > 0;
                names.Add(named ? $"{f}:{b}" : f switch { 2 => "2:CF_BITMAP", 8 => "8:CF_DIB", 17 => "17:CF_DIBV5", 13 => "13:CF_UNICODETEXT", 16 => "16:CF_LOCALE", _ => f.ToString() });
            }
        }
        finally { CloseClipboard(); }
        return string.Join(", ", names);
    }
    private static bool Open() { for (var i = 0; i < 25; i++) { if (OpenClipboard(IntPtr.Zero)) return true; Thread.Sleep(80); } return false; }

    // old: the 3.6.2 copy (DataObject.SetImage, plus the PNG for a transparent picture), as a control for comparing consumers.
    public static void Put(string output, string name, bool old = false)
    {
        var dir = Path.Combine(output, name); Directory.CreateDirectory(dir);
        var (copied, expected, note) = Make(name);
        SavePng(expected, Path.Combine(dir, "expected.png"));
        if (name == "clear") SavePng(copied, Path.Combine(dir, "source.png"));
        var watch = Stopwatch.StartNew(); var ok = old ? OldCopy(copied) : CaptureController.CopyImage(copied); watch.Stop();
        V363CaptureLifetime.Settle();
        File.WriteAllText(Path.Combine(dir, "put.txt"),
            $"case {name} ({note}){(old ? " [3.6.2 SetImage copy, control]" : "")} {copied.PixelWidth}x{copied.PixelHeight}\ncopied {ok} in {watch.ElapsedMilliseconds} ms\nformats {Formats()}\n" +
            (name == "redacted" ? $"secret pixels in source {SecretPixels(Secret(400, 300))}, in copied composite {SecretPixels(copied)}\n" : ""));
        Console.WriteLine(File.ReadAllText(Path.Combine(dir, "put.txt")));
    }

    internal static bool OldCopy(BitmapSource image)
    {
        var data = new DataObject();
        if (Transparency.HasTransparency(image)) { data.SetImage(Transparency.Flatten(image, Colors.White)); data.SetData("PNG", new MemoryStream(Transparency.Png(image)), false); }
        else data.SetImage(image);
        Clipboard.SetDataObject(data, true); return true;
    }

    // A device-independent bitmap (BITMAPINFOHEADER or BITMAPV5HEADER, 24 or 32 bits) as a picture.
    internal static (BitmapSource? Image, string Info) ParseDib(byte[] dib)
    {
        var size = BitConverter.ToInt32(dib, 0); var w = BitConverter.ToInt32(dib, 4); var hRaw = BitConverter.ToInt32(dib, 8);
        var bpp = BitConverter.ToInt16(dib, 14); var compression = BitConverter.ToInt32(dib, 16); var used = BitConverter.ToInt32(dib, 32);
        var xppm = BitConverter.ToInt32(dib, 24);
        var info = $"header {size}, {w}x{hRaw}, {bpp} bit, compression {compression}, {xppm} px/m ({xppm * 0.0254:F0} dpi), {dib.Length} bytes";
        if (bpp != 24 && bpp != 32) return (null, info + " (unsupported depth)");
        var offset = size + (compression == 3 && size == 40 ? 12 : 0) + used * 4;
        var h = Math.Abs(hRaw); var stride = (w * bpp + 31) / 32 * 4; var px = new byte[w * h * 4];
        if (offset + (long)stride * h > dib.Length) return (null, info + " (too short)");
        for (var y = 0; y < h; y++)
        {
            var row = offset + (hRaw > 0 ? h - 1 - y : y) * stride;
            for (var x = 0; x < w; x++) { var s = row + x * bpp / 8; var d = (y * w + x) * 4; px[d] = dib[s]; px[d + 1] = dib[s + 1]; px[d + 2] = dib[s + 2]; px[d + 3] = 255; }
        }
        var img = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, px, w * 4); img.Freeze(); return (img, info);
    }
    private static byte[]? Raw(uint format)
    {
        if (!Open()) return null;
        try
        {
            var handle = GetClipboardData(format); if (handle == IntPtr.Zero) return null;
            var p = GlobalLock(handle); if (p == IntPtr.Zero) return null;
            try { var bytes = new byte[(int)GlobalSize(handle)]; Marshal.Copy(p, bytes, 0, bytes.Length); return bytes; } finally { GlobalUnlock(handle); }
        }
        finally { CloseClipboard(); }
    }
    private static BitmapSource? GdiBitmap()
    {
        if (!Open()) return null;
        try
        {
            var handle = GetClipboardData(2); if (handle == IntPtr.Zero) return null; // the clipboard keeps the bitmap: not deleted here
            var s = Imaging.CreateBitmapSourceFromHBitmap(handle, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); s.Freeze(); return s;
        }
        finally { CloseClipboard(); }
    }

    private static string Compare(BitmapSource expected, BitmapSource? got)
    {
        if (got == null) return "FAIL nothing";
        if (got.PixelWidth != expected.PixelWidth || got.PixelHeight != expected.PixelHeight) return $"FAIL size {got.PixelWidth}x{got.PixelHeight}";
        var a = Bgr32(expected); var b = Bgr32(got); int diff = 0, max = 0;
        for (var i = 0; i < a.Length; i++) if (a[i] != b[i]) { diff++; max = Math.Max(max, Math.Abs(a[i] - b[i])); }
        return diff == 0 ? "PASS exact" : $"FAIL {diff} channel differences, max {max}";
    }

    public static int Get(string output, string name)
    {
        var dir = Path.Combine(output, name); var expected = LoadPng(Path.Combine(dir, "expected.png"));
        var lines = new List<string> { $"reader process {Environment.ProcessId}, formats {Formats()}" }; var fails = 0;
        void Line(string what, string result, BitmapSource? image, string extra = "")
        {
            if (result.StartsWith("FAIL")) fails++;
            var secret = name == "redacted" && image != null ? $", secret pixels {SecretPixels(image)}" : "";
            if (name == "redacted" && image != null && SecretPixels(image) > 0) { fails++; result += " LEAK"; }
            lines.Add($"{what}: {result}{secret}{extra}");
            if (image != null) SavePng(image, Path.Combine(dir, "got-" + what.Replace(' ', '-') + ".png"));
        }
        var dib = Raw(8); var (dibImage, dibInfo) = dib == null ? (null, "absent") : ParseDib(dib);
        Line("CF_DIB", Compare(expected, dibImage), dibImage, " [" + dibInfo + "]");
        var v5 = Raw(17); var (v5Image, v5Info) = v5 == null ? (null, "absent") : ParseDib(v5);
        Line("CF_DIBV5", Compare(expected, v5Image), v5Image, " [" + v5Info + "]");
        var gdi = GdiBitmap(); Line("CF_BITMAP", Compare(expected, gdi), gdi);
        BitmapSource? wpf = null; try { wpf = Clipboard.GetImage(); } catch (COMException) { }
        Line("WPF GetImage", Compare(expected, wpf), wpf);
        var png = Transparency.ClipboardPng();
        if (name == "clear")
        {
            var source = LoadPng(Path.Combine(dir, "source.png"));
            var same = png != null && png.PixelWidth == source.PixelWidth && png.PixelHeight == source.PixelHeight && Transparency.HasTransparency(png) && Bgra(png).AsSpan().SequenceEqual(Bgra(source));
            Line("PNG", png == null ? "FAIL absent" : same ? "PASS exact with transparency" : "FAIL differs", png);
        }
        else Line("PNG", png == null ? "PASS absent (opaque pictures offer no PNG)" : "FAIL unexpected PNG", png);
        var trt = Transparency.ClipboardPng() ?? Clipboard.GetImage();
        var trtExpected = name == "clear" ? LoadPng(Path.Combine(dir, "source.png")) : expected;
        Line("TRT paste", name == "clear" ? (trt != null && Bgra(trt).AsSpan().SequenceEqual(Bgra(trtExpected)) ? "PASS exact with transparency" : "FAIL") : Compare(expected, trt), trt);
        lines.Add(fails == 0 ? "RESULT PASS" : $"RESULT FAIL ({fails})");
        File.WriteAllLines(Path.Combine(dir, "get.txt"), lines); Console.WriteLine(string.Join("\n", lines));
        return fails == 0 ? 0 : 1;
    }
    private static byte[] Bgra(BitmapSource s)
    {
        var c = new FormatConvertedBitmap(s, PixelFormats.Bgra32, null, 0); var p = new byte[s.PixelWidth * s.PixelHeight * 4]; c.CopyPixels(p, s.PixelWidth * 4, 0); return p;
    }

    // Copy then paste back, as a user copying and pasting screenshots all day; GDI objects and private memory are sampled
    // as the program runs (no forced collection).
    public static int Repeat(string output, int cycles)
    {
        var path = Path.Combine(output, "v364-clipboard-repeat.csv"); var rows = new List<string> { "cycle,width,height,copied,pasted_exact,gdi,user,private_mb" };
        var sizes = new[] { (1920, 1080), (63, 31), (1366, 2000), (800, 600) }; var bad = 0;
        using var me = Process.GetCurrentProcess();
        for (var i = 1; i <= cycles; i++)
        {
            var (w, h) = sizes[i % sizes.Length]; var picture = V363CaptureLifetime.SyntheticPicture(w, h, 100 + i);
            var ok = CaptureController.CopyImage(picture); V363CaptureLifetime.Settle();
            var back = Transparency.ClipboardPng() ?? Clipboard.GetImage(); var exact = back != null && V363CaptureLifetime.SamePixels(picture, back);
            if (!ok || !exact) bad++;
            me.Refresh(); rows.Add($"{i},{w},{h},{ok},{exact},{GetGuiResources(me.Handle, 0)},{GetGuiResources(me.Handle, 1)},{me.PrivateMemorySize64 / 1048576.0:F1}");
            Program.Progress("v364 clipboard repeat");
        }
        File.WriteAllLines(path, rows); Console.WriteLine($"{cycles} cycles, {bad} bad; {path}");
        return bad == 0 ? 0 : 1;
    }

    // Timing of the changed code only: the 3.6.2 copy (DataObject.SetImage) against the 3.6.3 copy (CaptureController.CopyImage),
    // same process, same pictures, alternating ABBA so drift and warm-up fall on both equally. Only the copy call is timed
    // (product time); making the picture and settling the dispatcher (harness time) are outside the stopwatch.
    public static int Timing(string output, int n)
    {
        var c = CultureInfo.InvariantCulture;
        var cases = new (string Name, BitmapSource Image)[]
        {
            ("1920x1080", V363CaptureLifetime.SyntheticPicture(1920, 1080, 1)), ("3840x2160", V363CaptureLifetime.SyntheticPicture(3840, 2160, 2)),
            ("1366x9000", V363CaptureLifetime.SyntheticPicture(1366, 9000, 3)), ("800x600", V363CaptureLifetime.SyntheticPicture(800, 600, 4)),
            ("clear 101x57", Make("clear").Copied), ("redacted 400x300", Make("redacted").Copied),
        };
        var rows = new List<string> { "case,variant,iteration,order,copy_ms" }; var summary = new StringBuilder();
        foreach (var (name, image) in cases)
        {
            var times = new Dictionary<string, List<double>> { ["3.6.2"] = [], ["3.6.3"] = [] };
            for (var i = -4; i < n; i++)
            {
                var order = i % 2 == 0 ? new[] { "3.6.2", "3.6.3" } : new[] { "3.6.3", "3.6.2" };
                for (var k = 0; k < 2; k++)
                {
                    var variant = order[k];
                    V363CaptureLifetime.Settle();
                    var watch = Stopwatch.StartNew(); var ok = variant == "3.6.2" ? OldCopy(image) : CaptureController.CopyImage(image); watch.Stop();
                    if (!ok) throw new InvalidOperationException("The clipboard was busy.");
                    if (i < 0) continue; // Warm-up, not counted.
                    times[variant].Add(watch.Elapsed.TotalMilliseconds);
                    rows.Add(string.Join(",", name, variant, i, k, watch.Elapsed.TotalMilliseconds.ToString("F3", c)));
                }
                Program.Progress("v364 timing " + name);
            }
            foreach (var (variant, list) in times)
            {
                var sorted = list.OrderBy(x => x).ToList();
                double Q(double q) => sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(q * sorted.Count) - 1)];
                var line = $"{name} {variant}: n {sorted.Count}, median {Q(0.5).ToString("F2", c)} ms, p95 {Q(0.95).ToString("F2", c)} ms, mean {sorted.Average().ToString("F2", c)} ms, min {sorted[0].ToString("F2", c)} ms, max {sorted[^1].ToString("F2", c)} ms";
                summary.AppendLine(line); Console.WriteLine(line);
            }
        }
        File.WriteAllLines(Path.Combine(output, "v364-timing.csv"), rows);
        File.WriteAllText(Path.Combine(output, "v364-timing.txt"), summary.ToString());
        return 0;
    }
}
