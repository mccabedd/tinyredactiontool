// 3.6.1 Phase 2, Stage 1 (development only, never part of the shipped app): the DEF-12 determinism probe.
// `--v361-determinism <package-root> [--only 02,05] [--runs 3] [--load none|cpu] [--label name] [--order manual-first|auto-first]`
// Each pipeline stage is run again and again from the SAME frozen input (the reference output of the stage before it),
// so a difference can be pinned to the first stage that produces it. Every stage's output is hashed: OCR words with their
// bounds and confidences (with a new engine and with a reused one), pieces, the translation answers, reconstruction
// (status, typography, the glyph-removal mask, the background pixels), annotation layers, flattened pixels, and the PNG
// both as file bytes and as decoded pixels. `--load cpu` starts one busy child process per logical processor for the
// whole invocation (killed at the end) — controlled concurrent load. Nothing here sleeps to make results agree.
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;
using TinyRedaction.Desktop;
using TinyRedaction.Desktop.Ocr;
using TinyRedaction.Desktop.Translation;



internal static class V361Determinism
{
    private static readonly Dictionary<string, string> OcrCode = new()
    {
        ["is"] = "isl", ["de"] = "deu", ["fr"] = "fra", ["es"] = "spa", ["pl"] = "pol", ["sv"] = "swe",
        ["ru"] = "rus", ["ja"] = "jpn", ["zh-Hans"] = "chi_sim", ["zh-Hant"] = "chi_tra",
    };

