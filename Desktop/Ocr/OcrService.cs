// 3.6.0 (M2, specs/03): what OCR is asked to read, and how the text it reads becomes a new picture.
//  - OcrLanguages: the bundled Tesseract packs, their names, and an explicit Tesseract → provider code table
//    (isl → is; chi_sim and chi_tra stay distinct), used again by translation in M3.
//  - OcrService: one recognition (or, in Automatic, a few bounded candidate runs), with an optional 2× enlargement.
//    Automatic reads once in English (with Windows' language), then (candidate 2) looks at the words it found
//    (TextLanguage) and reads again with up to three languages they point to, each with English; when the first reading
//    is weak, a few lines are read once per script (3.6.1 DEF-04) and a non-Latin script is read with its own pack;
//    Latin readings are compared by the engine's confidence, never readings in different scripts. It says which, and how
//    sure, so a language can be chosen and the text read again.
//  - OcrDocument: the text read as editable 12-point black text annotations on a white canvas.
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;

namespace TinyRedaction.Desktop.Ocr;

internal static class OcrLanguages
{
    internal sealed record Language(string Code, string Name, string ProviderCode);
    // Order: as shown in Settings › OCR and the confirmation bar's list.
    internal static readonly Language[] All =
    [
        new("eng", "English", "en"), new("isl", "Icelandic", "is"), new("dan", "Danish", "da"), new("nld", "Dutch", "nl"),
        new("fin", "Finnish", "fi"), new("fra", "French", "fr"), new("deu", "German", "de"), new("ita", "Italian", "it"),
        new("nor", "Norwegian", "no"), new("pol", "Polish", "pl"), new("por", "Portuguese", "pt"), new("rus", "Russian", "ru"),
        new("spa", "Spanish", "es"), new("swe", "Swedish", "sv"), new("chi_sim", "Chinese (Simplified)", "zh-Hans"),
        new("chi_tra", "Chinese (Traditional)", "zh-Hant"), new("jpn", "Japanese", "ja"),
    ];
    internal const int MaxCombined = 3;
    internal static Language? Find(string code) => All.FirstOrDefault(l => l.Code == code);
    internal static string ProviderCode(string tesseractCode) => Find(tesseractCode)?.ProviderCode ?? throw new ArgumentException("Unknown OCR language: " + tesseractCode);
    /// <summary>"auto", or 1–3 distinct known codes joined with '+'.</summary>
    internal static bool IsValidSetting(string? setting)
    {
        if (setting == AppSettings.AutomaticOcrLanguage) return true;
        if (string.IsNullOrEmpty(setting)) return false;
        var codes = setting.Split('+');
        return codes.Length <= MaxCombined && codes.All(c => Find(c) != null) && codes.Distinct().Count() == codes.Length;
    }
    internal static string DisplayName(string setting) => setting == AppSettings.AutomaticOcrLanguage ? "Automatic"
        : string.Join(" + ", setting.Split('+').Select(c => Find(c)?.Name ?? c));
    /// <summary>The bundled packs TRT knows, in display order.</summary>
    internal static IReadOnlyList<Language> Installed(string? root = null)
    {
        var present = OcrRuntime.InstalledLanguages(root).ToHashSet();
        return All.Where(l => present.Contains(l.Code)).ToList();
    }
    /// <summary>The choices offered: Automatic, then each installed language, then "Windows language + English" when that differs.</summary>
    internal static IReadOnlyList<(string Setting, string Name)> Choices(string? root = null)
    {
        var list = new List<(string, string)> { (AppSettings.AutomaticOcrLanguage, "Automatic") };
        var installed = Installed(root);
        if (CultureLanguage(installed) is { } local && local != "eng") list.Add((local + "+eng", DisplayName(local + "+eng")));
        list.AddRange(installed.Select(l => (l.Code, l.Name)));
        return list;
    }
    /// <summary>The installed pack for Windows' display language, if there is one.</summary>
    internal static string? CultureLanguage(IReadOnlyList<Language> installed)
    {
        var two = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        if (two is "nb" or "nn") two = "no";
        if (two == "zh") return CultureInfo.CurrentUICulture.Name.Contains("Hant", StringComparison.Ordinal) || CultureInfo.CurrentUICulture.Name is "zh-TW" or "zh-HK" or "zh-MO" ? Has("chi_tra") : Has("chi_sim");
        return installed.FirstOrDefault(l => l.ProviderCode == two)?.Code;
        string? Has(string code) => installed.Any(l => l.Code == code) ? code : null;
    }
}

