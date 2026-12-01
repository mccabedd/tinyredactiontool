using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TinyRedaction.Core;

namespace TinyRedaction.Desktop.Translation;

// 3.6.0 (specs/03 M3): the one contract every translation provider meets. A request is plain text in blocks with stable
// IDs (no pictures, file names, positions or project data), a source language ("auto" or a code) and a target. A
// result has exactly the request's block IDs, each translated or failed with the original kept, and the detected
// language when the provider says. Nothing a provider returns is ever run or rendered as anything but plain text.
internal sealed record TranslationBlock(string Id, string Text);
internal sealed record TranslationRequest(IReadOnlyList<TranslationBlock> Blocks, string Source, string Target);
internal enum BlockStatus { Translated, Failed }
internal sealed record TranslatedBlock(string Id, string Original, string? Text, BlockStatus Status, string? Error = null);
internal sealed record TranslationResult(IReadOnlyList<TranslatedBlock> Blocks, string? DetectedLanguage, string Provider)
{
    public bool Complete => Blocks.All(b => b.Status == BlockStatus.Translated);
    public int TranslatedCount => Blocks.Count(b => b.Status == BlockStatus.Translated);
    public static TranslationResult AllFailed(TranslationRequest request, string provider, string error) =>
        new([.. request.Blocks.Select(b => new TranslatedBlock(b.Id, b.Text, null, BlockStatus.Failed, error))], null, provider);
}
/// <summary>A failure the user can read: never the text being translated, a key or a server's own message.</summary>
internal sealed class TranslationException(string message, bool retry = false) : Exception(message)
{
    public bool Retry { get; } = retry;
}

internal interface ITranslationProvider : IDisposable
{
    string Id { get; }
    string Name { get; }
    bool UsesNetwork { get; }
    /// <summary>Where the text goes (shown to the user before it is sent); null for offline.</summary>
    Uri? Endpoint { get; }
    Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken token);
}

internal static class TranslationRules
{
    public const int MaxBlocks = 500, MaxBlockChars = 5000, MaxTotalChars = 50_000;
    private static readonly Regex IdPattern = new(@"\A[A-Za-z0-9_-]{1,32}\z", RegexOptions.CultureInvariant);