    private sealed class Mock : ITranslationProvider
    {
        // Deterministic and local: every piece gets a different, length-dependent text (the baseline's "mock-all").
        public string Id => "mock-all"; public string Name => "Answers every piece"; public bool UsesNetwork => false; public Uri? Endpoint => null;
        public void Dispose() { }
        public Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken token)
            => Task.FromResult(new TranslationResult([.. request.Blocks.Select(b => new TranslatedBlock(b.Id, b.Text, "Translated " + b.Text.Length.ToString(CultureInfo.InvariantCulture), BlockStatus.Translated))], request.Source, Name));
    }

    private static string H(byte[] b) => Convert.ToHexString(SHA256.HashData(b))[..16].ToLowerInvariant();
    private static string H(string s) => H(Encoding.UTF8.GetBytes(s));
    private static string R(Int32Rect r) => $"{r.X},{r.Y},{r.Width},{r.Height}";
    private static string D(double d) => d.ToString("R", CultureInfo.InvariantCulture);

    private static string OcrText(RecognitionResult r)
    {
        var sb = new StringBuilder();
        sb.Append(r.Languages).Append('|').Append(r.MeanConfidence?.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
        foreach (var b in r.Blocks)
        {
            sb.Append("B ").Append(b.Id).Append(' ').Append(b.ReadingOrder).Append(' ').Append(R(b.Bounds)).Append('\n');
            foreach (var l in b.Lines)
            {
                sb.Append(" L ").Append(l.Id).Append(' ').Append(R(l.Bounds)).Append(l.StartsParagraph ? " P" : "").Append('\n');
                foreach (var w in l.Words) sb.Append("  W ").Append(R(w.Bounds)).Append(' ').Append(w.Confidence?.ToString("R", CultureInfo.InvariantCulture)).Append(' ').Append(w.Text).Append('\n');
            }
        }
        return sb.ToString();
    }
    private static string UnitsText(IReadOnlyList<TextUnit> units)
        => string.Join("\n", units.Select(u => $"{u.Id}|{R(u.Bounds)}|{string.Join(";", u.Lines.Select(R))}|{string.Join(";", u.Words.Select(R))}|{u.LineHeight}|{u.Align}|{u.Text}"));
    private static string AnnotationText(Annotation? a) => a == null ? "-" :
        $"{a.Kind} {a.Order} {a.Color} {a.Box} {a.FontFamily} {D(a.FontSize)} {a.Bold} {a.Italic} {a.Align} {D(a.Rotation)} [{string.Join(";", a.Points)}] {a.Text}";
    private static string LayoutText(ReconstructionResult r)
        => string.Join("\n", r.Units.Select(u => $"{u.Unit.Id}|{u.Status}|{u.Translation}|{AnnotationText(u.Text)}"));
    private static byte[] MaskBytes(bool[] m) { var b = new byte[m.Length]; for (var i = 0; i < m.Length; i++) b[i] = m[i] ? (byte)1 : (byte)0; return b; }

    private static RedactionProject Project(string picture, int width, int height, ReconstructionResult rebuilt)
    {
        var project = new RedactionProject { Media = new MediaReference(picture, 1, new string('0', 64), width, height, 0, false) };
        foreach (var u in rebuilt.Units) if (u.Text is { } a) project.Annotations.Add(a);
        return project;
    }
    private static string LayersText(AnnotationRaster? raster)
        => raster == null ? "none" : string.Join("\n", raster.Layers.Select(l => $"{l.Left},{l.Top},{l.Width},{l.Height} {H(l.Premultiplied)}"));
    private static byte[] Flatten(byte[] background, AnnotationRaster? raster, int width, int height)
    {
        var flat = (byte[])background.Clone();
        raster?.Composite(flat, width, height, _ => true, (_, _, _) => false);
        return flat;
    }
    private static byte[] Png(byte[] flat, int width, int height)
    {
        using var ms = new MemoryStream(); var e = new PngBitmapEncoder();
        e.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, flat, width * 4))); e.Save(ms);
        return ms.ToArray();
    }
    private static byte[] Decode(byte[] png)
    {
        var d = BitmapDecoder.Create(new MemoryStream(png), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var c = new FormatConvertedBitmap(d, PixelFormats.Bgra32, null, 0); var px = new byte[c.PixelWidth * c.PixelHeight * 4]; c.CopyPixels(px, c.PixelWidth * 4, 0);
        return px;
    }
    private static Dictionary<string, string> Translate(IReadOnlyList<TextUnit> units, OcrOutcome outcome)
    {
        // As the baseline harness (and CaptureController): keep rules, the service's own checks, then the unchanged-keep step.
        var settings = new AppSettings(); var policy = new ManagedPolicy(); var target = settings.TranslationTarget;
        using var provider = new Mock();
        var source = settings.TranslationSource;
        var identified = TranslationLanguages.FromText(string.Join(' ', units.Select(u => u.Text)));
        if (source == TranslationLanguages.Automatic) source = identified ?? TranslationLanguages.FromOcr(outcome.Languages) ?? TranslationLanguages.Automatic;
        var keptRule = units.Where(u => TranslationKeep.Reason(TranslationRules.Clean(u.Text), source, target) != null).Select(u => u.Id).ToHashSet();
        var included = units.Where(u => !keptRule.Contains(u.Id) && !string.IsNullOrWhiteSpace(u.Text)).ToList();
        var translations = new Dictionary<string, string>();
        if (included.Count == 0) return translations;
        var request = new TranslationRequest([.. included.Select(u => new TranslationBlock(u.Id, TranslationRules.Clean(u.Text).Trim()))], source, target);
        var result = TranslationService.TranslateAsync(policy, settings, provider, request, CancellationToken.None).GetAwaiter().GetResult();
        foreach (var b in result.Blocks) if (b.Status == BlockStatus.Translated && b.Text != null) translations[b.Id] = b.Text;
        foreach (var block in request.Blocks) if (translations.TryGetValue(block.Id, out var back) && TranslationKeep.Unchanged(block.Text, back)) translations.Remove(block.Id);
        return translations;
    }
    private static HashSet<string> Kept(IReadOnlyList<TextUnit> units, IReadOnlyDictionary<string, string> translations)
        => units.Where(u => !translations.ContainsKey(u.Id)).Select(u => u.Id).ToHashSet();

    public static void Run(string output, string packageRoot, HashSet<string> only, int runs, string load, string label, string order)
    {
        SynchronizationContext.SetSynchronizationContext(null); // As the baseline harness.
        Directory.CreateDirectory(Path.Combine(output, label));
        var rows = new List<string>();
        var log = new StringBuilder();
        void Say(string s) { Console.WriteLine(s); log.AppendLine(s); Program.Progress("v361 determinism " + s); }
        var started = DateTime.Now;
        var hogs = new List<Process>();
        try
        {
            if (load == "cpu")
            {
                for (var i = 0; i < Environment.ProcessorCount; i++)
                    hogs.Add(Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -Command \"while($true){}\"") { UseShellExecute = false, CreateNoWindow = true })!);
                Say($"load: {hogs.Count} busy child processes (one per logical processor)");
            }
            else Say("load: none");
            Say($"label {label}; runs {runs}; order {order}; machine {Environment.MachineName}; processors {Environment.ProcessorCount}; culture {CultureInfo.CurrentCulture.Name}; ui {CultureInfo.CurrentUICulture.Name}");

            using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(packageRoot, "fixtures", "catalog.json")));
            foreach (var f in catalog.RootElement.EnumerateArray())
            {
                var id = f.GetProperty("id").GetString()!;
                if (!only.Any(o => id == o || id.StartsWith(o + "-", StringComparison.Ordinal))) continue;
                var picture = Path.Combine(packageRoot, f.GetProperty("source").GetString()!);
                string language;
                using (var t = JsonDocument.Parse(File.ReadAllText(Path.Combine(packageRoot, f.GetProperty("truth").GetString()!)))) language = t.RootElement.GetProperty("language").GetString()!;
                var manual = OcrCode[language];
                var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.UriSource = new Uri(Path.GetFullPath(picture)); image.EndInit(); image.Freeze();
                int width = image.PixelWidth, height = image.PixelHeight;
                var bytes = new byte[width * height * 4];
                new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(bytes, width * 4, 0);
                Say($"\n=== {id} ({language}, OCR {manual}) {width}x{height} ===");
                var dumps = Path.Combine(output, label, id); Directory.CreateDirectory(dumps);
                var seen = new HashSet<string>();
                void Rec(int run, string stage, string variant, string text, string detail = "", double ms = 0)
                {
                    var hash = H(text); Program.Progress($"v361 determinism {id} {run} {stage}");
                    rows.Add(string.Join(",", label, load, id, run, stage, variant, hash, Math.Round(ms, 1).ToString(CultureInfo.InvariantCulture), "\"" + detail.Replace("\"", "'") + "\""));
                    if (seen.Add(stage + "|" + variant + "|" + hash)) File.WriteAllText(Path.Combine(dumps, $"{stage}-{variant}-{hash}.txt"), text, new UTF8Encoding(false));
                }
                void RecBytes(int run, string stage, string variant, byte[] b, string detail = "", double ms = 0)
                    { Program.Progress($"v361 determinism {id} {run} {stage}"); rows.Add(string.Join(",", label, load, id, run, stage, variant, H(b), Math.Round(ms, 1).ToString(CultureInfo.InvariantCulture), "\"" + detail + "\"")); }

                OcrOutcome Read(OcrService s, string setting) => s.ReadAsync(image, setting, true, null, CancellationToken.None, OcrRefinement.GrabTranslate).GetAwaiter().GetResult();

                // ---- Reference chain (run 0), all later stage runs start from these frozen outputs ----
                using var reused = new OcrService(new ManagedPolicy());
                var w = Stopwatch.StartNew();
                var refOcr = Read(reused, manual); w.Stop();
                Rec(0, "ocr", "reference", OcrText(refOcr.Result), $"words {refOcr.Result.Blocks.SelectMany(b => b.Lines).Sum(l => l.Words.Count)}", w.Elapsed.TotalMilliseconds);
                var picture0 = new Picture(bytes, width, height);
                var refUnits = TextUnits.From(refOcr.Result, picture0);
                var refTrans = Translate(refUnits, refOcr);
                var refRebuilt = Reconstruction.Run(bytes, width, height, refUnits, refTrans, new HashSet<string>(), null, Kept(refUnits, refTrans));
                var refRaster = AnnotationRaster.Create(Project(picture, width, height, refRebuilt), width, height);
                var refFlat = Flatten(refRebuilt.Pixels, refRaster, width, height);
                var refPng = Png(refFlat, width, height);
                Say($"reference: pieces {refUnits.Count}, translated {refTrans.Count}, changed px {refRebuilt.Changed.Count(c => c)}, layers {refRaster?.Layers.Count ?? 0}");

                for (var run = 1; run <= runs; run++)
                {
                    // OCR: a new service (new engine), the reused service (engine kept since the last read), and Automatic with a new service.
                    var variants = order == "auto-first" ? new[] { "auto-fresh", "fresh", "reused" } : new[] { "fresh", "reused", "auto-fresh" };
                    foreach (var v in variants)
                    {
                        w.Restart();
                        OcrOutcome o;
                        if (v == "reused") o = Read(reused, manual);
                        else { using var s = new OcrService(new ManagedPolicy()); o = Read(s, v == "auto-fresh" ? AppSettings.AutomaticOcrLanguage : manual); }
                        w.Stop();
                        Rec(run, "ocr", v, OcrText(o.Result), $"read as {o.Languages}; words {o.Result.Blocks.SelectMany(b => b.Lines).Sum(l => l.Words.Count)}; rescue {OcrService.RescueFound}/{OcrService.RescueTried}", w.Elapsed.TotalMilliseconds);
                        OcrService.RescueTried = OcrService.RescueFound = 0;
                        if (v == "fresh")
                        {
                            // End to end from this run's own OCR (as the app does).
                            var u = TextUnits.From(o.Result, picture0); var t = Translate(u, o);
                            var rb = Reconstruction.Run(bytes, width, height, u, t, new HashSet<string>(), null, Kept(u, t));
                            var ra = AnnotationRaster.Create(Project(picture, width, height, rb), width, height);
                            var fl = Flatten(rb.Pixels, ra, width, height); var png = Png(fl, width, height);
                            Rec(run, "e2e-units", "fresh", UnitsText(u));
                            Rec(run, "e2e-layout", "fresh", LayoutText(rb), $"changed {rb.Changed.Count(c => c)}");
                            RecBytes(run, "e2e-flat", "fresh", fl);
                            RecBytes(run, "e2e-png-pixels", "fresh", Decode(png));
                        }
                    }
                    // Each later stage from the frozen reference input.
                    w.Restart(); var units = TextUnits.From(refOcr.Result, new Picture((byte[])bytes.Clone(), width, height)); w.Stop();
                    Rec(run, "grouping", "frozen-ocr", UnitsText(units), $"pieces {units.Count}", w.Elapsed.TotalMilliseconds);
                    w.Restart(); var trans = Translate(refUnits, refOcr); w.Stop();
                    Rec(run, "translation", "frozen-units", string.Join("\n", trans.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + k.Value)), $"translated {trans.Count}", w.Elapsed.TotalMilliseconds);
                    w.Restart(); var rebuilt = Reconstruction.Run(bytes, width, height, refUnits, refTrans, new HashSet<string>(), null, Kept(refUnits, refTrans)); w.Stop();
                    Rec(run, "typography-layout", "frozen-translations", LayoutText(rebuilt), $"replaced {rebuilt.Units.Count(x => x.Status == UnitStatus.Replaced)}", w.Elapsed.TotalMilliseconds);
                    RecBytes(run, "glyph-removal-mask", "frozen-translations", MaskBytes(rebuilt.Changed), $"changed {rebuilt.Changed.Count(c => c)}");
                    RecBytes(run, "background-pixels", "frozen-translations", rebuilt.Pixels);
                    w.Restart(); var raster = AnnotationRaster.Create(Project(picture, width, height, refRebuilt), width, height); w.Stop();
                    Rec(run, "annotation-layers", "frozen-layout", LayersText(raster), $"layers {raster?.Layers.Count ?? 0}", w.Elapsed.TotalMilliseconds);
                    RecBytes(run, "flattened-pixels", "frozen-layers", Flatten(refRebuilt.Pixels, refRaster, width, height));
                    var png2 = Png(refFlat, width, height);
                    RecBytes(run, "png-file", "frozen-flat", png2, $"bytes {png2.Length}");
                    RecBytes(run, "png-decoded-pixels", "frozen-flat", Decode(png2));
                    Say($"run {run} done");
                }
                Rec(0, "ocr", "reference-text-only", refOcr.Result.Text);
            }
        }
        finally
        {
            foreach (var h in hogs) { try { h.Kill(); h.WaitForExit(5000); } catch { } h.Dispose(); }
        }
        var csv = Path.Combine(output, "determinism-runs.csv");
        var header = !File.Exists(csv);
        File.AppendAllText(csv, (header ? "label,load,fixture,run,stage,variant,hash,ms,detail\n" : "") + string.Join("\n", rows) + "\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(output, label, "probe.log"), $"started {started:O}\n" + log, new UTF8Encoding(true));
    }
}