/// <summary>The one place OCR is allowed or refused by managed policy (specs/04): every way into OCR (the editor tool,
/// the capture bar, the service itself) asks here before anything is captured or read.</summary>
internal static class OcrAuthorization
{
    internal const string Blocked = "Your organisation's policy turns off OCR (reading text from pictures).";
    internal static bool Allowed(ManagedPolicy policy) => !policy.DisableOcr;
    internal static void Demand(ManagedPolicy policy) { if (policy.DisableOcr) throw new UnauthorizedAccessException(Blocked); }
    /// <summary>Whether the text read is put on the clipboard: the setting, unless policy turns it off.</summary>
    internal static bool CopiesText(ManagedPolicy policy, AppSettings settings) => settings.OcrCopyText && !policy.DisableAutomaticOcrClipboard;
}

/// <summary>Grab & Translate quality, Stage B: how the engine is given the picture. <see cref="Prepare"/>: see
/// <see cref="OcrPrepare"/>. <see cref="Rescue"/>: after the page is read, areas that look like a line of text but where
/// no word was read (light text on a coloured button) are read again on their own (<see cref="OcrPreprocess.Uncovered"/>).
/// In Automatic, the language the first reading's words point to wins a close call (<see cref="OcrService.PointedMargin"/>).
/// Plain OCR passes none and reads exactly as before; Grab & Translate passes <see cref="GrabTranslate"/>.</summary>
internal sealed record OcrRefinement(OcrPrepare Prepare, bool Rescue)
{
    internal static readonly OcrRefinement GrabTranslate = new(OcrPrepare.Luminance, true);
    /// <summary>3.6.1 Stage 9: plain OCR of a mostly dark picture (a dark interface) is given the picture as Grab &amp;
    /// Translate gives it, grey, as dark text on light paper and enlarged, but with no second look. Measured on the dark
    /// fixtures (05, 07 and H01) it reads far better; a light picture is read exactly as before.</summary>
    internal static readonly OcrRefinement PlainDark = new(OcrPrepare.Luminance, false);
}

/// <summary>What one OCR request produced. <see cref="Note"/> explains Automatic's choice; <see cref="Uncertain"/> is true
/// when Automatic's candidates were close or all weak.</summary>
internal sealed record OcrOutcome(RecognitionResult Result, string Languages, bool Automatic, bool Uncertain, string? Note)
{
    internal bool IsEmpty => !Result.Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Words).Any(w => w.Text.Any(char.IsLetterOrDigit));
}

/// <summary>Stage B, what the engine is given: None (the picture, as plain OCR always did); Luminance (grey, inverted
/// when the picture is mostly dark, enlarged smoothly); Polarity (grey, inverted area by area); Ink (each pixel's
/// difference from the colour round it). Measured on the fixtures (docs/GRAB-TRANSLATE-QUALITY-RESULTS.md), Luminance
/// reads best; the others stay for the diagnostic's comparisons.</summary>
internal enum OcrPrepare { None, Luminance, Polarity, Ink }

internal sealed class OcrService : IDisposable
{
    // Automatic: a pass in English (with Windows' own language when a pack for it is installed); then the languages its
    // words point to (at most AutomaticGuesses); when no reading is good, the script probe (3.6.1 DEF-04) and, for a
    // non-Latin script, one reading with its pack instead. Never more than 2 + AutomaticGuesses full readings.
    internal const float GoodEnough = 75, CloseCall = 5, Weak = 60;
    // Refined (Stage B): the language the words point to keeps the reading unless another is this much surer.
    internal const float PointedMargin = 10;
    // 3.6.1 DEF-04: when no language is clearly ahead on the letter evidence, those within this of the best are all read.
    internal const double CloseMargin = TextLanguage.CloseMargin;
    internal const int AutomaticGuesses = 3;
    // Enlarging: only selections up to this many pixels are doubled, so the engine's input stays under ~4 megapixels.
    internal const int EnlargeMaxPixels = 1_000_000;
    // Refined: pictures up to this many pixels are enlarged (3x when small, else 2x; grey, so the engine's input stays
    // about the size of plain OCR's), so text reaches the size the engine reads best.
    internal const int RefinedEnlargeMaxPixels = 1_600_000, RefinedTripleMaxPixels = 400_000;
    // An area no word covered is taken as text only when the engine is this sure of what it read there.
    internal const float RescueSure = 70;
    internal static int RescueTried, RescueFound; // Diagnostics only.
    private readonly TextRecognizer recognizer;
    private readonly string? root;
    private readonly ManagedPolicy policy;
    internal OcrService(ManagedPolicy policy, string? root = null) { this.policy = policy; this.root = root; recognizer = new TextRecognizer(root); }

