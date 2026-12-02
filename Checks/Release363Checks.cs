// TRT 3.6.3 (DEF-15): every screenshot is copied to the clipboard, and the copy kept one GDI bitmap and the whole
// picture's memory for good (DataObject.SetImage's GDI bitmap format). These checks hold the corrected copy to no
// growth, show the measurement still sees the old path's growth, and keep pasting exact.
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Desktop;

internal static class Release363Checks
{
    [DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr process, uint flags);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);

    // forceGc: a diagnostic full collection (never part of the fix), to show memory that no collection gives back.
    private static (uint Gdi, long Private) Sample(bool forceGc = false)
    {
        if (forceGc) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
        using var p = Process.GetCurrentProcess(); p.Refresh();
        return (GetGuiResources(p.Handle, 0), p.PrivateMemorySize64);
    }
    private static BitmapSource? Paste()
    {
        var back = Clipboard.GetImage();
        for (var retry = 0; back == null && retry < 5; retry++) { Thread.Sleep(100); back = Clipboard.GetImage(); }
        return back;
    }

    public static void Run(string output, Action<bool, string> check)
    {
        string? saved = null; try { if (Clipboard.ContainsText()) saved = Clipboard.GetText(); } catch (COMException) { }
        try
        {
            // Pasting is unchanged: exact pixels at an odd size (row padding), and the GDI bitmap other programs ask for.
            var odd = V363CaptureLifetime.SyntheticPicture(63, 31, 7);
            var copied = CaptureController.CopyImage(odd); var back = Paste();
            check(copied && back != null && V363CaptureLifetime.SamePixels(odd, back) && IsClipboardFormatAvailable(8) && IsClipboardFormatAvailable(2),
                "3.6.3 DEF-15: a copied picture pastes back with exactly the same pixels, and Windows still offers the GDI bitmap");
            var dib = Transparency.Dib(odd).ToArray();
            check(BitConverter.ToInt32(dib, 0) == 40 && BitConverter.ToInt32(dib, 4) == 63 && BitConverter.ToInt32(dib, 8) == 31 && BitConverter.ToInt16(dib, 14) == 24
                  && dib.Length == 40 + 31 * 192 && dib[40] == odd.ToBgr(0, 30)[0],
                "3.6.3 DEF-15: the clipboard picture is a 24-bit device-independent bitmap, rows padded to 4 bytes, bottom row first");

            // A picture with transparency: the plain copy is flattened on white and the PNG keeps the transparency.
            var clear = new byte[16 * 8 * 4]; for (var i = 0; i < clear.Length; i += 4) { clear[i] = 200; clear[i + 1] = 40; clear[i + 2] = 10; clear[i + 3] = (byte)(i < clear.Length / 2 ? 255 : 0); }
            var see = BitmapSource.Create(16, 8, 96, 96, PixelFormats.Bgra32, null, clear, 64); see.Freeze();
            CaptureController.CopyImage(see); var flat = Paste(); var png = Transparency.ClipboardPng();
            check(flat != null && V363CaptureLifetime.SamePixels(Transparency.Flatten(see, Colors.White), flat) && png != null && Transparency.HasTransparency(png),
                "3.6.3 DEF-15: a transparent picture is copied flattened on white, with its PNG still transparent");

            // No growth: 40 copies of a full-HD screenshot, each followed by the message loop as in the program, sampled as
            // the program runs (no forced collection). The managed
            // buffers of each copy make a saw-tooth until the collector settles (about 20 copies, DEF-15 probe), so the
            // end is held to the highest level seen in copies 11-20 plus two pictures, and GDI objects to that level.
            var picture = V363CaptureLifetime.SyntheticPicture(1920, 1080, 3);
            var samples = new List<(uint Gdi, long Private)>();
            for (var i = 1; i <= 40; i++) { CaptureController.CopyImage(picture); V363CaptureLifetime.Settle(); samples.Add(Sample()); }
            var warm = samples.Skip(10).Take(10).ToList(); var end = samples[^1];
            var warmMb = warm.Max(s => s.Private) / 1048576.0; var endMb = end.Private / 1048576.0; var warmGdi = warm.Max(s => s.Gdi);
            File.WriteAllText(Path.Combine(output, "v363-clipboard-growth.txt"), $"new copy, 40 copies 1920x1080: gdi copies 11-20 max {warmGdi}, end {end.Gdi}; private MB copies 11-20 max {warmMb:F0}, end {endMb:F0}; per copy: {string.Join(" ", samples.Select(s => s.Private / 1048576))}\n");
            check(end.Gdi <= warmGdi + 1 && endMb <= warmMb + 16, $"3.6.3 DEF-15: 40 screenshot copies keep GDI objects ({warmGdi} -> {end.Gdi}) and private memory ({warmMb:F0} -> {endMb:F0} MB) level after warm-up");

            // The same measurement sees the pre-3.6.3 copy grow, so the check above can fail: one GDI bitmap kept per copy.
            // Memory is recorded (about 50 MB for 6 copies in a small process, after a full collection) but not judged:
            // in the full suite the process holds over a gigabyte and a full collection gives back more than that.
            var before = Sample(true);
            for (var i = 0; i < 6; i++) { var old = new DataObject(); old.SetImage(picture); Clipboard.SetDataObject(old, true); V363CaptureLifetime.Settle(); }
            var grown = Sample(true); var oldMb = (grown.Private - before.Private) / 1048576.0;
            File.AppendAllText(Path.Combine(output, "v363-clipboard-growth.txt"), $"old SetImage copy, 6 copies: gdi {before.Gdi} -> {grown.Gdi}, private {oldMb:F1} MB\n");
            check(grown.Gdi >= before.Gdi + 5, $"3.6.3 DEF-15: the measurement sees the old copy keep one GDI bitmap per copy ({before.Gdi} -> {grown.Gdi} for 6 copies; private memory {oldMb:+0.0;-0.0} MB, recorded only)");
        }
        finally { try { if (saved != null) Clipboard.SetText(saved); } catch (COMException) { } }
    }

    private static byte[] ToBgr(this BitmapSource image, int x, int y)
    {
        var c = new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0); var p = new byte[3];
        c.CopyPixels(new Int32Rect(x, y, 1, 1), p, 3, 0); return p;
    }
}
