// 3.6.0 candidate 2: which language a piece of text is written in, from the text alone (no network, no model).
// The owner's hand test of candidate 1 found Icelandic web pages read with the English pack and then called "already in
// English". OCR's language choice says which pack read the text best, not what language the text is in, so both
// Automatic OCR (to choose the packs to compare) and translation (to choose the source language) now ask here.
// The evidence is common short words (compared with accents and special letters folded away, because a pack that lacks
// a letter reads "ð" as "d" or "o") and letters that only some languages use (þ and ð: Icelandic). A word several
// languages share counts for each of them in part. It answers only when one language is clearly ahead; otherwise null.
using System.Globalization;
using System.IO;
using System.Text;

namespace TinyRedaction.Desktop.Ocr;

internal static class TextLanguage
{
    internal sealed record Guess(string Code, double Score, double Runner, IReadOnlyList<(string Code, double Score)> Ranked);

    // Tesseract codes (OcrLanguages.All). Words are lower case, folded (see Fold).
    private static readonly (string Code, string Words)[] Lists =
    [
        ("eng", "the and of to in is you that it for on with as are this be at or from by not have your all can will an was we my our more about what which when there their they has been would who into than then them these its out up one"),
        ("isl", "og ad a i er ekki eg thad sem til vid med fyrir um af var eru thu hann hun thetta eda fra hja vil vill ef nu hvad allt ollu eftir ur yfir undir ekkert lika verdur hefur getur skra innskraning forsida leita minar mitt minn thinn eda thessi thau theirra hvernig hvar herna adeins sidasta"),
        ("dan", "og i at det er en til som pa de med af for ikke der var jeg har den et vi kan om fra du eller skal vil efter hvad sig mig din dig ogsa alle nu her sog hvordan hvor nogle mere blev bliver"),
        ("nor", "og i det er at en til som pa de med av for ikke den var jeg har et vi kan om fra du eller skal vil etter hva seg meg din deg ogsa alle na her sok ikkje eg hvordan hvor noen mer ble blir"),
        ("swe", "och i att det som en pa ar av for med till den har inte om ett de jag var vi kan fran du eller ska vill efter vad sig mig din dig ocksa alla nu sok hur var nagra mer blev blir"),
        ("nld", "de en van het een in is dat op te zijn met voor niet aan er die maar om ook als dan bij of uit nog naar kan je wij zoeken meer wordt geen hoe wat alle deze werd zich"),
        ("deu", "der die und in den von zu das mit sich des auf fur ist im dem nicht ein eine als auch es an werden aus er hat dass sie nach bei um noch wie uber oder nur ich suchen alle wird sind einen"),
        ("fra", "de la le et les des en un du une que est pour qui dans par plus pas au sur ne se ce il sont avec ou mais nous vous je aux cette rechercher tous votre vos"),
        ("ita", "di e il la che in a per un del non una le sono con da si della i al gli lo dei piu come ma nel anche se cerca tutti questo alla delle"),
        ("spa", "de la que el en y a los del se las por un para con no una su al es lo como mas pero sus le ya o este buscar todos tu mi esta"),
        ("por", "de a o que e do da em um para com nao uma os no se na por mais as dos como mas ao ele das seu sua ou quando muito nos ja eu buscar pesquisar todos voce"),
        ("pol", "i w nie na sie z do to jest ze o a jak po co tak za od ale czy dla juz przez tylko jego sa oraz szukaj wszystkie moje ten tym"),
        ("fin", "ja on ei se etta oli han mutta kun niin kuin tai ovat ole mita myos joka nyt jos kaikki hae haku sinun minun olen voi tama siita"),
    ];
    // Letters that point to a few languages (each occurrence is shared among them).
    private static readonly (string Letters, string[] Codes)[] Marks =
    [
        ("þð", ["isl"]), ("æ", ["isl", "dan", "nor"]), ("øå", ["dan", "nor"]), ("å", ["swe"]), ("äö", ["swe", "fin", "deu"]), ("ö", ["isl"]),
        ("üß", ["deu"]), ("łąęśźżćń", ["pol"]), ("ñ¿¡", ["spa"]), ("ãõ", ["por"]), ("ç", ["fra", "por"]), ("èêàùœë", ["fra"]), ("ìò", ["ita"]),
    ];
    private static readonly Dictionary<string, string[]> WordLanguages = BuildWords();