    internal async Task<OcrOutcome> ReadAsync(BitmapSource snapshot, string setting, bool enlarge, IProgress<string>? progress, CancellationToken token, OcrRefinement? refinement = null)
    {
        OcrAuthorization.Demand(policy); // Every way in is checked before anything is read (specs/04).
        if (!OcrLanguages.IsValidSetting(setting)) setting = AppSettings.AutomaticOcrLanguage;
        // Transparent parts (a freehand capture, a PNG) read as white paper, not black.
        if (Transparency.HasTransparency(snapshot)) snapshot = Transparency.Flatten(snapshot, Colors.White);
        var area = (long)snapshot.PixelWidth * snapshot.PixelHeight;
        byte[]? original = null;
        if (refinement is null)
        {
            var bgra = OcrPreprocess.Bgra(snapshot);
            if (OcrPreprocess.MostlyDark(bgra)) { refinement = OcrRefinement.PlainDark; original = bgra; }
        }
        else original = OcrPreprocess.Bgra(snapshot);
        var prepare = refinement?.Prepare ?? OcrPrepare.None;
        double factor;
        BitmapSource input = snapshot;
        if (prepare == OcrPrepare.None)
        {
            factor = enlarge && area <= EnlargeMaxPixels ? 2 : 1;
            if (factor > 1) { var t = new TransformedBitmap(snapshot, new ScaleTransform(factor, factor)); t.Freeze(); input = t; }
        }
        else
        {
            factor = !enlarge ? 1 : area <= RefinedTripleMaxPixels ? 3 : area <= RefinedEnlargeMaxPixels ? 2 : 1;
            var grey = prepare switch
            {
                OcrPrepare.Ink => OcrPreprocess.Page(original!, snapshot.PixelWidth, snapshot.PixelHeight),
                OcrPrepare.Polarity => OcrPreprocess.Polarity(original!, snapshot.PixelWidth, snapshot.PixelHeight),
                _ => OcrPreprocess.Luminance(original!, snapshot.PixelWidth, snapshot.PixelHeight),
            };
            input = OcrPreprocess.ToBitmap(OcrPreprocess.Scale(grey, factor));
        }
        async Task<RecognitionResult> Finish(RecognitionResult r) => refinement is { Rescue: true }
            ? await Rescue(r, original!, snapshot.PixelWidth, snapshot.PixelHeight, progress, token).ConfigureAwait(false) : r;
        if (setting != AppSettings.AutomaticOcrLanguage)
        {
            progress?.Report("Reading the text (" + OcrLanguages.DisplayName(setting) + ")…");
            var result = await Finish(Shrink(await recognizer.RecognizeAsync(input, default, setting, token).ConfigureAwait(false), factor)).ConfigureAwait(false);
            return new(result, setting, false, false, null);
        }
        var installed = OcrLanguages.Installed(root);
        var local = OcrLanguages.CultureLanguage(installed);
        var first = local is null or "eng" ? "eng" : local + "+eng";
        var runs = new List<RecognitionResult>();
        progress?.Report("Reading the text (Automatic: " + OcrLanguages.DisplayName(first) + ")…");
        runs.Add(Shrink(await recognizer.RecognizeAsync(input, default, first, token).ConfigureAwait(false), factor));
        // 3.6.1 DEF-04 (after review): the first reading's letter sequences are compared with each Latin-script language's
        // profile (TextLanguage.Statistics), whatever the engine's confidence: a confident English reading of German is
        // still German. One language clearly ahead: one reading with its pack. Several close: each of them (at most
        // AutomaticGuesses). Too little text for the profiles: the common words, as before. Text like none of them
        // (another script read as Latin letters): no Latin reading, the script probe below.
        var firstText = OcrDocument.TextOf(runs[0]);
        var stats = TextLanguage.Statistics(firstText);
        bool Installed(string code) => installed.Any(l => l.Code == code);
        string? language = null; // The language the statistics clearly point to.
        IReadOnlyList<string> tries;
        if (stats is { Foreign: true }) tries = [];
        else if (stats is { Enough: true })
        {
            var near = stats.Ranked.Where(r => Installed(r.Code) && stats.Best - r.Score < (stats.Clear ? 1e-9 : CloseMargin)).Take(AutomaticGuesses).ToList();
            if (stats.Clear && near.Count == 1) language = near[0].Code;
            tries = near.Where(r => r.Code != "eng").Select(r => r.Code + "+eng").Where(t => t != first).ToList();
        }
        else tries = Guesses(firstText, installed, first);
        // 3.6.1 DEF-04: when no reading is good, a few lines are read once with one pack per script and the script is
        // decided from the letters found, whether or not the words pointed to a language. A non-Latin script is then read
        // with its own pack only: readings in different scripts are never ranked by the engine's confidence. Measured on
        // drawn text: English readings of Russian, Japanese and Chinese score -9.7 to -8.9 against the Latin profiles
        // (genuine Latin text -8.6 to -8.0), so the statistics alone cannot tell another script; the engine's confidence
        // in the first reading decides whether the probe goes before the Latin readings (weak first reading and no
        // clear Latin language) or only after them (no reading good).
        var probed = false;
        async Task<OcrOutcome?> Probe()
        {
            probed = true;
            token.ThrowIfCancellationRequested();
            progress?.Report("Reading the text (Automatic: checking the script)…");
            original ??= OcrPreprocess.Bgra(snapshot);
            if (await ProbeScript(original, snapshot.PixelWidth, snapshot.PixelHeight, installed, token).ConfigureAwait(false) is not { } probe) return null;
            token.ThrowIfCancellationRequested();
            progress?.Report("Reading the text (Automatic: " + OcrLanguages.DisplayName(probe.Code) + ")…");
            var read = await Finish(Shrink(await recognizer.RecognizeAsync(input, default, probe.Code, token).ConfigureAwait(false), factor)).ConfigureAwait(false);
            var weak = Score(read) < Weak;
            var said = $"Automatic found {probe.Script} text and read it as {OcrLanguages.DisplayName(probe.Code)} ({Score(read):0}% engine confidence).";
            if (probe.Runner is { } runner) said += $" {OcrLanguages.DisplayName(runner)} scored almost as well.";
            else if (weak) said += " The engine was not sure of much of it.";
            said += " If the text looks wrong, choose the language and read it again.";
            return new(read, probe.Code, true, weak || probe.Runner is not null, said);
        }
        if (Score(runs[0]) < GoodEnough && stats is not { Clear: true } && await Probe().ConfigureAwait(false) is { } early) return early;
        foreach (var guess in tries)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report("Reading the text (Automatic: trying " + OcrLanguages.DisplayName(guess) + ")…");
            runs.Add(Shrink(await recognizer.RecognizeAsync(input, default, guess, token).ConfigureAwait(false), factor));
        }
        if (!probed && (runs.Max(Score) < GoodEnough || stats is null or { Foreign: true }) && await Probe().ConfigureAwait(false) is { } late) return late;
        // Here the text is Latin (clear, or the probe said so): all these readings are Latin.
        var ranked = runs.OrderByDescending(Score).ToList();
        // The language the letter statistics clearly point to keeps its reading unless another is PointedMargin surer: the
        // engine's confidence says how well a pack read the letters, not which language they are in.
        var pointed = language is null ? null
            : runs.FirstOrDefault(r => r.Languages == language + "+eng") ?? (language == "eng" || first.StartsWith(language + "+", StringComparison.Ordinal) ? runs[0] : null);
        // Refined (Stage B), short text only: the first word guess (Norwegian must not beat Icelandic on a few points).
        if (pointed is null && stats is not { Enough: true } && refinement is not null && runs.Count >= 2) pointed = runs[1];
        if (pointed is not null && ranked[0] != pointed && Score(ranked[0]) - Score(pointed) < PointedMargin)
            ranked = [pointed, .. ranked.Where(r => r != pointed)];
        var best = await Finish(ranked[0]).ConfigureAwait(false);
        // Two readings the engine was almost equally sure of: uncertain only when the letters did not settle the language
        // (a German reading with German + English is not made doubtful by English alone scoring nearly as well).
        var close = ranked.Count > 1 && Math.Abs(Score(ranked[0]) - Score(ranked[1])) < CloseCall && !(language is not null && ranked[0] == pointed);
        // Several languages were close on the letter evidence: said, whichever the engine preferred.
        var ambiguous = language is null && stats is { Enough: true, Foreign: false } && tries.Count > 0;
        var little = stats is not { Enough: true } && TextLanguage.Identify(firstText) is null;
        var uncertain = close || ambiguous || little || Score(ranked[0]) < Weak;
        var note = $"Automatic read this as {OcrLanguages.DisplayName(best.Languages)} ({Score(ranked[0]):0}% engine confidence";
        note += runs.Count > 1 ? $", {runs.Count} languages compared)." : ").";
        if (ambiguous && ranked.Count > 1) note += $" The words could also be {OcrLanguages.DisplayName(ranked[1].Languages)}.";
        else if (close) note += $" {OcrLanguages.DisplayName(ranked[1].Languages)} scored almost as well.";
        if (little) note += " There was too little text to tell the language for certain.";
        else if (Score(ranked[0]) < Weak) note += " The engine was not sure of much of it.";
        note += " Automatic chooses the languages to compare from the words it finds. If the text looks wrong, choose the language and read it again.";
        return new(best, best.Languages, true, uncertain, note);
    }

    // 3.6.1 DEF-04: the script probe. ProbeLines lines (or, when none is found, the whole picture) are read once with
    // English and one pack for each other script (Cyrillic, Chinese, Japanese) that is installed; never every language.
    internal const int ProbeLines = 4;
    internal static readonly string[] ScriptPacks = ["rus", "chi_sim", "jpn"];
    internal enum Script { Latin, Cyrillic, Japanese, Chinese }

    /// <summary>The script of the words read, from their letters: whichever of Latin, Cyrillic and Han with Kana has the
    /// most letters (Latin on a tie); Japanese when at least a tenth of the Han and Kana letters are Kana. Null when there
    /// are no letters.</summary>
    internal static Script? ScriptOf(IEnumerable<string> words)
    {
        int latin = 0, cyrillic = 0, han = 0, kana = 0;
        foreach (var c in words.SelectMany(w => w))
        {
            if (!char.IsLetter(c)) continue;
            if (c is >= 'Ѐ' and <= 'ӿ') cyrillic++;
            else if (c is >= '぀' and <= 'ヿ') kana++;
            else if (c is >= '一' and <= '鿿') han++;
            else latin++;
        }
        if (latin + cyrillic + han + kana == 0) return null;
        if (cyrillic > latin && cyrillic > han + kana) return Script.Cyrillic;
        if (han + kana > latin && han + kana > cyrillic) return kana >= 2 && kana * 10 >= han + kana ? Script.Japanese : Script.Chinese;
        return Script.Latin;
    }

    /// <summary>The pack a non-Latin script is read with, if it is installed. Chinese is Simplified or Traditional by
    /// which of the two packs the engine is surer of on the same lines (a comparison within one script); Runner is the
    /// other when it scored within <see cref="CloseCall"/>. Null for Latin text, or when the script's pack is missing.</summary>
    private async Task<(string Code, string Script, string? Runner)?> ProbeScript(byte[] bgra, int width, int height, IReadOnlyList<OcrLanguages.Language> installed, CancellationToken token)
    {
        bool Has(string code) => installed.Any(l => l.Code == code);
        var packs = ScriptPacks.Where(Has).ToList();
        if (packs.Count == 0) return null;
        var lines = new List<BitmapSource>();
        foreach (var area in OcrPreprocess.Uncovered(OcrPreprocess.Page(bgra, width, height), []))
        {
            if (lines.Count == ProbeLines) break;
            if (OcrPreprocess.Line(bgra, width, height, area, out _, out _) is { } grey) lines.Add(OcrPreprocess.ToBitmap(grey));
        }
        async Task<(List<string> Words, float Score)> Read(string pack)
        {
            static IEnumerable<string> Words(RecognitionResult r) => r.Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Words).Select(w => w.Text);
            if (lines.Count == 0)
            {
                var whole = await recognizer.RecognizeAsync(OcrPreprocess.ToBitmap(OcrPreprocess.Luminance(bgra, width, height)), default, pack, token).ConfigureAwait(false);
                return (Words(whole).ToList(), Score(whole));
            }
            var words = new List<string>(); var scores = new List<float>();
            foreach (var line in lines)
            {
                token.ThrowIfCancellationRequested();
                var r = await recognizer.RecognizeAsync(line, default, pack, Tesseract.PageSegMode.SingleLine, token).ConfigureAwait(false);
                words.AddRange(Words(r)); scores.Add(Score(r));
            }
            return (words, scores.Average());
        }
        var script = ScriptOf((await Read(string.Join('+', packs.Prepend("eng"))).ConfigureAwait(false)).Words);
        switch (script)
        {
            case Script.Cyrillic: return Has("rus") ? ("rus", "Cyrillic", null) : null;
            case Script.Japanese: return Has("jpn") ? ("jpn", "Japanese", null) : null;
            case Script.Chinese:
                if (!Has("chi_sim") || !Has("chi_tra")) return Has("chi_sim") ? ("chi_sim", "Chinese", null) : Has("chi_tra") ? ("chi_tra", "Chinese", null) : null;
                // Traditional first, so the more common Simplified is still loaded when it is chosen.
                var traditional = (await Read("chi_tra").ConfigureAwait(false)).Score;
                var simplified = (await Read("chi_sim").ConfigureAwait(false)).Score;
                var (code, runner) = traditional > simplified ? ("chi_tra", "chi_sim") : ("chi_sim", "chi_tra");
                return (code, "Chinese", Math.Abs(traditional - simplified) < CloseCall ? runner : null);
            default: return null;
        }
    }

    /// <summary>The readings worth trying after the first: the languages the first reading's words point to (each with
    /// English, which web pages and programs mix in), best first, installed, and not the first reading again.</summary>
    internal static IReadOnlyList<string> Guesses(string firstText, IReadOnlyList<OcrLanguages.Language> installed, string first)
    {
        if (TextLanguage.Weigh(firstText) is not { } weighed || weighed.Score < 2) return [];
        return weighed.Ranked.Where(r => r.Score >= 2 && r.Score * 2 >= weighed.Score && r.Code != "eng" && installed.Any(l => l.Code == r.Code))
            .Select(r => r.Code + "+eng").Where(s => s != first).Take(AutomaticGuesses).ToList();
    }

    /// <summary>The engine's mean confidence, 0 when it read nothing.</summary>
    internal static float Score(RecognitionResult r) => r.Blocks.Count == 0 ? 0 : r.MeanConfidence ?? 0;

    /// <summary>Stage B: text the page reading missed. Areas of ink against the colour round them (<see
    /// cref="OcrPreprocess.Page"/>) shaped like a line of text that no word covers are each read as one line (<see
    /// cref="OcrPreprocess.Line"/>); what the engine is sure of, and that doesn't repeat a word already read, is added as
    /// a block of its own. The words already read are not changed.</summary>
    private async Task<RecognitionResult> Rescue(RecognitionResult first, byte[] bgra, int width, int height, IProgress<string>? progress, CancellationToken token)
    {
        var covered = first.Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Words).Select(w => w.Bounds).ToList();
        var areas = OcrPreprocess.Uncovered(OcrPreprocess.Page(bgra, width, height), covered);
        if (areas.Count == 0) return first;
        progress?.Report("Looking for text the first reading missed…");
        RescueTried += areas.Count;
        var blocks = first.Blocks.ToList();
        static bool Overlaps(Int32Rect a, Int32Rect b) => a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
        foreach (var area in areas)
        {
            token.ThrowIfCancellationRequested();
            var found = (await ReadLine(area, first.Languages, bgra, width, height, token).ConfigureAwait(false))
                .Where(w => !covered.Any(c => Overlaps(c, w.Bounds))).ToList();
            if (found.Count == 0 || found.Average(w => w.Confidence ?? 0) < RescueSure || !found.Any(w => w.Text.Count(char.IsLetterOrDigit) >= 2)) continue;
            RescueFound++;
            covered.AddRange(found.Select(w => w.Bounds));
            var bounds = Union(found.Select(w => w.Bounds));
            var lineId = blocks.SelectMany(b => b.Lines).Select(l => l.Id).DefaultIfEmpty(-1).Max() + 1;
            blocks.Add(new RecognizedBlock(blocks.Count == 0 ? 0 : blocks.Max(b => b.Id) + 1, blocks.Count, bounds,
                [new RecognizedLine(lineId, string.Join(' ', found.Select(w => w.Text)), bounds, found, true)]));
        }
        if (blocks.Count == first.Blocks.Count) return first;
        return first with { Blocks = blocks, Text = OcrDocument.TextOf(first with { Blocks = blocks }) };
    }

    private static Int32Rect Union(IEnumerable<Int32Rect> boxes)
    {
        int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
        foreach (var b in boxes) { left = Math.Min(left, b.X); top = Math.Min(top, b.Y); right = Math.Max(right, b.X + b.Width); bottom = Math.Max(bottom, b.Y + b.Height); }
        return new(left, top, right - left, bottom - top);
    }

    /// <summary>The words read in <paramref name="box"/> as one line, positioned in the picture.</summary>
    private async Task<List<RecognizedWord>> ReadLine(Int32Rect box, string languages, byte[] bgra, int width, int height, CancellationToken token)
    {
        if (OcrPreprocess.Line(bgra, width, height, box, out var crop, out var scale) is not { } grey) return [];
        var again = await recognizer.RecognizeAsync(OcrPreprocess.ToBitmap(grey), default, languages, Tesseract.PageSegMode.SingleLine, token).ConfigureAwait(false);
        Int32Rect Back(Int32Rect b)
        {
            int x0 = crop.X + (int)Math.Floor((b.X - OcrPreprocess.Margin) / scale), y0 = crop.Y + (int)Math.Floor((b.Y - OcrPreprocess.Margin) / scale);
            int x1 = crop.X + (int)Math.Ceiling((b.X + b.Width - OcrPreprocess.Margin) / scale), y1 = crop.Y + (int)Math.Ceiling((b.Y + b.Height - OcrPreprocess.Margin) / scale);
            x0 = Math.Clamp(x0, 0, width - 1); y0 = Math.Clamp(y0, 0, height - 1); x1 = Math.Clamp(x1, x0 + 1, width); y1 = Math.Clamp(y1, y0 + 1, height);
            return new(x0, y0, x1 - x0, y1 - y0);
        }
        return again.Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Words).Where(w => w.Text.Length > 0).Select(w => w with { Bounds = Back(w.Bounds) }).ToList();
    }

    private static RecognitionResult Shrink(RecognitionResult r, double factor)
    {
        if (factor == 1) return r;
        static Int32Rect S(Int32Rect b, double f)
        {
            int x0 = (int)Math.Floor(b.X / f), y0 = (int)Math.Floor(b.Y / f), x1 = (int)Math.Ceiling((b.X + b.Width) / f), y1 = (int)Math.Ceiling((b.Y + b.Height) / f);
            return new(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
        }
        var blocks = r.Blocks.Select(b => b with
        {
            Bounds = S(b.Bounds, factor),
            Lines = b.Lines.Select(l => l with { Bounds = S(l.Bounds, factor), Words = l.Words.Select(w => w with { Bounds = S(w.Bounds, factor) }).ToList() }).ToList(),
        }).ToList();
        return r with { ImageWidth = (int)Math.Round(r.ImageWidth / factor), ImageHeight = (int)Math.Round(r.ImageHeight / factor), Blocks = blocks };
    }

    public void Dispose() => recognizer.Dispose();
}