    /// <summary>Plain Unicode text: no lone surrogates, no control characters other than tab and new line.</summary>
    public static bool IsCleanText(string? text, int max)
    {
        if (text == null || text.Length > max) return false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c)) { if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1])) return false; i++; continue; }
            if (char.IsLowSurrogate(c)) return false;
            if (c is '\n' or '\t') continue;
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category is UnicodeCategory.Control or UnicodeCategory.OtherNotAssigned) return false;
            if (c is '\u2028' or '\u2029' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')) return false; // Line separators and bidi overrides.
        }
        return true;
    }
    /// <summary>Text as TRT sends it: Windows line endings made plain, other control characters refused.</summary>
    public static string Clean(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    public static void Validate(TranslationRequest request)
    {
        if (request.Blocks.Count is 0 or > MaxBlocks) throw new TranslationException($"TRT translates 1 to {MaxBlocks} pieces of text at a time.");
        if (!TranslationLanguages.IsSource(request.Source) || !TranslationLanguages.IsTarget(request.Target)) throw new TranslationException("Choose the languages to translate from and to.");
        if (request.Source == request.Target) throw new TranslationException("The text is already in the language to translate to.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var total = 0;
        foreach (var block in request.Blocks)
        {
            if (!IdPattern.IsMatch(block.Id) || !ids.Add(block.Id)) throw new TranslationException("A piece of text has no proper name, so nothing was sent.");
            if (!IsCleanText(block.Text, MaxBlockChars) || string.IsNullOrWhiteSpace(block.Text)) throw new TranslationException($"Each piece of text must be 1 to {MaxBlockChars:N0} ordinary characters, so nothing was sent.");
            total += block.Text.Length;
        }
        if (total > MaxTotalChars) throw new TranslationException($"TRT sends at most {MaxTotalChars:N0} characters at a time, so nothing was sent.");
    }
    /// <summary>The longest translation TRT accepts for a piece of text: generous, but bounded.</summary>
    public static int MaxReply(string original) => Math.Min(MaxBlockChars * 4, original.Length * 4 + 200);

    // A provider's answer, checked against the request: the same IDs in the same order, plain text of a sane length.
    // Anything else and every block keeps its original text, marked failed.
    public static TranslationResult Check(TranslationRequest request, TranslationResult result)
    {
        if (result.Blocks.Count != request.Blocks.Count) return TranslationResult.AllFailed(request, result.Provider, "The translation didn't match the text sent, so none of it was used.");
        var blocks = new List<TranslatedBlock>();
        for (var i = 0; i < request.Blocks.Count; i++)
        {
            var asked = request.Blocks[i]; var got = result.Blocks[i];
            if (got.Id != asked.Id) return TranslationResult.AllFailed(request, result.Provider, "The translation didn't match the text sent, so none of it was used.");
            if (got.Status == BlockStatus.Translated && (!IsCleanText(got.Text, MaxReply(asked.Text)) || string.IsNullOrWhiteSpace(got.Text)))
                blocks.Add(new(asked.Id, asked.Text, null, BlockStatus.Failed, "The translation of this text wasn't plain text of a sensible length, so it wasn't used."));
            else if (got.Status != BlockStatus.Translated) blocks.Add(got with { Original = asked.Text, Text = null });
            // 3.6.1 DEF-14: numbers, dates, codes and addresses come back exactly as they were, or the piece isn't used.
            else if (Invariants.Keep(asked.Text, got.Text!) is { } exact) blocks.Add(got with { Original = asked.Text, Text = exact });
            else blocks.Add(new(asked.Id, asked.Text, null, BlockStatus.Failed, Invariants.Error));
        }
        var detected = result.DetectedLanguage is { Length: > 0 and <= 16 } d && Regex.IsMatch(d, @"\A[A-Za-z-]+\z") ? d : null;
        return new(blocks, detected, result.Provider);
    }
}

// The languages TRT offers for translation: the 17 its OCR reads. Codes are TRT's own (BCP 47 style); each provider maps
// them to its own and says which it can do. A language a provider can't do is shown as unavailable, never swapped.
internal static class TranslationLanguages
{
    public const string Automatic = "auto";
    public static readonly (string Code, string Name)[] All =
    [
        ("en", "English"), ("is", "Icelandic"), ("da", "Danish"), ("nl", "Dutch"), ("fi", "Finnish"), ("fr", "French"), ("de", "German"),
        ("it", "Italian"), ("no", "Norwegian"), ("pl", "Polish"), ("pt", "Portuguese"), ("ru", "Russian"), ("es", "Spanish"), ("sv", "Swedish"),
        ("zh-Hans", "Chinese (Simplified)"), ("zh-Hant", "Chinese (Traditional)"), ("ja", "Japanese"),
    ];
    public static string Name(string code) => code == Automatic ? "Automatic" : All.FirstOrDefault(l => l.Code == code).Name ?? code;
    public static bool IsTarget(string? code) => All.Any(l => l.Code == code);
    public static bool IsSource(string? code) => code == Automatic || IsTarget(code);
    /// <summary>The language the text itself is in (Ocr.TextLanguage), or null when its words don't say clearly.</summary>
    public static string? FromText(string text) => Ocr.TextLanguage.Identify(text) is { } code && Ocr.OcrLanguages.Find(code)?.ProviderCode is { } p && IsTarget(p) ? p : null;
    /// <summary>The language of the text when it was read with one clearly ahead on its letter sequences, or null.</summary>
    public static string? FromStatistics(string text) => Ocr.TextLanguage.Statistics(text) is { Clear: true } e && Ocr.OcrLanguages.Find(e.Code)?.ProviderCode is { } p && IsTarget(p) ? p : null;

    /// <summary>3.6.1 DEF-05: the language to translate from, and whether TRT is sure of it. A language the user chose
    /// (for translation, or for reading the text) is sure. Under Automatic, the words (TextLanguage.Identify) and the
    /// letter statistics (TextLanguage.Statistics) decide when they agree, or when only one of them says; the languages
    /// Automatic OCR read the text with come next. When nothing says, an online service is left to tell for itself
    /// ("auto", not uncertain: the service reports what it found); offline, the reading's language is used but marked
    /// uncertain, so the user is asked rather than told the text is already in the language to translate to.</summary>
    public static (string Source, bool Uncertain) Resolve(string setting, string text, Ocr.OcrOutcome? ocr, bool online)
    {
        if (setting != Automatic) return (setting, false);
        var words = FromText(text); var letters = FromStatistics(text);
        if (words != null && (letters == null || letters == words)) return (words, false);
        if (letters != null && words == null) return (letters, false);
        if (words != null) return (words, true); // The two disagree: the words, but asked.
        var read = FromOcr(ocr?.Languages);
        if (ocr is { Automatic: false } && read != null) return (read, false); // The user chose the OCR language.
        // Automatic OCR's choice: sure only when it named a language other than English with no doubt of its own (the
        // English reading is the starting point, not evidence that the text is English).
        if (read != null && read != "en" && ocr is { Uncertain: false }) return (read, false);
        if (online) return (Automatic, false);
        return read != null ? (read, true) : (Automatic, true);
    }

    /// <summary>The translation language of an OCR language setting ("isl", "isl+eng"): the first one, if TRT knows it.</summary>
    public static string? FromOcr(string? ocr)
    {
        var first = (ocr ?? "").Split('+')[0];
        return Ocr.OcrLanguages.All.FirstOrDefault(l => l.Code == first)?.ProviderCode is { } code && IsTarget(code) ? code : null;
    }
}

// specs/04: policy decides before anything is translated, at the service and not only by greying out buttons.
internal static class TranslationAuthorization
{
    public const string Blocked = "Your organisation's policy turns off translation.";
    public const string OnlineBlocked = "Your organisation's policy turns off online translation, so text can't be sent to a translation service. Offline translation on this PC may still be allowed.";
    public const string NetworkOff = "Online translation is off. Turn it on in Settings › Translation, or choose offline translation.";
    public const string DownloadsBlocked = "Your organisation's policy stops TRT downloading translation models.";
    public static bool Allowed(ManagedPolicy policy) => !policy.DisableTranslation;
    public static bool OnlineAllowed(ManagedPolicy policy, AppSettings settings) => !policy.DisableTranslation && !policy.DisableOnlineTranslation && settings.TranslationNetworkEnabled;
    /// <summary>Throws unless this provider may be used now. Network providers, a local (loopback) server included, need
    /// online translation allowed by policy and turned on by the user.</summary>
    public static void Demand(ManagedPolicy policy, AppSettings settings, ITranslationProvider provider)
    {
        if (policy.DisableTranslation) throw new UnauthorizedAccessException(Blocked);
        if (!provider.UsesNetwork) return;
        if (policy.DisableOnlineTranslation) throw new UnauthorizedAccessException(OnlineBlocked);
        if (!settings.TranslationNetworkEnabled) throw new UnauthorizedAccessException(NetworkOff);
    }
    public static void DemandDownload(ManagedPolicy policy) { if (policy.DisableExternalModelDownloads) throw new UnauthorizedAccessException(DownloadsBlocked); }
    /// <summary>Whether a translation is copied to the clipboard: the setting, unless policy stops automatic copying of
    /// text read by OCR (specs/04: read conservatively, that covers its translation too).</summary>
    public static bool CopiesText(ManagedPolicy policy, AppSettings settings) => settings.TranslationCopyText && !policy.DisableAutomaticOcrClipboard;
}

internal static class TranslationText
{
    /// <summary>The text of a result as it is copied: each block's translation, or its original when it failed.</summary>
    public static string Join(TranslationResult result) => string.Join("\n\n", result.Blocks.Select(b => b.Text ?? b.Original));
    public static string Plural(int n, string one) => n == 1 ? $"1 {one}" : $"{n} {one}s";
    internal static readonly UTF8Encoding Utf8 = new(false, true);
}