    private static Dictionary<string, string[]> BuildWords()
    {
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (code, words) in Lists)
            foreach (var w in words.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct())
                (map.TryGetValue(w, out var l) ? l : map[w] = []).Add(code);
        return map.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.Ordinal);
    }

    /// <summary>Lower case without accents: ð → d, þ → th, æ → ae, ø → o, ß → ss, ł → l.</summary>
    internal static string Fold(string word)
    {
        var s = new StringBuilder(word.Length);
        foreach (var c in word.ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            s.Append(c switch { 'ð' => "d", 'þ' => "th", 'æ' => "ae", 'ø' => "o", 'ß' => "ss", 'ł' => "l", 'œ' => "oe", _ => c.ToString() });
        }
        return s.ToString();
    }

    /// <summary>Whether a word (as written) is one of a language's common words (a Tesseract code).</summary>
    internal static bool Common(string word, string code) => WordLanguages.TryGetValue(Fold(word), out var codes) && codes.Contains(code);
    /// <summary>Whether a word (as written) is one of any language's common words.</summary>
    internal static bool CommonAnywhere(string word) => WordLanguages.ContainsKey(Fold(word));
    /// <summary>The letters that point to a language (a Tesseract code), and to few others.</summary>
    internal static string MarksOf(string code) => string.Concat(Marks.Where(m => m.Codes.Contains(code)).Select(m => m.Letters));

    /// <summary>The language of <paramref name="text"/> (a Tesseract code), or null when the text does not say clearly.</summary>
    internal static string? Identify(string text) => Weigh(text) is { } g && Clear(g) ? g.Code : null;

    internal static bool Clear(Guess g) => g.Score >= 2 && g.Score >= 1.5 * g.Runner;

    /// <summary>Every language's evidence, best first; null when there is none at all.</summary>
    internal static Guess? Weigh(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        // Scripts first: these are decided by their letters, not by words.
        int cyrillic = 0, kana = 0, han = 0, letters = 0;
        foreach (var c in text)
        {
            if (!char.IsLetter(c)) continue;
            letters++;
            if (c is >= 'Ѐ' and <= 'ӿ') cyrillic++;
            else if (c is >= '぀' and <= 'ヿ') kana++;
            else if (c is >= '一' and <= '鿿') han++;
        }
        if (letters > 0)
        {
            if (kana >= 2 && kana * 10 >= letters) return new("jpn", kana, 0, [("jpn", kana)]);
            if (cyrillic * 2 > letters) return new("rus", cyrillic, 0, [("rus", cyrillic)]);
            // Simplified and Traditional Chinese are not told apart here; OCR's own choice stays.
            if (han * 2 > letters) return null;
        }
        var score = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var raw in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            // Words are split at anything that is not a letter (OCR joins "tengd/ur", leaves "~" and "|").
            foreach (var part in SplitLetters(raw))
                if (WordLanguages.TryGetValue(Fold(part), out var codes))
                    foreach (var code in codes) score[code] = score.GetValueOrDefault(code) + 1.0 / codes.Length;
        }
        var lower = text.ToLowerInvariant();
        foreach (var (marks, codes) in Marks)
        {
            var n = lower.Count(marks.Contains);
            if (n == 0) continue;
            // Capped, so one accented name does not outweigh the words.
            var weight = Math.Min(n, 6) * 0.5 / codes.Length;
            foreach (var code in codes) score[code] = score.GetValueOrDefault(code) + weight;
        }
        if (score.Count == 0) return null;
        var ranked = score.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).Select(p => (p.Key, p.Value)).ToList();
        return new(ranked[0].Key, ranked[0].Value, ranked.Count > 1 ? ranked[1].Value : 0, ranked);
    }

    // 3.6.1 DEF-04: statistical evidence. Letter-sequence profiles (3 and 4 letters, words folded to a-z and padded with a
    // boundary) for the Latin-script languages, derived from the word lists in the shipped Tesseract packs by
    // tools/langprofile_build.py (provenance in THIRD-PARTY.md). Each language scores the mean log share of the text's
    // sequences in its profile; a sequence a profile lacks scores Floor. Loaded on first use only.
    /// <summary>The languages ranked by their mean score per letter sequence (higher is likelier), and how many
    /// sequences the text gave.</summary>
    internal sealed record Evidence(IReadOnlyList<(string Code, double Score)> Ranked, int Sequences)
    {
        internal string Code => Ranked[0].Code;
        internal double Best => Ranked[0].Score;
        internal double Margin => Ranked.Count > 1 ? Ranked[0].Score - Ranked[1].Score : double.PositiveInfinity;
        /// <summary>Enough text, and one language clearly ahead (<see cref="ClearMargin"/>).</summary>
        internal bool Clear => Sequences >= MinSequences && Margin >= ClearMargin && Best >= Unlike;
        /// <summary>Enough text to rank languages at all.</summary>
        internal bool Enough => Sequences >= MinSequences;
        /// <summary>Enough text that reads like none of the profiled languages (another script read as Latin letters).</summary>
        internal bool Foreign => Sequences >= MinSequences && Best < Unlike;
    }
    // Measured on independent sentences in each language with 0-10% letters changed at random (no fixture text): with at
    // least 40 sequences, a margin of 0.1 chose wrongly in 6 of 2509 cases; the right language was within 0.15 of the
    // best in all but a few. Natural text in a profiled language scored above -9.6 per sequence.
    internal const int MinSequences = 40;
    internal const double ClearMargin = 0.10, CloseMargin = 0.15, Unlike = -10.0;
    private static readonly Lazy<(Dictionary<string, Dictionary<string, double>> Profiles, double Floor)> Profiles = new(LoadProfiles);

    private static (Dictionary<string, Dictionary<string, double>>, double) LoadProfiles()
    {
        using var stream = typeof(TextLanguage).Assembly.GetManifestResourceStream("language-profiles.txt") ?? throw new InvalidDataException("The language profiles are missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var profiles = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        var worst = 0.0;
        for (var line = reader.ReadLine(); line is not null; line = reader.ReadLine())
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var tab = line.IndexOf('\t');
            var profile = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var entry in line[(tab + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = entry.LastIndexOf('=');
                var value = -int.Parse(entry.AsSpan(eq + 1), CultureInfo.InvariantCulture) / 10.0;
                profile[entry[..eq].Replace('_', ' ')] = value;
                worst = Math.Min(worst, value);
            }
            profiles[line[..tab]] = profile;
        }
        return (profiles, worst - 1);
    }

    /// <summary>The profiled language codes (Tesseract codes).</summary>
    internal static IReadOnlyCollection<string> Profiled => Profiles.Value.Profiles.Keys;

    /// <summary>Statistical evidence for the Latin-script language of <paramref name="text"/>; null when it has no Latin letters.</summary>
    internal static Evidence? Statistics(string text)
    {
        var sequences = new List<string>();
        foreach (var raw in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            foreach (var part in SplitLetters(raw))
            {
                var folded = new string(Fold(part).Where(c => c is >= 'a' and <= 'z').ToArray());
                if (folded.Length == 0) continue;
                var padded = " " + folded + " ";
                for (var n = 3; n <= 4; n++)
                    for (var i = 0; i + n <= padded.Length; i++) sequences.Add(padded.Substring(i, n));
            }
        if (sequences.Count == 0) return null;
        var (profiles, floor) = Profiles.Value;
        var ranked = profiles.Select(p => (Code: p.Key, Score: sequences.Sum(s => p.Value.TryGetValue(s, out var v) ? v : floor) / sequences.Count))
            .OrderByDescending(r => r.Score).ThenBy(r => r.Code, StringComparer.Ordinal).ToList();
        return new(ranked, sequences.Count);
    }

    private static IEnumerable<string> SplitLetters(string s)
    {
        var start = -1;
        for (var i = 0; i <= s.Length; i++)
        {
            var letter = i < s.Length && char.IsLetter(s[i]);
            if (letter && start < 0) start = i;
            else if (!letter && start >= 0) { yield return s[start..i]; start = -1; }
        }
    }
}