/// <summary>The text read, laid out as a new picture: <see cref="Width"/> × <see cref="Height"/> white, with one or
/// more text annotations stacked down it. <see cref="Uncertain"/> lists, per annotation, the character ranges of
/// words the engine was unsure of (shown highlighted while the text is unchanged; never part of the picture).</summary>
internal sealed record OcrDocument(string Text, int Width, int Height, IReadOnlyList<Annotation> Annotations, IReadOnlyDictionary<Guid, IReadOnlyList<(int Start, int Length)>> Uncertain, int UncertainWords)
{
    // 12 pt is 16 DIP (at 96 DPI, one DIP per media pixel in a new picture at 100 %).
    internal const double FontSize = 16, Margin = 32, Gap = 16, MinWrap = 160, MaxWrap = 760, WideWrap = 1400;
    internal const string FontFamily = "Segoe UI", TextColor = "#000000";
    internal const float UncertainBelow = 60;

    /// <summary>The text in reading order: lines joined by line breaks, a blank line between paragraphs and blocks.
    /// <paramref name="uncertain"/> gets the character ranges of words below <see cref="UncertainBelow"/>.</summary>
    internal static string TextOf(RecognitionResult r, List<(int Start, int Length)>? uncertain = null)
    {
        var text = new System.Text.StringBuilder();
        foreach (var block in r.Blocks.OrderBy(b => b.ReadingOrder))
        {
            var firstLine = true;
            foreach (var line in block.Lines)
            {
                if (text.Length > 0) text.Append(firstLine || line.StartsParagraph ? "\n\n" : "\n");
                firstLine = false;
                for (var i = 0; i < line.Words.Count; i++)
                {
                    if (i > 0) text.Append(' ');
                    var w = line.Words[i];
                    if (uncertain != null && w.Confidence is { } c && c < UncertainBelow) uncertain.Add((text.Length, w.Text.Length));
                    text.Append(w.Text);
                }
            }
        }
        return text.ToString();
    }

