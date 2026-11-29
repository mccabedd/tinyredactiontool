// 3.6.0 (M1): `TinyRedactionTool.exe --ocr-self-test <report.txt>` reads a built-in Icelandic and English sample
// with the bundled engine and writes what it read, with timings, to the report. It opens no window, reads no
// other file and runs before the single-instance hand-off, so it also works beside a running TRT. It is how a
// packaged .exe is shown to load the engine from its own extracted files, offline and without administrator rights.
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TinyRedaction.Desktop.Ocr;

internal static class OcrSelfTest
{
    internal const string Argument = "--ocr-self-test";
    internal static readonly string[] SampleLines = ["Þetta er prófun á íslensku.", "Sæl og blessuð, góðan daginn!", "Settings  Open file  Save as…"];

    internal static int Run(string reportPath)
    {
        var report = new StringBuilder();
        var ok = false;
        try
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"TinyRedactionTool {typeof(OcrSelfTest).Assembly.GetName().Version} OCR self-test");
            report.AppendLine(CultureInfo.InvariantCulture, $"Program folder: {AppContext.BaseDirectory}");
            report.AppendLine(CultureInfo.InvariantCulture, $"Administrator: {new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator)}");
            report.AppendLine(CultureInfo.InvariantCulture, $"Languages bundled: {string.Join(' ', OcrRuntime.InstalledLanguages())}");
            using var recognizer = new TextRecognizer();
            var result = recognizer.RecognizeAsync(Sample(), default, "isl+eng").GetAwaiter().GetResult();
            var modules = System.Diagnostics.Process.GetCurrentProcess().Modules.Cast<System.Diagnostics.ProcessModule>()
                .Where(m => m.ModuleName is "tesseract50.dll" or "leptonica-1.82.0.dll" or "vcruntime140.dll" or "vcruntime140_1.dll" or "msvcp140.dll")
                .Select(m => $"{m.ModuleName} from {m.FileName}");
            report.AppendLine("Loaded engine modules:");
            foreach (var m in modules) report.AppendLine("  " + m);
            report.AppendLine(CultureInfo.InvariantCulture, $"Engine load {result.EngineLoad.TotalMilliseconds:0} ms, recognition {result.Recognition.TotalMilliseconds:0} ms, mean confidence {result.MeanConfidence:0.#}");
            report.AppendLine("Text:");
            report.AppendLine(result.Text.TrimEnd());
            var words = result.Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Words).Select(w => w.Text).ToHashSet();
            ok = new[] { "Þetta", "prófun", "íslensku.", "blessuð,", "góðan", "Settings" }.All(words.Contains);
            report.AppendLine(ok ? "RESULT: PASS" : "RESULT: FAIL (expected words missing)");
        }
        catch (Exception ex) { report.AppendLine("RESULT: FAIL " + ex); }
        File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false));
        return ok ? 0 : 1;
    }

    internal static BitmapSource Sample()
    {
        const double size = 22; const int width = 520;
        var height = (int)(40 + SampleLines.Length * size * 1.8);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            for (var i = 0; i < SampleLines.Length; i++)
                dc.DrawText(new FormattedText(SampleLines[i], CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, Brushes.Black, 1), new Point(10, 10 + i * size * 1.8));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual); bitmap.Freeze();
        return bitmap;
    }
}
