// 3.6.1 Phase 2 Stage 4 (development only): `--v361-detect-probe <out-file> <picture>...` measures what a few line crops
// read with combined packs say about a picture's script and language, and how long it takes. Not part of the suite.
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Desktop.Ocr;


internal static class V361DetectProbe
{
    internal static string Run(IEnumerable<string> pictures)
    {
        var s = new StringBuilder();
        foreach (var path in pictures)
        {
            var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.UriSource = new Uri(Path.GetFullPath(path)); image.EndInit(); image.Freeze();
            var bgra = OcrPreprocess.Bgra(image); int w = image.PixelWidth, h = image.PixelHeight;
            s.AppendLine($"== {Path.GetFileName(Path.GetDirectoryName(path))}/{Path.GetFileName(path)} {w}x{h}");
            using var rec = new TextRecognizer();
            var t = Stopwatch.StartNew();
            var areas = OcrPreprocess.Uncovered(OcrPreprocess.Page(bgra, w, h), []);
            s.AppendLine($"areas {areas.Count} in {t.ElapsedMilliseconds} ms: " + string.Join(" ", areas.Select(a => $"{a.Width}x{a.Height}")));
            foreach (var pack in (Environment.GetEnvironmentVariable("PROBE_PACKS") ?? "eng+rus+chi_sim+jpn|chi_sim|chi_tra").Split('|'))
            {
                for (var rep = 0; rep < 2; rep++)
                {
                    t.Restart(); var text = new StringBuilder(); double conf = 0; var n = 0; var load = 0.0; var votes = new Dictionary<string, double>();
                    foreach (var a in areas.Take(4))
                    {
                        if (OcrPreprocess.Line(bgra, w, h, a, out _, out _) is not { } g) continue;
                        var r = rec.RecognizeAsync(OcrPreprocess.ToBitmap(g), default, pack, Tesseract.PageSegMode.SingleLine).GetAwaiter().GetResult();
                        load += r.EngineLoad.TotalMilliseconds;
                        text.Append(r.Text.Trim()).Append(" | "); foreach (var wd in r.Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Words)) if (wd.Language is { } lg) votes[lg] = votes.GetValueOrDefault(lg) + (wd.Confidence ?? 0) / 100 * wd.Text.Count(char.IsLetter); conf += OcrService.Score(r); n++;
                    }
                    if (rep == 1) s.AppendLine($"[{pack}] {t.ElapsedMilliseconds} ms (load {load:0}) conf {(n == 0 ? 0 : conf / n):0} script {Scripts(text.ToString())} weigh {Weighed(text.ToString())} votes {string.Join(",", votes.OrderByDescending(v => v.Value).Take(4).Select(v => $"{v.Key}:{v.Value:0.#}"))}: {text}");
                    else s.AppendLine($"  first {pack}: {t.ElapsedMilliseconds} ms (load {load:0})");
                }
            }
            t.Restart();
            var full = rec.RecognizeAsync(image, default, "eng").GetAwaiter().GetResult();
            s.AppendLine($"[full eng] {t.ElapsedMilliseconds} ms conf {OcrService.Score(full):0} script {Scripts(full.Text)} weigh {Weighed(full.Text)}");
        }
        return s.ToString();
    }
    private static string Weighed(string text) => TextLanguage.Weigh(text) is { } g ? string.Join(",", g.Ranked.Take(3).Select(r => $"{r.Code}:{r.Score:0.#}")) : "-";
    private static string Scripts(string text)
    {
        int latin = 0, cyr = 0, han = 0, kana = 0;
        foreach (var c in text)
        {
            if (!char.IsLetter(c)) continue;
            if (c is >= 'Ѐ' and <= 'ӿ') cyr++; else if (c is >= '぀' and <= 'ヿ') kana++; else if (c is >= '一' and <= '鿿') han++; else if (c < 'ɏ') latin++;
        }
        return $"L{latin}/C{cyr}/H{han}/K{kana}";
    }
}
