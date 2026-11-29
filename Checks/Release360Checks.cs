// 3.6.0 checks. M1: the bundled OCR engine loads on demand from verified files, reads Icelandic and English
// from composited pixels, reports the engine's own confidences, refuses tampered files and opens no sockets.
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Desktop.Ocr;


internal static class Release360Checks
{
    internal static readonly string[] ApprovedPacks = ["chi_sim", "chi_tra", "dan", "deu", "eng", "fin", "fra", "isl", "ita", "jpn", "nld", "nor", "pol", "por", "rus", "spa", "swe"];

    public static void RunOcr(string output, Action<bool, string> check, string? referenceImage)
    {
        var root = OcrRuntime.DefaultRoot;
        check(OcrRuntime.InstalledLanguages(root).SequenceEqual(ApprovedPacks), "3.6.0 OCR: exactly the 17 approved language packs are bundled");
        check(!AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "Tesseract"), "3.6.0 OCR: nothing of the engine is loaded before the first recognition");

        // A tampered copy is refused before anything is loaded from it.
        var tampered = Path.Combine(output, "ocr-tampered");
        if (Directory.Exists(tampered)) Directory.Delete(tampered, true);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(tampered, Path.GetRelativePath(root, file)); Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (file.EndsWith("isl.traineddata", StringComparison.Ordinal)) { var bytes = File.ReadAllBytes(file); bytes[^1] ^= 1; File.WriteAllBytes(to, bytes); }
            else File.Copy(file, to);
        }
        try { OcrRuntime.EnsureLoaded(tampered); check(false, "3.6.0 OCR: a changed language pack is refused"); }
        catch (InvalidDataException e) { check(e.Message.Contains("hash mismatch"), "3.6.0 OCR: a changed language pack is refused (" + e.Message + ")"); }
        File.Copy(Path.Combine(root, "tessdata/eng.traineddata"), Path.Combine(tampered, "tessdata/extra.traineddata"));
        try { OcrRuntime.EnsureLoaded(tampered); check(false, "3.6.0 OCR: an extra file in the engine folder is refused"); }
        catch (InvalidDataException e) { check(e.Message.Contains("Unexpected"), "3.6.0 OCR: an extra file in the engine folder is refused"); }
        Directory.Delete(tampered, true);

        using var recognizer = new TextRecognizer(idleEviction: TimeSpan.FromSeconds(1));
        var sample = OcrSelfTest.Sample();
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try { recognizer.RecognizeAsync(sample, default, "isl+eng", cancelled.Token).GetAwaiter().GetResult(); check(false, "3.6.0 OCR: a cancelled recognition does not run"); }
            catch (OperationCanceledException) { check(true, "3.6.0 OCR: a cancelled recognition does not run"); }
        }
        try { recognizer.RecognizeAsync(sample, default, "xyz").GetAwaiter().GetResult(); check(false, "3.6.0 OCR: a language pack that is not installed is reported"); }
        catch (InvalidOperationException e) { check(e.Message.Contains("xyz"), "3.6.0 OCR: a language pack that is not installed is reported"); }

        var result = recognizer.RecognizeAsync(sample, new Point(40, 30), "isl+eng").GetAwaiter().GetResult();
        Console.WriteLine($"3.6.0 OCR sample ({result.ImageWidth}×{result.ImageHeight}): load {result.EngineLoad.TotalMilliseconds:0} ms, recognise {result.Recognition.TotalMilliseconds:0} ms, mean {result.MeanConfidence:0.#}\n{result.Text.TrimEnd()}");
        foreach (var w in result.Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Words)) Console.WriteLine($"   {w.Text} {w.Bounds} {w.Confidence:0.#}");
        var words = result.Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Words).ToList();
        foreach (var expected in new[] { "Þetta", "prófun", "íslensku.", "Sæl", "blessuð,", "góðan", "daginn!", "Settings", "Save" })
            check(words.Any(w => w.Text == expected), $"3.6.0 OCR: reads “{expected}” (Icelandic letters kept)");
        check(result.Blocks.SelectMany(b => b.Lines).Count() == 3, "3.6.0 OCR: three lines found, in reading order");
        check(words.All(w => w.Confidence is >= 0 and <= 100) && result.MeanConfidence is > 50 and <= 100, "3.6.0 OCR: every word carries the engine's own confidence");
        check(words.All(w => w.Bounds.X >= 0 && w.Bounds.Y >= 0 && w.Bounds.X + w.Bounds.Width <= sample.PixelWidth && w.Bounds.Y + w.Bounds.Height <= sample.PixelHeight && w.Bounds.Width > 0),
            "3.6.0 OCR: word bounds lie inside the picture");
        var first = words.First(w => w.Text == "Þetta");
        check(first.Bounds.X is >= 6 and <= 16 && first.Bounds.Y is >= 4 and <= 20, $"3.6.0 OCR: the first word is where it was drawn ({first.Bounds})");
        check(result.SelectionOrigin == new Point(40, 30), "3.6.0 OCR: the selection origin travels with the result");
        check(OwnTcpConnections() == 0, "3.6.0 OCR: the engine opened no network connection");

        var again = recognizer.RecognizeAsync(sample, default, "isl+eng").GetAwaiter().GetResult();
        check(again.EngineLoad < TimeSpan.FromMilliseconds(50) && again.Text == result.Text, $"3.6.0 OCR: the loaded engine is reused ({again.EngineLoad.TotalMilliseconds:0} ms) and gives the same text");
        Thread.Sleep(1600);
        check(!recognizer.EngineLoaded, "3.6.0 OCR: an idle engine is released");

        var parallel = Enumerable.Range(0, 3).Select(_ => recognizer.RecognizeAsync(sample, default, "eng")).ToArray();
        Task.WaitAll(parallel);
        check(parallel.All(t => t.Result.Blocks.Count > 0), "3.6.0 OCR: recognitions asked for at once run one at a time and all finish");

        if (referenceImage is not null && File.Exists(referenceImage))
        {
            var decoder = BitmapDecoder.Create(new Uri(Path.GetFullPath(referenceImage)), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            foreach (var languages in new[] { "isl+eng", "isl", "eng" })
            {
                var r = recognizer.RecognizeAsync(decoder.Frames[0], default, languages).GetAwaiter().GetResult();
                File.WriteAllText(Path.Combine(output, $"ocr-reference-{languages}.txt"), r.Text);
                Console.WriteLine($"3.6.0 OCR reference {Path.GetFileName(referenceImage)} [{languages}] {r.ImageWidth}×{r.ImageHeight}: load {r.EngineLoad.TotalMilliseconds:0} ms, recognise {r.Recognition.TotalMilliseconds:0} ms, mean {r.MeanConfidence:0.#}, {r.Blocks.Count} blocks\n{r.Text.TrimEnd()}\n");
            }
        }
    }

    /// <summary>TCP connections (any state) owned by this process, from netstat.</summary>
    private static int OwnTcpConnections()
    {
        var info = new ProcessStartInfo("netstat", "-ano -p TCP") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(info)!;
        var text = p.StandardOutput.ReadToEnd(); p.WaitForExit();
        var pid = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        return text.Split('\n').Count(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: >= 5 } f && f[0] == "TCP" && f[^1].Trim() == pid);
    }
}
