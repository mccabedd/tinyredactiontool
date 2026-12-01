// 3.6.1 Phase 2, Stage 1 (development only, never part of the shipped app): DEF-12 glyph-rendering diagnostic.
// `--v361-glyphtest <out-file>` draws the same short string several ways into a RenderTargetBitmap (exactly as
// AnnotationRaster does) and reports the alpha sum of each, with the session's connection state, so blank text can be
// tied to the session state that causes it. Nothing here retries or sleeps.
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class V361GlyphTest
{
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int infoClass, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern int WTSGetActiveConsoleSessionId();

    private static string ConnectState()
    {
        // WTSConnectState = 8; -1 = WTS_CURRENT_SESSION. 0 Active, 1 Connected, 4 Disconnected...
        if (!WTSQuerySessionInformationW(IntPtr.Zero, -1, 8, out var buffer, out _)) return "unknown";
        try { return Marshal.ReadInt32(buffer) switch { 0 => "Active", 1 => "Connected", 2 => "ConnectQuery", 3 => "Shadow", 4 => "Disconnected", 5 => "Idle", 6 => "Listen", 7 => "Reset", 8 => "Down", 9 => "Init", var v => v.ToString(CultureInfo.InvariantCulture) }; }
        finally { WTSFreeMemory(buffer); }
    }

    private static long Alpha(Visual v, int w, int h)
    {
        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); bitmap.Render(v);
        var px = new byte[w * h * 4]; bitmap.CopyPixels(px, w * 4, 0);
        long sum = 0; for (var i = 3; i < px.Length; i += 4) sum += px[i]; return sum;
    }

    public static string Run()
    {
        string result = "";
        var thread = new Thread(() =>
        {
            var sb = new StringBuilder();
            sb.AppendLine($"utc={DateTime.UtcNow:O} session={Environment.GetEnvironmentVariable("SESSIONNAME")} state={ConnectState()} remote={GetSystemMetrics(0x1000)} console={WTSGetActiveConsoleSessionId()} tier={RenderCapability.Tier >> 16} monitors={GetSystemMetrics(80)}");
            var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            FormattedText Text() => new("Translated 12 Ąę Жж", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 18, Brushes.Black, 1);
            DrawingVisual Make(Action<DrawingContext> draw, TextRenderingMode? mode = null)
            {
                var v = new DrawingVisual(); if (mode is { } m) TextOptions.SetTextRenderingMode(v, m);
                using (var dc = v.RenderOpen()) draw(dc); return v;
            }
            void Row(string name, DrawingVisual v) { try { sb.AppendLine($"{name}: bounds={(v.ContentBounds.IsEmpty ? "empty" : v.ContentBounds.ToString(CultureInfo.InvariantCulture))} alpha={Alpha(v, 220, 30)}"); } catch (Exception ex) { sb.AppendLine($"{name}: {ex.GetType().Name} {ex.Message}"); } }
            Row("rectangle", Make(dc => dc.DrawRectangle(Brushes.Black, null, new Rect(2, 2, 50, 20))));
            Row("drawtext", Make(dc => dc.DrawText(Text(), new Point(2, 2))));
            Row("drawtext-grayscale", Make(dc => dc.DrawText(Text(), new Point(2, 2)), TextRenderingMode.Grayscale));
            Row("drawtext-aliased", Make(dc => dc.DrawText(Text(), new Point(2, 2)), TextRenderingMode.Aliased));
            Row("geometry", Make(dc => dc.DrawGeometry(Brushes.Black, null, Text().BuildGeometry(new Point(2, 2)))));
            result = sb.ToString();
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        return result;
    }
}