    /// <summary>Lays the text out; null when it would not fit in one picture of <see cref="NewPictureWindow.MaxSide"/>.</summary>
    internal static OcrDocument? Build(RecognitionResult r, double pixelsPerDip = 1)
    {
        var ranges = new List<(int Start, int Length)>();
        var text = TextOf(r, ranges);
        return Build(text, ranges, pixelsPerDip);
    }

    internal static OcrDocument? Build(string text, IReadOnlyList<(int Start, int Length)> ranges, double pixelsPerDip = 1)
    {
        var chunks = Split(text, Annotation.MaxTextLength);
        var typeface = new Typeface(new System.Windows.Media.FontFamily(FontFamily), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        FormattedText Measure(string s, double? wrap)
        {
            var f = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, FontSize, Brushes.Black, pixelsPerDip);
            if (wrap is { } w) { f.MaxTextWidth = w; f.Trimming = TextTrimming.None; }
            return f;
        }
        // As wide as the longest line, within MinWrap–MaxWrap; wider (WideWrap) only if that keeps a long text in one picture.
        var natural = chunks.Max(c => c.Text.Split('\n').Max(line => line.Length == 0 ? 0 : Measure(line, null).WidthIncludingTrailingWhitespace));
        foreach (var limit in new[] { MaxWrap, WideWrap })
        {
            var wrap = Math.Ceiling(Math.Clamp(natural + 2, MinWrap, limit));
            var heights = chunks.Select(c => Math.Ceiling(Measure(c.Text, wrap).Height) + 4).ToList();
            var height = Math.Ceiling(Margin * 2 + heights.Sum() + Gap * (heights.Count - 1));
            var width = Math.Ceiling(wrap + Margin * 2);
            if (height > NewPictureWindow.MaxSide) continue;
            var annotations = new List<Annotation>(); var uncertain = new Dictionary<Guid, IReadOnlyList<(int, int)>>();
            var y = Margin;
            for (var i = 0; i < chunks.Count; i++)
            {
                var a = new Annotation { Kind = AnnotationKind.Text, Text = chunks[i].Text, FontFamily = FontFamily, FontSize = FontSize, Color = TextColor, Box = new(Margin, y, wrap, heights[i]) };
                annotations.Add(a);
                var start = chunks[i].Start; var end = start + chunks[i].Text.Length;
                var mine = ranges.Where(x => x.Start >= start && x.Start + x.Length <= end).Select(x => (x.Start - start, x.Length)).ToList();
                if (mine.Count > 0) uncertain[a.Id] = mine;
                y += heights[i] + Gap;
            }
            return new(text, (int)width, (int)height, annotations, uncertain, ranges.Count);
        }
        return null;
    }

    /// <summary>Pieces of at most <paramref name="max"/> characters, broken at a blank line, else a line break, else a
    /// space; the break itself is left out (the pieces are stacked apart). Nothing else is dropped.</summary>
    internal static List<(string Text, int Start)> Split(string text, int max)
    {
        var pieces = new List<(string, int)>();
        var at = 0;
        while (text.Length - at > max)
        {
            var window = text.Substring(at, max + 1);
            int cut, skip;
            if ((cut = window.LastIndexOf("\n\n", StringComparison.Ordinal)) > 0) skip = 2;
            else if ((cut = window.LastIndexOf('\n')) > 0) skip = 1;
            else if ((cut = window.LastIndexOf(' ')) > 0) skip = 1;
            else { cut = max; skip = 0; if (char.IsHighSurrogate(text[at + cut - 1])) cut--; }
            pieces.Add((text.Substring(at, cut), at));
            at += cut + skip;
        }
        pieces.Add((text[at..], at));
        return pieces;
    }
}
