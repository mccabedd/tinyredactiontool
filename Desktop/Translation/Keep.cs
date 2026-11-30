using System.Globalization;
using TinyRedaction.Desktop.Ocr;

namespace TinyRedaction.Desktop.Translation;

// 3.6.0 quality Stage D: pieces that are kept as they were, not translated. The owner chose "Keep Numbers, Prices and
// Names Unchanged" (on by default): a machine translation turns "299.900 kr" into "299,900 kr" or "SEK 299.9", and
// "Toyota Corolla 2022" into a sentence, and a piece already in the target language can only get worse. The rules use
// the piece's own text and the languages' common words only; nothing about any one website.
//  - Nothing to translate: every word is a number, a price, a currency, a code mixing letters and digits ("A4", "5G"),
//    an abbreviation in capitals without a vowel ("BDSM"), a single letter or a symbol.
//  - A name with a number: at most 5 words, a number among them, every other word Title Case (two at least, or one
//    with a year) or a short abbreviation, and none of them a common word: "Toyota Corolla 2022", "Hyundai Ioniq 5 2022".
//  - Already in the target language: 3 words or more, none of them a common word of the page's language or written
//    with its letters, and at least one a common word of the target and of no other language TRT knows.
// What the service gives back unchanged is kept too (TranslationKeep.Unchanged), so the picture isn't repainted for nothing.
internal static class TranslationKeep
{
    private static readonly HashSet<string> Currencies = new(StringComparer.OrdinalIgnoreCase)
    {
        "kr", "kr.", "isk", "eur", "usd", "gbp", "dkk", "nok", "sek", "chf", "pln", "jpy", "cny", "rub", "€", "$", "£", "¥",
    };
    // Common English words beyond the identification list, so "Looking for cozy studio" in an Icelandic page is seen
    // as English. Ordinary, short words only.
    private const string MoreEnglish = "looking for new free only now here help sign log home page search find sale buy sell rent room studio apartment house " +
        "car cars price contact us info news more see view all open closed today yesterday week month year day time cozy nice big small";
    private static readonly HashSet<string> English = new(MoreEnglish.Split(' '), StringComparer.Ordinal);

    /// <summary>Why a piece is kept as it was, or null when it is to be translated.</summary>
    internal static string? Reason(string text, string source, string target)
    {
        var words = Words(text);
        if (words.Count == 0) return "nothing to translate";
        if (words.All(Plain)) return "numbers, prices or codes";
        if (Name(words)) return "a name with a number";
        if (InTarget(words, source, target)) return $"already in {TranslationLanguages.Name(target)}";
        return null;
    }

    /// <summary>Whether a translation came back the same as the text (case, accents, spacing and the punctuation round it
    /// aside): "Kópavogi" back as "Kopavogi" is the same name with its accents lost, so the original is kept.</summary>
    internal static bool Unchanged(string text, string translation) =>
        string.Equals(TextLanguage.Fold(Normal(text)), TextLanguage.Fold(Normal(translation)), StringComparison.Ordinal);

    private static string Normal(string s) => string.Join(' ', Words(s));

    // Words with the punctuation round them taken off; a word of punctuation only (a dash, a bar) goes.
    private static List<string> Words(string text) => [.. text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .Select(w => w.Trim('.', ',', ';', ':', '!', '?', '(', ')', '[', ']', '"', '\'', '“', '”', '„', '‘', '’', '|', '-', '–', '—', '/', '*', '•', '·'))
        .Where(w => w.Length > 0)];

    private static bool HasDigit(string w) => w.Any(char.IsDigit);
    private static int Letters(string w) => w.Count(char.IsLetter);

    // A number or price ("299.900", "3.290.000", "50%", "12:30", "1/2", "+354"), a currency, a code ("A4", "5G", "XC90"),
    // capitals without a vowel ("BDSM", "TV"), or a single letter.
    private static bool Plain(string w)
    {
        if (Currencies.Contains(w)) return true;
        if (w.All(c => char.IsDigit(c) || ".,:/-–+%'".Contains(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.CurrencySymbol)) return true;
        if (HasDigit(w) && w.Length <= 10 && w.All(char.IsLetterOrDigit)) return true;
        var letters = Letters(w);
        // A single letter, unless it is a word ("á", "i", "a").
        if (letters <= 1 && w.Length <= 2) return letters == 0 || !TextLanguage.CommonAnywhere(w);
        if (letters >= 2 && letters <= 6 && w.All(c => char.IsUpper(c)) && !w.Any(IsVowel)) return true;
        return false;
    }
    private static bool IsVowel(char c) => "AEIOUYÁÉÍÓÚÝÆÖÄÅØÜÀÈÌÒÙÂÊÎÔÛaeiouyáéíóúýæöäåøüàèìòùâêîôû".Contains(c);

    private static bool Name(List<string> words)
    {
        if (words.Count > 5 || !words.Any(w => w.All(c => char.IsDigit(c) || ".,".Contains(c)) && HasDigit(w))) return false;
        var titled = 0; var year = words.Any(w => w.Length == 4 && w.All(char.IsDigit) && (w.StartsWith("19") || w.StartsWith("20")));
        foreach (var w in words)
        {
            if (Plain(w)) continue;
            if (TextLanguage.CommonAnywhere(w)) return false;
            var title = w.Length >= 2 && char.IsUpper(w[0]) && w.Skip(1).All(c => char.IsLower(c) || c == '-');
            var abbreviation = w.Length <= 3 && w.All(char.IsUpper);
            if (!title && !abbreviation) return false;
            if (title) titled++;
        }
        return titled >= 2 || titled >= 1 && year;
    }

    private static bool InTarget(List<string> words, string source, string target)
    {
        if (words.Count < 3 || source == target) return false;
        var to = Tesseract(target); if (to == null) return false;
        var from = source == TranslationLanguages.Automatic ? null : Tesseract(source);
        if (from != null)
        {
            var marks = TextLanguage.MarksOf(from);
            if (words.Any(w => TextLanguage.Common(w, from) ||marks.Length > 0 && w.Any(c => marks.Contains(char.ToLowerInvariant(c))))) return false;
        }
        // English text, in particular, is plain letters a–z.
        if (to == "eng" && words.Any(w => w.Any(c => char.IsLetter(c) && c > 'z'))) return false;
        var lone = words.Count(w => TextLanguage.Common(w, to) && TextLanguage.Fold(w) is var f && !OtherLanguage(f, to) || to == "eng" && English.Contains(TextLanguage.Fold(w)));
        var known = words.Count(w => TextLanguage.Common(w, to) || to == "eng" && English.Contains(TextLanguage.Fold(w)));
        return lone >= 1 && known * 2 >= words.Count;
    }
    private static bool OtherLanguage(string folded, string code) =>
        OcrLanguages.All.Any(l => l.Code != code && TextLanguage.Common(folded, l.Code));
    private static string? Tesseract(string code) => OcrLanguages.All.FirstOrDefault(l => l.ProviderCode == code)?.Code;
}
