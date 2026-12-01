// 3.6.1 Phase 2 Stage 4 supplementary (development only): `--v361-lid-probe <out-file> <cases.json>` draws each case's
// lines (text written for this probe, in no fixture), reads them with the English pack and with Automatic, and reports
// what the letter statistics (TextLanguage.Statistics) say about the English reading. Not part of the suite.
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;
using TinyRedaction.Desktop;
using TinyRedaction.Desktop.Ocr;

internal static class V361LidProbe
{
    internal static BitmapSource Draw(IReadOnlyList<string> lines, double size = 26)
    {
        var width = 960; var height = 60 + (int)(size * 1.85) * lines.Count;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            for (var i = 0; i < lines.Count; i++)
                dc.DrawText(new FormattedText(lines[i], System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, Brushes.Black, 1.0), new Point(24, 24 + size * 1.85 * i));
        }
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); rtb.Render(visual);
        var bgr = new FormatConvertedBitmap(rtb, PixelFormats.Bgr32, null, 0); bgr.Freeze();
        return bgr;
    }

    internal static string Run(string casesPath)
    {
        var cases = JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(casesPath))!;
        var s = new StringBuilder();
        s.AppendLine("case\texpected\tseqs\ttop3\tmargin\tclear\tforeign\tstats_ms\tauto_languages\tauto_ms\tmanual_ms\tnote\teng_reading");
        using var rec = new TextRecognizer();
        using var service = new OcrService(new ManagedPolicy());
        // Warm both engines once so the first case does not carry the load time.
        var warm = Draw(["Warm up"]);
        rec.RecognizeAsync(warm, default, "eng").GetAwaiter().GetResult();
        service.ReadAsync(warm, AppSettings.AutomaticOcrLanguage, true, null, CancellationToken.None).GetAwaiter().GetResult();
        foreach (var (name, lines) in cases)
        {
            var expected = name.Split('_')[0];
            var picture = Draw(lines);
            var t = Stopwatch.StartNew();
            var eng = rec.RecognizeAsync(picture, default, "eng").GetAwaiter().GetResult();
            var text = eng.Text;
            var st = Stopwatch.StartNew();
            var stats = TextLanguage.Statistics(text);
            var statsMs = st.Elapsed.TotalMilliseconds;
            t.Restart();
            var auto = service.ReadAsync(picture, AppSettings.AutomaticOcrLanguage, true, null, CancellationToken.None).GetAwaiter().GetResult();
            var autoMs = t.ElapsedMilliseconds;
            var manualMs = -1L;
            if (OcrLanguages.Installed().Any(l => l.Code == expected))
            {
                t.Restart();
                service.ReadAsync(picture, expected == "eng" ? "eng" : expected + "+eng", true, null, CancellationToken.None).GetAwaiter().GetResult();
                manualMs = t.ElapsedMilliseconds;
            }
            var top = stats is null ? "-" : string.Join(",", stats.Ranked.Take(3).Select(r => $"{r.Code}:{r.Score:0.00}"));
            s.AppendLine(string.Join('\t', name, expected, stats?.Sequences ?? 0, top, stats is null ? "-" : stats.Margin.ToString("0.00"),
                stats?.Clear ?? false, stats?.Foreign ?? false, statsMs.ToString("0.00"), auto.Languages, autoMs, manualMs,
                (auto.Note ?? "").Replace('\t', ' ').Replace('\n', ' '), text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')));
        }
        return s.ToString();
    }
}
