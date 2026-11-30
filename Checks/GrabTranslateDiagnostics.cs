using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;
using TinyRedaction.Desktop.Ocr;
using TinyRedaction.Desktop.Translation;

// Grab & Translate quality overhaul, Stage A: a development-only diagnostic (Checks project only; never in the shipped
// app). `--translate-diagnose <picture> <truth.json> [--ocr <setting>] [--provider offline|echo]` runs the same stages
// as Grab & Translate (OCR, pieces, translation, reconstruction) on an approved fixture, with a deterministic provider
// (the offline model, or "echo", which returns each piece unchanged), and writes what each stage produced, timings,
// memory and the metrics against the ground truth to diagnose.json / diagnose.txt / diagnose-overlay.png in the output
// folder. Nothing is sent anywhere; no credentials are read; the fixtures and the output stay on this PC (git-ignored).
internal static class GrabTranslateDiagnostics
{
    private sealed record Region(string Id, string Kind, Int32Rect Box, string? Text, string? Expected, bool Bold, bool Italic)
    {
        public bool IsText => Kind is "translate" or "preserve";
    }
    private sealed record Word(string Text, Int32Rect Box, float? Confidence, int Line);
    private const int Slack = 3; // A word belongs to a region when its centre is inside the region (grown by this much).

    private sealed class EchoProvider : ITranslationProvider
    {
        public string Id => "echo"; public string Name => "Echo (diagnostics)"; public bool UsesNetwork => false; public Uri? Endpoint => null;
        public void Dispose() { }
        public Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken token) =>
            Task.FromResult(new TranslationResult([.. request.Blocks.Select(b => new TranslatedBlock(b.Id, b.Text, b.Text, BlockStatus.Translated))], request.Source, Name));
    }

    public static void Run(string output, string picturePath, string truthPath, string ocrSetting, string providerName, string prepare = "pipeline", string lines = "pipeline", bool keep = true)
    {
        Directory.CreateDirectory(output);
        var truth = JsonDocument.Parse(File.ReadAllText(truthPath));
        var source = truth.RootElement.TryGetProperty("source", out var s) ? s.GetString()! : "is";
        var regions = truth.RootElement.GetProperty("regions").EnumerateArray().Select(r =>
        {
            var b = r.GetProperty("box").EnumerateArray().Select(v => v.GetInt32()).ToArray();
            return new Region(r.GetProperty("id").GetString()!, r.GetProperty("kind").GetString()!, new Int32Rect(b[0], b[1], b[2], b[3]),
                r.TryGetProperty("text", out var t) ? t.GetString() : null, r.TryGetProperty("expected", out var e) ? e.GetString() : null,
                r.TryGetProperty("bold", out var bo) && bo.GetBoolean(), r.TryGetProperty("italic", out var it) && it.GetBoolean());
        }).ToList();

        var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.UriSource = new Uri(Path.GetFullPath(picturePath)); image.EndInit(); image.Freeze();
        var width = image.PixelWidth; var height = image.PixelHeight;
        var bytes = new byte[width * height * 4];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(bytes, width * 4, 0);

        GC.Collect(); GC.WaitForPendingFinalizers();
        var allocated0 = GC.GetTotalAllocatedBytes(true);
        var timings = new Dictionary<string, long>();
        var watch = Stopwatch.StartNew();
        // Stage B: --prepare none|luminance|ink and --lines on|off override what Grab & Translate uses ("pipeline").
        var refinement = new OcrRefinement(prepare == "pipeline" ? OcrRefinement.GrabTranslate.Prepare : Enum.Parse<OcrPrepare>(prepare, ignoreCase: true),
            lines == "pipeline" ? OcrRefinement.GrabTranslate.Rescue : lines == "on");
        using var ocr = new OcrService(new ManagedPolicy());
        OcrService.RescueTried = OcrService.RescueFound = 0;
        var outcome = ocr.ReadAsync(image, ocrSetting, true, null, CancellationToken.None, refinement).GetAwaiter().GetResult();
        timings["ocr"] = watch.ElapsedMilliseconds; watch.Restart();
        var units = outcome.IsEmpty ? [] : TextUnits.From(outcome.Result, new Picture(bytes, width, height));
        timings["pieces"] = watch.ElapsedMilliseconds; watch.Restart();

        var identified = TranslationLanguages.FromText(string.Join(' ', units.Select(u => u.Text)));
        // Stage D, as Grab and Translate does with the option on (the default): what is kept is not sent, and what comes
        // back unchanged is kept.
        var kept = keep ? units.Where(u => TranslationKeep.Reason(TranslationRules.Clean(u.Text), identified ?? source, "en") != null).Select(u => u.Id).ToHashSet() : [];
        var request = new TranslationRequest([.. units.Where(u => !kept.Contains(u.Id)).Select(u => new TranslationBlock(u.Id, TranslationRules.Clean(u.Text).Trim()))], identified ?? source, "en");
        ITranslationProvider provider = providerName == "echo" ? new EchoProvider() : new OfflineProvider(Release360M3Checks.DevModels() ?? throw new InvalidOperationException("No .models-dev for the offline provider; use --provider echo."));
        TranslationResult translated;
        using (provider) translated = provider.TranslateAsync(request, CancellationToken.None).GetAwaiter().GetResult();
        timings["translation"] = watch.ElapsedMilliseconds; watch.Restart();
        var translations = translated.Blocks.Where(b => b.Status == BlockStatus.Translated && b.Text != null).ToDictionary(b => b.Id, b => b.Text!);
        var keptBefore = kept.Count;
        if (keep && providerName != "echo")
            foreach (var block in request.Blocks)
                if (translations.TryGetValue(block.Id, out var back) && TranslationKeep.Unchanged(block.Text, back)) { kept.Add(block.Id); translations.Remove(block.Id); }
        var rebuilt = Reconstruction.Run(bytes, width, height, units, translations, new HashSet<string>(), null, kept);
        timings["reconstruction"] = watch.ElapsedMilliseconds;
        var allocated = GC.GetTotalAllocatedBytes(true) - allocated0;
        var peak = Process.GetCurrentProcess().PeakWorkingSet64;
        if (providerName != "echo") OfflineEngine.Sweep(all: true);

        // ---- OCR words, with the line each came from ----
        var words = new List<Word>(); var lineNo = 0;
        foreach (var block in outcome.Result.Blocks) foreach (var line in block.Lines) { lineNo++; foreach (var w in line.Words) words.Add(new Word(w.Text, w.Bounds, w.Confidence, lineNo)); }
        static bool Inside(Int32Rect box, Int32Rect r) { var cx = box.X + box.Width / 2.0; var cy = box.Y + box.Height / 2.0; return cx >= r.X - Slack && cx <= r.X + r.Width + Slack && cy >= r.Y - Slack && cy <= r.Y + r.Height + Slack; }
        Region? RegionOf(Int32Rect box) => regions.FirstOrDefault(r => Inside(box, r.Box) && r.IsText) ?? regions.FirstOrDefault(r => Inside(box, r.Box));

        var report = new StringBuilder();
        var json = new Dictionary<string, object?>();
        report.AppendLine(outcome.Note ?? "");
        report.AppendLine($"OCR preparation {refinement.Prepare}, missed text looked for {(refinement.Rescue ? $"on ({OcrService.RescueFound} of {OcrService.RescueTried} uncovered areas read)" : "off")}");
        report.AppendLine($"Picture: {Path.GetFileName(picturePath)} ({width} x {height}); OCR setting {ocrSetting}, read as {outcome.Languages} (mean confidence {OcrService.Score(outcome.Result):0.#}); text identified as {identified ?? "unknown"}; provider {provider.Name}");
        report.AppendLine($"Timings (ms): OCR {timings["ocr"]}, pieces {timings["pieces"]}, translation {timings["translation"]}, reconstruction {timings["reconstruction"]}; allocated {allocated / 1048576.0:0} MB; peak working set {peak / 1048576.0:0} MB");

        // ---- OCR accuracy per text region (CER / WER), and words read where there is no text ----
        long charEdits = 0, chars = 0, wordEdits = 0, wordCount = 0;
        var perRegion = new List<object>();
        report.AppendLine().AppendLine("== OCR per region (truth → read) ==");
        foreach (var r in regions.Where(r => r.IsText))
        {
            var mine = words.Where(w => RegionOf(w.Box) == r).OrderBy(w => w.Line).ThenBy(w => w.Box.X).ToList();
            var read = string.Join(' ', mine.Select(w => w.Text));
            var ce = Distance(Norm(r.Text!), Norm(read)); var we = Distance(Norm(r.Text!).Split(' ', StringSplitOptions.RemoveEmptyEntries), Norm(read).Split(' ', StringSplitOptions.RemoveEmptyEntries));
            charEdits += ce; chars += Norm(r.Text!).Length; wordEdits += we; wordCount += Norm(r.Text!).Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            report.AppendLine($"{r.Id,-24} {(ce == 0 ? "ok  " : "ERR ")} “{r.Text}” → “{read}”" + (mine.Count > 0 ? $" (conf {string.Join(",", mine.Select(w => w.Confidence?.ToString("0", CultureInfo.InvariantCulture) ?? "-"))})" : ""));
            perRegion.Add(new { r.Id, r.Kind, Truth = r.Text, Read = read, CharEdits = ce });
        }
        var stray = words.Where(w => RegionOf(w.Box) is not { IsText: true }).ToList();
        report.AppendLine($"Words read outside any text region (icons, photos, elsewhere): {stray.Count}: " + string.Join(" | ", stray.Select(w => $"“{w.Text}”@{w.Box.X},{w.Box.Y} in {RegionOf(w.Box)?.Id ?? "-"}")));

        // ---- Pieces against regions: hits, merges, fragments, spurious ----
        var textRegions = regions.Where(r => r.IsText).ToList();
        var unitRegions = rebuilt.Units.ToDictionary(u => u.Unit.Id, u => u.Unit.Words.Select(RegionOf).Where(r => r is { IsText: true }).Select(r => r!.Id).Distinct().ToList());
        var spurious = rebuilt.Units.Where(u => unitRegions[u.Unit.Id].Count == 0).ToList();
        var merged = rebuilt.Units.Where(u => unitRegions[u.Unit.Id].Count > 1).ToList();
        var regionUnits = textRegions.ToDictionary(r => r.Id, r => rebuilt.Units.Where(u => unitRegions[u.Unit.Id].Contains(r.Id)).ToList());
        var missed = textRegions.Where(r => regionUnits[r.Id].Count == 0).ToList();
        var fragmented = textRegions.Where(r => regionUnits[r.Id].Count > 1).ToList();
        var exact = textRegions.Count(r => regionUnits[r.Id].Count == 1 && unitRegions[regionUnits[r.Id][0].Unit.Id].Count == 1);
        report.AppendLine().AppendLine("== Pieces ==");
        foreach (var u in rebuilt.Units)
            report.AppendLine($"{u.Unit.Id,-4} [{u.Unit.Bounds.X},{u.Unit.Bounds.Y} {u.Unit.Bounds.Width}x{u.Unit.Bounds.Height}] {u.Status,-17} regions [{string.Join(",", unitRegions[u.Unit.Id])}] “{u.Unit.Text}” → “{u.Translation}”"
                + (u.Text is { } a ? $" ({a.FontSize:0.#} px{(a.Bold ? " bold" : "")}{(a.Italic ? " italic" : "")} {a.FontFamily} {a.Color} at {a.Box.X:0},{a.Box.Y:0})" : "")
                + (u.Look is { } k ? $" [weight {k.Weight:0.000} slant {k.Slant:0}° x{k.SlantGain:0.00} baseline {k.Baseline:0.0} {(k.Small ? "x-height" : "cap")} {k.Plateau:0.0}]" : ""));

        // ---- Translation coverage, protected regions, pixels ----
        var untranslated = textRegions.Where(r => r.Kind == "translate" && !regionUnits[r.Id].Any(u => u.Status == UnitStatus.Replaced)).ToList();
        bool Changed(Int32Rect box) { for (var y = Math.Max(0, box.Y); y < Math.Min(height, box.Y + box.Height); y++) for (var x = Math.Max(0, box.X); x < Math.Min(width, box.X + box.Width); x++) if (rebuilt.Changed[y * width + x]) return true; return false; }
        var preserveTouched = regions.Where(r => r.Kind == "preserve" && (Changed(r.Box) || regionUnits[r.Id].Any(u => u.Status == UnitStatus.Replaced))).ToList();
        var nonTextTouched = regions.Where(r => r.Kind is "icon" or "photo" && Changed(r.Box)).ToList();
        var outside = 0;
        for (var i = 0; i < rebuilt.Changed.Length; i++)
            if (!rebuilt.Changed[i] && (bytes[i * 4] != rebuilt.Pixels[i * 4] || bytes[i * 4 + 1] != rebuilt.Pixels[i * 4 + 1] || bytes[i * 4 + 2] != rebuilt.Pixels[i * 4 + 2] || bytes[i * 4 + 3] != rebuilt.Pixels[i * 4 + 3])) outside++;
        var changedTotal = rebuilt.Changed.Count(c => c);
        var changedOffText = 0;
        for (var y = 0; y < height; y++) for (var x = 0; x < width; x++)
            if (rebuilt.Changed[y * width + x] && !textRegions.Any(r => r.Kind == "translate" && x >= r.Box.X - Slack && x < r.Box.X + r.Box.Width + Slack && y >= r.Box.Y - 8 && y < r.Box.Y + r.Box.Height + Slack)) changedOffText++;
        var styleRegions = textRegions.Where(r => r.Kind == "translate" && (r.Italic || r.Bold)).ToList();
        var italicLost = styleRegions.Count(r => r.Italic && regionUnits[r.Id].Any(u => u.Text is { Italic: false }));
        var boldLost = styleRegions.Count(r => r.Bold && regionUnits[r.Id].Any(u => u.Text is { Bold: false }));
        var boldAdded = textRegions.Count(r => r.Kind == "translate" && !r.Bold && regions.Any() && regionUnits[r.Id].Any(u => u.Text is { Bold: true }));

        var metrics = new Dictionary<string, object>
        {
            ["cer"] = Math.Round(chars == 0 ? 0 : (double)charEdits / chars, 4),
            ["wer"] = Math.Round(wordCount == 0 ? 0 : (double)wordEdits / wordCount, 4),
            ["textRegions"] = textRegions.Count,
            ["pieces"] = rebuilt.Units.Count,
            ["regionRecall"] = Math.Round((double)(textRegions.Count - missed.Count) / textRegions.Count, 4),
            ["piecePrecision"] = Math.Round(rebuilt.Units.Count == 0 ? 0 : (double)(rebuilt.Units.Count - spurious.Count) / rebuilt.Units.Count, 4),
            ["exactRegions"] = exact,
            ["mergedPieces"] = merged.Count,
            ["fragmentedRegions"] = fragmented.Count,
            ["missedRegions"] = missed.Count,
            ["spuriousPieces"] = spurious.Count,
            ["wordsOutsideText"] = stray.Count,
            ["untranslatedRegions"] = untranslated.Count,
            ["translateRegions"] = textRegions.Count(r => r.Kind == "translate"),
            ["preserveRegionsChanged"] = preserveTouched.Count,
            ["preserveRegions"] = textRegions.Count(r => r.Kind == "preserve"),
            ["iconOrPhotoRegionsChanged"] = nonTextTouched.Count,
            ["pixelsChangedOutsideMasks"] = outside,
            ["pixelsChanged"] = changedTotal,
            ["pixelsChangedOutsideTranslateRegions"] = changedOffText,
            ["italicLost"] = italicLost, ["italicRegions"] = styleRegions.Count(r => r.Italic),
            ["boldLost"] = boldLost, ["boldRegions"] = styleRegions.Count(r => r.Bold),
            ["boldAdded"] = boldAdded,
            ["keptPieces"] = rebuilt.Units.Count(u => u.Status == UnitStatus.Kept), ["keptByRule"] = keptBefore,
            ["translateRegionsKept"] = textRegions.Count(r => r.Kind == "translate" && regionUnits[r.Id].Any(u => u.Status == UnitStatus.Kept)),
            ["statuses"] = rebuilt.Units.GroupBy(u => u.Status).ToDictionary(g => g.Key.ToString(), g => g.Count()),
            ["ms"] = timings, ["allocatedMB"] = allocated / 1048576, ["peakWorkingSetMB"] = peak / 1048576,
        };
        // Stage E: what was repainted where it should not be, piece by piece.
        report.AppendLine().AppendLine("== Repainted outside the translate regions ==");
        foreach (var r in preserveTouched.Concat(nonTextTouched)) report.AppendLine($"{r.Kind} {r.Id} [{r.Box.X},{r.Box.Y} {r.Box.Width}x{r.Box.Height}] touched");
        foreach (var u in rebuilt.Units.Where(u => u.Status == UnitStatus.Replaced))
        {
            var b = Reconstruction.Inflate(u.Unit.Bounds, 12); var off = 0;
            for (var y = Math.Max(0, b.Y); y < Math.Min(height, b.Y + b.Height); y++) for (var x = Math.Max(0, b.X); x < Math.Min(width, b.X + b.Width); x++)
                if (rebuilt.Changed[y * width + x] && !textRegions.Any(r => r.Kind == "translate" && x >= r.Box.X - Slack && x < r.Box.X + r.Box.Width + Slack && y >= r.Box.Y - 8 && y < r.Box.Y + r.Box.Height + Slack)) off++;
            if (off > 0) report.AppendLine($"{u.Unit.Id} “{u.Unit.Text}” regions [{string.Join(",", unitRegions[u.Unit.Id])}]: {off} px");
        }

        report.AppendLine().AppendLine("== Metrics ==");
        foreach (var (k, v) in metrics) report.AppendLine($"{k}: {(v is IDictionary<string, int> d ? string.Join(", ", d.Select(p => $"{p.Key} {p.Value}")) : v is IDictionary<string, long> t ? string.Join(", ", t.Select(p => $"{p.Key} {p.Value}")) : v)}");
        report.AppendLine("Missed: " + string.Join(", ", missed.Select(r => r.Id)));
        report.AppendLine("Fragmented: " + string.Join(", ", fragmented.Select(r => $"{r.Id} ({regionUnits[r.Id].Count})")));
        report.AppendLine("Merged: " + string.Join(", ", merged.Select(u => $"{u.Unit.Id} [{string.Join(",", unitRegions[u.Unit.Id])}]")));
        report.AppendLine("Spurious: " + string.Join(", ", spurious.Select(u => $"{u.Unit.Id} “{u.Unit.Text}” {u.Status}")));
        report.AppendLine("Untranslated: " + string.Join(", ", untranslated.Select(r => r.Id + (regionUnits[r.Id].Count > 0 ? $" ({string.Join("/", regionUnits[r.Id].Select(u => u.Status))})" : " (not found)"))));
        report.AppendLine("Preserve regions changed: " + string.Join(", ", preserveTouched.Select(r => r.Id)));
        report.AppendLine("Icon/photo regions changed: " + string.Join(", ", nonTextTouched.Select(r => r.Id)));

        json["picture"] = Path.GetFileName(picturePath); json["ocrSetting"] = ocrSetting; json["readAs"] = outcome.Languages; json["provider"] = provider.Name;
        json["metrics"] = metrics; json["regions"] = perRegion;
        json["pieces"] = rebuilt.Units.Select(u => new { u.Unit.Id, Box = new[] { u.Unit.Bounds.X, u.Unit.Bounds.Y, u.Unit.Bounds.Width, u.Unit.Bounds.Height }, u.Unit.Text, Status = u.Status.ToString(), u.Translation, Regions = unitRegions[u.Unit.Id], Size = u.Text?.FontSize, Bold = u.Text?.Bold, Color = u.Text?.Color });
        json["words"] = words.Select(w => new { w.Text, Box = new[] { w.Box.X, w.Box.Y, w.Box.Width, w.Box.Height }, w.Confidence, w.Line });
        File.WriteAllText(Path.Combine(output, "diagnose.json"), JsonSerializer.Serialize(json, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        File.WriteAllText(Path.Combine(output, "diagnose.txt"), report.ToString(), new UTF8Encoding(true));

        // ---- Overlay: changed pixels tinted magenta; truth regions blue (text) / grey (icon, photo); pieces green (replaced) / orange (kept) / red (no region) ----
        var overlay = (byte[])rebuilt.Pixels.Clone();
        for (var i = 0; i < rebuilt.Changed.Length; i++) if (rebuilt.Changed[i]) { overlay[i * 4] = (byte)((overlay[i * 4] + 255) / 2); overlay[i * 4 + 2] = (byte)((overlay[i * 4 + 2] + 255) / 2); }
        void Rect(Int32Rect r, byte b, byte g, byte rr)
        {
            void P(int x, int y) { if (x < 0 || y < 0 || x >= width || y >= height) return; var i = (y * width + x) * 4; overlay[i] = b; overlay[i + 1] = g; overlay[i + 2] = rr; overlay[i + 3] = 255; }
            for (var x = r.X; x < r.X + r.Width; x++) { P(x, r.Y); P(x, r.Y + r.Height - 1); }
            for (var y = r.Y; y < r.Y + r.Height; y++) { P(r.X, y); P(r.X + r.Width - 1, y); }
        }
        foreach (var r in regions) Rect(r.Box, (byte)(r.IsText ? 255 : 128), (byte)(r.IsText ? 120 : 128), (byte)(r.IsText ? 0 : 128));
        foreach (var u in rebuilt.Units)
        {
            var b = u.Unit.Bounds; var grown = new Int32Rect(b.X - 1, b.Y - 1, b.Width + 2, b.Height + 2);
            if (unitRegions[u.Unit.Id].Count == 0) Rect(grown, 0, 0, 255); else if (u.Status == UnitStatus.Replaced) Rect(grown, 0, 200, 0); else Rect(grown, 0, 140, 255);
        }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, overlay, width * 4);
        using (var file = File.Create(Path.Combine(output, "diagnose-overlay.png"))) { var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(bitmap)); e.Save(file); }
        var plain = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, rebuilt.Pixels, width * 4);
        using (var file = File.Create(Path.Combine(output, "diagnose-background.png"))) { var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(plain)); e.Save(file); }

        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine(report.ToString());
    }

    private static string Norm(string text) => string.Join(' ', text.Normalize(NormalizationForm.FormC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private static int Distance(string a, string b) => Distance(a.Select(c => c.ToString()).ToArray(), b.Select(c => c.ToString()).ToArray());
    private static int Distance(string[] a, string[] b)
    {
        var d = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) d[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            var prev = d[0]; d[0] = i;
            for (var j = 1; j <= b.Length; j++) { var t = d[j]; d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1)); prev = t; }
        }
        return d[b.Length];
    }
}
