// 3.6.0 (M2, specs/03): what OCR is asked to read, and how the text it reads becomes a new picture.
//  - OcrLanguages: the bundled Tesseract packs, their names, and an explicit Tesseract → provider code table
//    (isl → is; chi_sim and chi_tra stay distinct), used again by translation in M3.
//  - OcrService: one recognition (or, in Automatic, a few bounded candidate runs), with an optional 2× enlargement.
//    Automatic reads once in English (with Windows' language), then (candidate 2) looks at the words it found
//    (TextLanguage) and reads again with up to three languages they point to, each with English; when the first reading
//    is weak and the words say nothing, it tries a short, fixed list of other scripts. It keeps the reading the engine
//    was most sure of and says which, and how sure, so a language can be chosen and the text read again.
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

/// <summary>What one OCR request produced. <see cref="Note"/> explains Automatic's choice; <see cref="Uncertain"/> is true
/// when Automatic's candidates were close or all weak.</summary>
internal sealed record OcrOutcome(RecognitionResult Result, string Languages, bool Automatic, bool Uncertain, string? Note)
{
    internal bool IsEmpty => !Result.Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Words).Any(w => w.Text.Any(char.IsLetterOrDigit));
}

internal sealed class OcrService : IDisposable
{
    // Automatic: a pass in English (with Windows' own language when a pack for it is installed); then the languages its
    // words point to (at most AutomaticGuesses); only when that pass is weak and the words point nowhere, a bounded list
    // of other scripts. Never more than 1 + AutomaticGuesses + AutomaticOthers.Length runs.
    internal const float GoodEnough = 75, CloseCall = 5, Weak = 60;
    internal static readonly string[] AutomaticOthers = ["rus", "chi_sim", "chi_tra", "jpn"];
    internal const int AutomaticGuesses = 3;
    // Enlarging: only selections up to this many pixels are doubled, so the engine's input stays under ~4 megapixels.
    internal const int EnlargeMaxPixels = 1_000_000;
    private readonly TextRecognizer recognizer;
    private readonly string? root;
    private readonly ManagedPolicy policy;
    internal OcrService(ManagedPolicy policy, string? root = null) { this.policy = policy; this.root = root; recognizer = new TextRecognizer(root); }

    internal async Task<OcrOutcome> ReadAsync(BitmapSource snapshot, string setting, bool enlarge, IProgress<string>? progress, CancellationToken token)
    {
        OcrAuthorization.Demand(policy); // Every way in is checked before anything is read (specs/04).
        if (!OcrLanguages.IsValidSetting(setting)) setting = AppSettings.AutomaticOcrLanguage;
        // Transparent parts (a freehand capture, a PNG) read as white paper, not black.
        if (Transparency.HasTransparency(snapshot)) snapshot = Transparency.Flatten(snapshot, Colors.White);
        var factor = enlarge && (long)snapshot.PixelWidth * snapshot.PixelHeight <= EnlargeMaxPixels ? 2 : 1;
        BitmapSource input = snapshot;
        if (factor > 1) { var t = new TransformedBitmap(snapshot, new ScaleTransform(factor, factor)); t.Freeze(); input = t; }
        if (setting != AppSettings.AutomaticOcrLanguage)
        {
            progress?.Report("Reading the text (" + OcrLanguages.DisplayName(setting) + ")…");
            var result = Shrink(await recognizer.RecognizeAsync(input, default, setting, token).ConfigureAwait(false), factor);
            return new(result, setting, false, false, null);
        }
        var installed = OcrLanguages.Installed(root);
        var local = OcrLanguages.CultureLanguage(installed);
        var first = local is null or "eng" ? "eng" : local + "+eng";
        var runs = new List<RecognitionResult>();
        progress?.Report("Reading the text (Automatic: " + OcrLanguages.DisplayName(first) + ")…");
        runs.Add(Shrink(await recognizer.RecognizeAsync(input, default, first, token).ConfigureAwait(false), factor));
        foreach (var guess in Guesses(OcrDocument.TextOf(runs[0]), installed, first))
        {
            token.ThrowIfCancellationRequested();
            progress?.Report("Reading the text (Automatic: trying " + OcrLanguages.DisplayName(guess) + ")…");
            runs.Add(Shrink(await recognizer.RecognizeAsync(input, default, guess, token).ConfigureAwait(false), factor));
        }
        if (Score(runs[0]) < GoodEnough && runs.Count == 1)
            foreach (var other in AutomaticOthers.Where(o => installed.Any(l => l.Code == o) && o != first))
            {
                token.ThrowIfCancellationRequested();
                progress?.Report("Reading the text (Automatic: trying " + OcrLanguages.DisplayName(other) + ")…");
                runs.Add(Shrink(await recognizer.RecognizeAsync(input, default, other, token).ConfigureAwait(false), factor));
            }
        var ranked = runs.OrderByDescending(Score).ToList();
        var best = ranked[0];
        var close = ranked.Count > 1 && Score(ranked[0]) - Score(ranked[1]) < CloseCall;
        var uncertain = close || Score(best) < Weak;
        var note = $"Automatic read this as {OcrLanguages.DisplayName(best.Languages)} ({Score(best):0}% engine confidence";
        note += runs.Count > 1 ? $", {runs.Count} languages compared)." : ").";
        if (uncertain) note += close ? $" {OcrLanguages.DisplayName(ranked[1].Languages)} scored almost as well." : " The engine was not sure of much of it.";
        note += " Automatic chooses the languages to compare from the words it finds. If the text looks wrong, choose the language and read it again.";
        return new(best, best.Languages, true, uncertain, note);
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

    private static RecognitionResult Shrink(RecognitionResult r, int factor)
    {
        if (factor == 1) return r;
        static Int32Rect S(Int32Rect b, int f) => new(b.X / f, b.Y / f, Math.Max(1, b.Width / f), Math.Max(1, b.Height / f));
        var blocks = r.Blocks.Select(b => b with
        {
            Bounds = S(b.Bounds, factor),
            Lines = b.Lines.Select(l => l with { Bounds = S(l.Bounds, factor), Words = l.Words.Select(w => w with { Bounds = S(w.Bounds, factor) }).ToList() }).ToList(),
        }).ToList();
        return r with { ImageWidth = r.ImageWidth / factor, ImageHeight = r.ImageHeight / factor, Blocks = blocks };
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
