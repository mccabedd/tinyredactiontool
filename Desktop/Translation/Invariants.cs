using System.Text;
using System.Text.RegularExpressions;

namespace TinyRedaction.Desktop.Translation;

// 3.6.1 DEF-14: values that must come back from any translation exactly as they were read. Numbers, dates, times,
// prices, IDs and codes (any run with a digit in it: "INV-2024-0871", "12.03.2024", "1.234,56", "A4"), web addresses and
// email addresses. A translation that changes one of them ("INV" to "INF", "1.234,56" to "1,234.56"), drops one, or adds a
// number the text didn't have is not used as it came back:
//  - when every value can be matched one for one, in any order, to a value in the translation with the same digits and the
//    same length (only letters or separators differ), the original value is put back in its place;
//  - otherwise the piece is left as it was in the picture, outlined, with the reason given.
// Nothing here knows any one picture, language or provider; it is applied to every provider's answer (TranslationRules.Check).
internal static class Invariants
{
    public const string Error = "A number, date, code or address would have changed in translation, so this text was left as it was.";

    // A run of letters (not CJK ideographs or kana, which carry no spaces), digits and the separators used inside numbers
    // and codes, with a digit somewhere in it.
    private static readonly Regex Run = new(@"[\p{L}\p{N}](?:[\p{L}\p{N}.,:/\-+%#№_]*[\p{L}\p{N}%])?", RegexOptions.CultureInvariant);
    private static readonly Regex Url = new(@"\b(?:https?://|www\.)[^\s<>""“”]+[^\s<>""“”.,;:!?)\]]", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex Email = new(@"\b[\w.+-]+@[\w-]+(?:\.[\w-]+)+\b", RegexOptions.CultureInvariant);

    private static bool Wide(char c) => c is >= '぀' and <= 'ヿ' or >= '㐀' and <= '鿿' or >= '豈' and <= '﫿' or >= 'ｦ' and <= 'ﾟ' or >= '가' and <= '힯';

    internal sealed record Value(string Text, int Index) { public string Digits { get; } = new([.. Text.Where(char.IsDigit)]); }

    /// <summary>The values in a text that a translation must keep exactly, in the order they appear.</summary>
    internal static List<Value> Of(string text)
    {
        var found = new List<Value>(); var taken = new bool[text.Length];
        void Add(int index, int length) { found.Add(new(text.Substring(index, length), index)); for (var i = index; i < index + length; i++) taken[i] = true; }
        foreach (Match m in Url.Matches(text)) Add(m.Index, m.Length);
        foreach (Match m in Email.Matches(text)) if (!taken[m.Index]) Add(m.Index, m.Length);
        // CJK characters end a run: "10:30発" holds the value "10:30".
        var plain = new StringBuilder(text.Length); foreach (var c in text) plain.Append(Wide(c) ? ' ' : c);
        foreach (Match m in Run.Matches(plain.ToString()))
        {
            if (taken[m.Index] || !m.Value.Any(char.IsDigit)) continue;
            // An ordinary word joined to a number is translated with it ("2-Zimmer-Wohnung" is "2-room apartment"): only the
            // part with the digits is a value. Ordinary word = 4 letters or more with a small letter ("INV" stays).
            var start = m.Index; var end = m.Index + m.Length;
            static bool Word(string s) => s.Length >= 4 && s.All(char.IsLetter) && s.Any(char.IsLower);
            while (text.IndexOfAny(['-', '/'], start, end - start) is var cut and >= 0 && Word(text[start..cut])) start = cut + 1;
            while (text.LastIndexOfAny(['-', '/'], end - 1, end - start) is var cut and >= 0 && Word(text[(cut + 1)..end])) end = cut;
            if (end > start) Add(start, end - start);
        }
        found.Sort((a, b) => a.Index.CompareTo(b.Index));
        return found;
    }

    /// <summary>The translation with every value of the original in it exactly, or null when that can't be done safely.</summary>
    internal static string? Keep(string original, string translation)
    {
        var want = Of(original);
        var have = Of(translation);
        // Exactly the same values, in any order: used as they came back, unless two values that differ only in letters or
        // separators (same digits, same length: "AB-12" and "CD-12") have changed places. Which of them belongs to which
        // part of the sentence can't be told then, so it is not guessed.
        if (Same(want, have)) return Alike(want).SequenceEqual(Alike(have), StringComparer.Ordinal) && Associated(original, want, translation, have) ? translation : null;
        // A number the original didn't have, or a value missing with nothing to stand for it: not safe.
        if (want.Count != have.Count) return null;
        var used = new bool[have.Count]; var swap = new (Value From, string To)?[want.Count];
        // The same values as they are, first; then each of the rest to one with the same digits and the same length.
        for (var i = 0; i < want.Count; i++)
            for (var j = 0; j < have.Count; j++)
                if (!used[j] && have[j].Text == want[i].Text) { used[j] = true; swap[i] = (have[j], want[i].Text); break; }
        // A value is put back only where there is exactly one place it can go and no other value could go there too.
        // Two changed values with the same digits and length ("AB-12", "CD-12" back as "XY-12", "ZW-12"), or a spare copy
        // of another original value standing where a changed one should be ("AB-12 and AC-12" back as "AC-12 and AC-12"),
        // could be put back either way round: the piece is left as it was rather than guessed.
        var originals = want.Select(v => v.Text).ToHashSet(StringComparer.Ordinal);
        var left = Enumerable.Range(0, want.Count).Where(i => swap[i] == null).ToList();
        var places = left.ToDictionary(i => i, i => Enumerable.Range(0, have.Count)
            .Where(j => !used[j] && want[i].Digits.Length > 0 && have[j].Digits == want[i].Digits && have[j].Text.Length == want[i].Text.Length).ToList());
        foreach (var i in left)
        {
            if (places[i].Count != 1) return null;
            var at = places[i][0];
            if (originals.Contains(have[at].Text) || left.Count(k => places[k].Contains(at)) != 1) return null;
            used[at] = true; swap[i] = (have[at], want[i].Text);
        }
        var result = new StringBuilder(translation);
        foreach (var (from, to) in swap.Select(s => s!.Value).OrderByDescending(s => s.From.Index)) { result.Remove(from.Index, from.Text.Length); result.Insert(from.Index, to); }
        var repaired = result.ToString();
        return Same(want, Of(repaired) is var back ? back : []) && Associated(original, want, repaired, back) ? repaired : null;
    }

    // 3.6.1 (Stage 4 review): the same values are not proof that each is still attached to the same words: "Room 12,
    // Device 24" back as "Raum 24, Gerät 12" has the right numbers in the wrong places. Which word a number belongs to
    // can't be checked across languages, so values that could stand in for each other (the same kind: plain numbers with
    // the same number of digit groups, times, codes with letters, addresses) must come back in the same order as each
    // other. Values of different kinds may change places freely ("Date 12.03.2024 Time 10:30" as "Zeit 10:30 Datum
    // 12.03.2024"): a date can't be mistaken for a time. One exception where same-kind values legitimately change order
    // and the association can still be checked:
    //  - the translation is written without spaces (Chinese, Japanese: "page 3 of 10" is "10ページ中3ページ"), and every
    //    value stays in its own part of the text (parts end at commas, semicolons, bars, bullets and line breaks outside
    //    a value), so values that moved between parts are still refused.
    // A translation that moves a number together with its words to another place in the sentence ("Gerät 24 im Raum 12")
    // is refused too: the piece is left as it was and outlined, rather than guessed.
    private const string Breaks = ",;|\n•·、，；";
    private static readonly Regex Digits = new(@"\d+", RegexOptions.CultureInvariant);
    internal static string Kind(string value) =>
        value.Contains('@') || value.Contains("://", StringComparison.Ordinal) || value.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "address"
        : value.Any(char.IsLetter) ? "code" : value.Contains(':') ? "time" : "number" + Digits.Matches(value).Count;
    internal static bool Associated(string original, List<Value> want, string translation, List<Value> have)
    {
        IEnumerable<string> Order(List<Value> values, string kind) => values.Where(v => Kind(v.Text) == kind).Select(v => v.Text);
        if (want.Select(v => Kind(v.Text)).Distinct().All(k => Order(want, k).SequenceEqual(Order(have, k), StringComparer.Ordinal))) return true;
        if (!translation.Any(Wide)) return false;
        var a = Parts(original, want); var b = Parts(translation, have);
        return a.Count == b.Count && a.Zip(b).All(p => p.First.SequenceEqual(p.Second, StringComparer.Ordinal));
    }

    // The values of each part of a text, sorted; parts end at a break character outside every value.
    private static List<List<string>> Parts(string text, List<Value> values)
    {
        var parts = new List<List<string>> { new() }; var v = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (v < values.Count && i == values[v].Index) { parts[^1].Add(values[v].Text); i += values[v].Text.Length - 1; v++; continue; }
            if (Breaks.Contains(text[i]) && parts[^1].Count > 0) parts.Add([]);
        }
        foreach (var p in parts) p.Sort(StringComparer.Ordinal);
        if (parts[^1].Count == 0 && parts.Count > 1) parts.RemoveAt(parts.Count - 1);
        return parts;
    }

    // In order, the values that could be mistaken for another one of different text: same digits, same length.
    private static IEnumerable<string> Alike(List<Value> values) =>
        values.Where(v => v.Digits.Length > 0 && values.Any(o => o.Text != v.Text && o.Digits == v.Digits && o.Text.Length == v.Text.Length)).Select(v => v.Text);

    private static bool Same(List<Value> a, List<Value> b) =>
        a.Count == b.Count && a.Select(v => v.Text).OrderBy(t => t, StringComparer.Ordinal).SequenceEqual(b.Select(v => v.Text).OrderBy(t => t, StringComparer.Ordinal), StringComparer.Ordinal);
}
