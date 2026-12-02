using System.Globalization;
using System.Windows;
using System.Windows.Media;
using TinyRedaction.Core;
using TinyRedaction.Desktop.Ocr;

namespace TinyRedaction.Desktop.Translation;

// 3.6.0 (specs/03 M4): Grab & Translate's picture work, kept apart from the windows so checks can drive it.
//
// TextUnits groups what OCR read into the pieces that are translated whole: a label, a button's text, a paragraph.
// Words on one line far apart (two controls side by side) are separate pieces; lines join into a paragraph only when
// they line up, sit close and the line before is long (a wrapped sentence), so stacked short labels stay apart.
//
// Reconstruction replaces a piece's text only when it is safe to: the piece was translated, it is clear of redaction
// coverage, the background round it is plain (one colour) or a smooth gradient, the old text stands apart from other
// graphics, and the translation fits. Then only the glyph pixels (and their anti-aliased edge) inside the word boxes are
// painted with the background, and the translation becomes an editable text item. Anything else keeps its original
// pixels and text, with a status saying why. Nothing outside the glyph mask changes in the returned pixels.
internal sealed record TextUnit(string Id, string Text, Int32Rect Bounds, IReadOnlyList<Int32Rect> Lines, IReadOnlyList<Int32Rect> Words, int LineHeight, AnnotationAlign Align)
{
    /// <summary>3.6.1 DEF-07: a word with a digit in it that OCR was not sure of (<see cref="TextUnits.NumberSure"/>). The
    /// piece is left as it was: what OCR read would be drawn over the number in the picture, which may be right.</summary>
    public bool UnsureNumber { get; init; }
}

/// <summary>The picture OCR read (Bgra32), so pieces can be split where the pixels show a control's edge.</summary>
internal sealed record Picture(byte[] Pixels, int Width, int Height);

internal static class TextUnits
{
    private sealed record Segment(string Text, Int32Rect Box, IReadOnlyList<Int32Rect> Words, bool UnsureNumber = false);

    /// <summary>3.6.1 DEF-07: the engine's confidence a word with a digit in it must have for its piece to be repainted
    /// (OcrService.Weak). Measured on the fixtures: the misread numbers scored 2 to 34; numbers read right in translated
    /// pieces 90 or more.</summary>
    internal const float NumberSure = 60;
    internal static bool Unsure(RecognizedWord w) => w.Text.Any(char.IsDigit) && (w.Confidence ?? 0) < NumberSure;

    /// <param name="picture">The pixels the words were read from, or null. With them, a piece also ends at a box's edge
    /// (a drop-down, a field, a button), and icons and drop-down arrows that OCR read as letters are left out.</param>
    public static IReadOnlyList<TextUnit> From(RecognitionResult result, Picture? picture = null)
    {
        var units = new List<TextUnit>();
        var photos = picture is null ? null : Photos(picture);
        foreach (var block in result.Blocks.OrderBy(b => b.ReadingOrder))
        {
            List<Segment>? current = null; var lastSingle = false;
            foreach (var line in block.Lines)
            {
                var segments = Segments(line, picture, photos);
                for (var i = 0; i < segments.Count; i++)
                {
                    var joins = current is { Count: > 0 } && i == 0 && segments.Count == 1 && lastSingle && !line.StartsParagraph && Continues(current[^1], segments[0]);
                    if (!joins) { Add(units, current); current = []; }
                    current!.Add(segments[i]);
                }
                if (segments.Count > 0) lastSingle = segments.Count == 1;
            }
            Add(units, current);
        }
        return units;
    }
    private static List<Segment> Segments(RecognizedLine line, Picture? picture, Photo? photos)
    {
        var words = line.Words.Where(w => w.Text.Trim().Length > 0 && w.Bounds.Width > 0 && w.Bounds.Height > 0).OrderBy(w => w.Bounds.X).ToList();
        if (words.Count == 0)
            return line.Text.Trim().Length > 0 && line.Bounds.Width > 0 && line.Bounds.Height > 0 ? [new(line.Text.Trim(), line.Bounds, [line.Bounds])] : [];
        // Stage C: what OCR read in a photo is not text unless the engine is sure of a real word; a vertical bar inside a
        // "word" is a drawing (a logo, a frame) read as letters; an icon stuck to the front of a word is cut off.
        words = words.Where(w => !Garbled(w.Text) && (photos is null || !photos.Contains(w.Bounds) || SureWord(w)))
            .Select(w => picture is null ? w : LeadingIcon(picture, w)).ToList();
        // Stage G: the same icon read as a word of its own ("Q" or "Q." before "Search"): judged with the word after it.
        if (picture != null)
            words = words.Where((w, n) => n + 1 >= words.Count || !LoneRing(w.Text)
                || LeadingIcon(picture, Joined(w, words[n + 1])).Text == Joined(w, words[n + 1]).Text).ToList();
        if (words.Count == 0) return [];
        var height = Math.Max(line.Bounds.Height, Median(words.Select(w => w.Bounds.Height)));
        int top = words.Min(w => w.Bounds.Y), bottom = words.Max(w => w.Bounds.Y + w.Bounds.Height);
        // Stage C: the line's own spacing. Two words further apart than a few of its ordinary word gaps belong to
        // different things (menu items set apart by spacing alone); never further than the old fixed limit.
        var gaps = words.Zip(words.Skip(1), (a, b) => b.Bounds.X - (a.Bounds.X + a.Bounds.Width)).Where(g => g >= 0 && g < 0.6 * height).ToList();
        var apart = gaps.Count == 0 ? 1.5 * height : Math.Clamp(WordGaps * Median(gaps), 0.9 * height, 1.5 * height);
        var dashes = words.Count <= DashWords;
        var result = new List<Segment>(); var group = new List<RecognizedWord>();
        void Close()
        {
            // Candidate 3: a drop-down's arrow, read as "v", ends the text inside the box; it is not translated. Stage E:
            // also when read as any one symbol ("¥", "*"), unless it follows a number (a price's currency).
            if (picture != null && group.Count > 0 && (Chevron(group[^1].Text) || LoneSymbol(group[^1].Text) && group.Count > 1 && !group[^2].Text.Any(char.IsDigit)))
            {
                var arrow = group[^1].Bounds;
                var before = group.Count > 1 ? arrow.X - (group[^2].Bounds.X + group[^2].Bounds.Width) : int.MaxValue;
                if (before >= 0.4 * height && Edge(picture, arrow.X + arrow.Width, arrow.X + arrow.Width + (int)Math.Ceiling(2.5 * height), top, bottom) >= 0) group.RemoveAt(group.Count - 1);
            }
            if (group.Count == 0) return;
            var boxes = group.Select(w => w.Bounds).ToList();
            result.Add(new(JoinWords(group.Select(w => w.Text.Trim())), Union(boxes), boxes, group.Any(Unsure)));
            group = [];
        }
        for (var n = 0; n < words.Count; n++)
        {
            var word = words[n];
            // What OCR makes of a control's glyph (a drop-down arrow, a tick box, a bullet, a separator) separates pieces
            // and is never part of one, so its pixels are not painted over. An icon has space round it: a glyph set
            // close between two words ("&" read as "8.") is text.
            int before = n == 0 ? int.MaxValue : word.Bounds.X - (words[n - 1].Bounds.X + words[n - 1].Bounds.Width);
            int after = n == words.Count - 1 ? int.MaxValue : words[n + 1].Bounds.X - (word.Bounds.X + word.Bounds.Width);
            var spaced = Math.Max(before, after) > 0.5 * height;
            var stop = n > 0 && Blocks.CjkPunctuation(word, words[n - 1]);
            if (!stop && (ControlGlyph(word.Text) || dashes && Dash(word.Text) || picture != null && spaced && Icon(picture, word))) { Close(); continue; }
            // 3.6.1 DEF-02: a solid block (a chart's bar, a colour swatch) read as letters is a graphic: it ends the piece
            // and is never part of one, however sure or unsure the engine was.
            if (picture != null && Blocks.Covers(picture, word.Bounds)) { Close(); continue; }
            // 3.6.1 DEF-01: an icon or a tick box read as one or two letters ("Q,", "L]"), with some space between it and the
            // nearest word (a third of that word's height; letters set closer are one word).
            var near = n > 0 && before <= after ? words[n - 1] : n + 1 < words.Count ? words[n + 1] : null;
            if (!stop && picture != null && (near == null || Math.Min(before, after) >= 0.3 * near.Bounds.Height) && (Blocks.Graphic(picture, word, near) || Blocks.Mark(word, near))) { Close(); continue; }
            if (group.Count > 0 && word.Bounds.X - (group[^1].Bounds.X + group[^1].Bounds.Width) > apart) Close();
            // Candidate 3: the edge of a box between two words (a drop-down beside its label) ends the piece too.
            if (group.Count > 0 && picture != null && Edge(picture, group[^1].Bounds.X + group[^1].Bounds.Width, word.Bounds.X, top, bottom) >= 0) Close();
            group.Add(word);
        }
        Close();
        return result;
    }
    internal static bool ControlGlyph(string text)
    {
        var t = text.Trim();
        return t.Length is > 0 and <= 3 && t.All(c => "~|{}[]©®@•○●◯⊕¦=·<>»«›‹".Contains(c));
    }
    // Stage C: a dash standing alone ends a piece in a short line ("Heading - View all"), not in a sentence.
    internal const int DashWords = 6;
    internal const double WordGaps = 4;
    private static bool Dash(string text) => text.Trim() is "-" or "–" or "—";
    /// <summary>A vertical bar inside a word: no language writes one, so it is a drawing read as letters.</summary>
    internal static bool Garbled(string text)
    {
        var t = text.Trim();
        return t.Length >= 3 && t[1..^1].Contains('|');
    }
    /// <summary>A word the engine is sure of and that has at least three letters: kept even where the picture looks
    /// like a photo (a caption on a banner).</summary>
    private static bool SureWord(RecognizedWord w) => (w.Confidence ?? 0) >= 85 && w.Text.Count(char.IsLetter) >= 3;

    /// <summary>Stage C: where the picture is a photo. Cells of <see cref="PhotoCell"/> pixels where no colour (to 4 bits a
    /// channel) covers a third of the cell and there are many colours: text on a plain background always has one colour
    /// covering most of its cell. Photo cells close together are joined, groups too small to be a photo are dropped,
    /// and each group's rectangle is the photo.</summary>
    internal sealed class Photo(bool[] cells, int columns)
    {
        public bool Contains(Int32Rect b)
        {
            int cx = (b.X + b.Width / 2) / PhotoCell, cy = (b.Y + b.Height / 2) / PhotoCell, i = cy * columns + cx;
            return cx >= 0 && cx < columns && i >= 0 && i < cells.Length && cells[i];
        }
        public int Count => cells.Count(c => c);
    }
    internal const int PhotoCell = 16, PhotoColours = 24, PhotoCells = 6;
    internal const double PhotoTop = 0.35;
    internal static Photo? Photos(Picture picture)
    {
        var (p, width, height) = (picture.Pixels, picture.Width, picture.Height);
        int cw = (width + PhotoCell - 1) / PhotoCell, ch = (height + PhotoCell - 1) / PhotoCell;
        var photo = new bool[cw * ch]; var counts = new Dictionary<int, int>();
        for (var cy = 0; cy < ch; cy++)
            for (var cx = 0; cx < cw; cx++)
            {
                counts.Clear(); var n = 0;
                for (var y = cy * PhotoCell; y < Math.Min(height, cy * PhotoCell + PhotoCell); y++)
                    for (var x = cx * PhotoCell; x < Math.Min(width, cx * PhotoCell + PhotoCell); x++)
                    {
                        var i = (y * width + x) * 4;
                        var q = p[i + 2] >> 4 << 8 | p[i + 1] >> 4 << 4 | p[i] >> 4;
                        counts[q] = counts.GetValueOrDefault(q) + 1; n++;
                    }
                photo[cy * cw + cx] = n >= PhotoCell * PhotoCell / 2 && counts.Count >= PhotoColours && counts.Values.Max() < PhotoTop * n;
            }
        // Joined across one cell.
        var grown = new bool[photo.Length];
        for (var cy = 0; cy < ch; cy++)
            for (var cx = 0; cx < cw; cx++)
                if (photo[cy * cw + cx])
                    for (var dy = -1; dy <= 1; dy++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            int x = cx + dx, y = cy + dy;
                            if (x >= 0 && y >= 0 && x < cw && y < ch) grown[y * cw + x] = true;
                        }
        var area = new bool[photo.Length]; var seen = new bool[photo.Length]; var stack = new Stack<int>();
        for (var start = 0; start < grown.Length; start++)
        {
            if (!grown[start] || seen[start]) continue;
            var group = new List<int>(); seen[start] = true; stack.Push(start);
            while (stack.Count > 0)
            {
                var i = stack.Pop(); group.Add(i);
                int x0 = i % cw, y0 = i / cw;
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        int x = x0 + dx, y = y0 + dy;
                        if (x < 0 || y < 0 || x >= cw || y >= ch) continue;
                        var j = y * cw + x;
                        if (grown[j] && !seen[j]) { seen[j] = true; stack.Push(j); }
                    }
            }
            var core = group.Where(i => photo[i]).ToList();
            if (core.Count < PhotoCells || core.Max(i => i % cw) - core.Min(i => i % cw) < 2 || core.Max(i => i / cw) - core.Min(i => i / cw) < 2) continue;
            // A photo is a rectangle: its smooth parts (sky, a wall) are inside it too.
            int left = group.Min(i => i % cw), right = group.Max(i => i % cw), up = group.Min(i => i / cw), down = group.Max(i => i / cw);
            for (var y = up; y <= down; y++) for (var x = left; x <= right; x++) area[y * cw + x] = true;
        }
        return area.Any(a => a) ? new Photo(area, cw) : null;
    }

    /// <summary>Stage C: a round icon stuck to the front of a word (a magnifier before "Search", read as "QSearch"): the
    /// first character is one the engine makes of a ring, and its shape is set apart by a clear column, about as wide
    /// as tall, and reaches both above and below the rest of the word's letters (no letter does both). The word without
    /// it, or the word as it was.</summary>
    private const string RingGlyphs = "QO0©@®Gq";
    internal static RecognizedWord LeadingIcon(Picture picture, RecognizedWord word)
    {
        var t = word.Text.Trim(); var b = word.Bounds;
        if (t.Length < 3 || !RingGlyphs.Contains(t[0]) || !char.IsLetterOrDigit(t[1]) || b.Height < 8) return word;
        var reach = (int)Math.Ceiling(0.4 * b.Height);
        int top = b.Y - reach, bottom = b.Y + b.Height + reach;
        if (b.X < 2 || top < 2 || b.X + b.Width + 2 > picture.Width || bottom + 2 > picture.Height) return word;
        var (p, width) = (picture.Pixels, picture.Width);
        var ring = new List<int>();
        for (var x = b.X - 2; x < b.X + b.Width + 2; x++) { ring.Add(((top - 2) * width + x) * 4); ring.Add(((bottom + 1) * width + x) * 4); }
        for (var y = top - 2; y < bottom + 2; y++) { ring.Add((y * width + b.X - 2) * 4); ring.Add((y * width + b.X + b.Width + 1) * 4); }
        byte Mid(int c) { var v = ring.Select(i => p[i + c]).OrderBy(x => x).ToArray(); return v[v.Length / 2]; }
        var (bb, bg, br) = (Mid(0), Mid(1), Mid(2));
        int Diff(int i) => Math.Max(Math.Abs(p[i] - bb), Math.Max(Math.Abs(p[i + 1] - bg), Math.Abs(p[i + 2] - br)));
        var strongest = 0;
        for (var y = b.Y; y < b.Y + b.Height; y++) for (var x = b.X; x < b.X + b.Width; x++) strongest = Math.Max(strongest, Diff((y * width + x) * 4));
        if (strongest < 60) return word;
        var columns = new (int Top, int Bottom)?[b.Width];
        for (var x = 0; x < b.Width; x++)
        {
            int ct = -1, cb = -1;
            for (var y = top; y < bottom; y++)
                if (Diff((y * width + b.X + x) * 4) > strongest / 2) { if (ct < 0) ct = y; cb = y; }
            if (ct >= 0) columns[x] = (ct, cb);
        }
        var first = Array.FindIndex(columns, c => c != null); if (first < 0) return word;
        var gap = Array.FindIndex(columns, first, c => c == null); if (gap < 0) return word;
        var rest = Array.FindIndex(columns, gap, c => c != null); if (rest < 0) return word;
        var blob = columns[first..gap].Select(c => c!.Value).ToList();
        var others = columns[rest..].Where(c => c != null).Select(c => c!.Value).ToList();
        int blobTop = blob.Min(c => c.Top), blobBottom = blob.Max(c => c.Bottom), restTop = others.Min(c => c.Top), restBottom = others.Max(c => c.Bottom);
        int blobHeight = blobBottom - blobTop + 1, blobWidth = gap - first;
        if (blobTop > restTop - 2 || blobBottom < restBottom + 2 || blobWidth < 0.7 * blobHeight || blobWidth > 1.4 * blobHeight || blobHeight < 1.2 * (restBottom - restTop + 1)) return word;
        var cut = b.X + rest;
        return word with { Text = t[1..], Bounds = new(cut, b.Y, b.X + b.Width - cut, b.Height) };
    }
    private static bool LoneRing(string text) => text.Trim().TrimEnd('.', ',') is { Length: 1 } t && RingGlyphs.Contains(t[0]);
    private static RecognizedWord Joined(RecognizedWord icon, RecognizedWord next)
    {
        int x = Math.Min(icon.Bounds.X, next.Bounds.X), y = Math.Min(icon.Bounds.Y, next.Bounds.Y);
        int right = Math.Max(icon.Bounds.X + icon.Bounds.Width, next.Bounds.X + next.Bounds.Width), bottom = Math.Max(icon.Bounds.Y + icon.Bounds.Height, next.Bounds.Y + next.Bounds.Height);
        return next with { Text = icon.Text.Trim().TrimEnd('.', ',') + next.Text.Trim(), Bounds = new(x, y, right - x, bottom - y) };
    }
    private static bool Chevron(string text) => text.Trim() is "v" or "V" or "˅" or "⌄" or "∨" or "⌵";
    private static bool LoneSymbol(string text) => text.Trim() is { Length: 1 } t && !char.IsLetterOrDigit(t[0]) && !".,;:!?)\"'”’".Contains(t[0]);
    /// <summary>The first column strictly between x0 and x1 where a line runs the whole height of the text (a box's
    /// edge): nearly every pixel down it differs from the pixels two columns either side. -1 when there is none.</summary>
    internal static int Edge(Picture picture, int x0, int x1, int top, int bottom)
    {
        var (p, width) = (picture.Pixels, picture.Width);
        // Two rows beyond the text each way (a box is taller than its text; a letter's stem is not), and two columns in
        // from each word (italic letters lean out of their boxes).
        top = Math.Max(0, top - 2); bottom = Math.Min(picture.Height, bottom + 2);
        if (bottom - top < 6) return -1;
        int Diff(int a, int b) => Math.Max(Math.Abs(p[a] - p[b]), Math.Max(Math.Abs(p[a + 1] - p[b + 1]), Math.Abs(p[a + 2] - p[b + 2])));
        for (var x = Math.Max(2, x0 + 2); x < Math.Min(width - 2, x1 - 2); x++)
        {
            var lined = 0;
            for (var y = top; y < bottom; y++)
            {
                var i = (y * width + x) * 4;
                if (Diff(i, i - 8) > 20 || Diff(i, i + 8) > 20) lined++;
            }
            if (lined >= 0.9 * (bottom - top)) return x;
        }
        return -1;
    }
    /// <summary>A "word" of one or two characters that is really an icon (a filled circle with a plus, a badge): about
    /// square, and mostly ink, which letters never are.</summary>
    internal static bool Icon(Picture picture, RecognizedWord word)
    {
        var b = word.Bounds;
        if (word.Text.Trim().Length > 2 || b.Width < 6 || b.Height < 6 || b.Width > 1.35 * b.Height || b.Height > 1.35 * b.Width) return false;
        if (b.X < 2 || b.Y < 2 || b.X + b.Width + 2 > picture.Width || b.Y + b.Height + 2 > picture.Height) return false;
        var p = picture.Pixels; var width = picture.Width;
        // The background: the middle colour of the ring two pixels outside the box.
        var ring = new List<int>();
        for (var x = b.X - 2; x < b.X + b.Width + 2; x++) { ring.Add(((b.Y - 2) * width + x) * 4); ring.Add(((b.Y + b.Height + 1) * width + x) * 4); }
        for (var y = b.Y - 2; y < b.Y + b.Height + 2; y++) { ring.Add((y * width + b.X - 2) * 4); ring.Add((y * width + b.X + b.Width + 1) * 4); }
        byte Mid(int c) { var v = ring.Select(i => p[i + c]).OrderBy(x => x).ToArray(); return v[v.Length / 2]; }
        var (bb, bg, br) = (Mid(0), Mid(1), Mid(2));
        var ink = 0;
        for (var y = b.Y; y < b.Y + b.Height; y++)
            for (var x = b.X; x < b.X + b.Width; x++)
            {
                var i = (y * width + x) * 4;
                if (Math.Max(Math.Abs(p[i] - bb), Math.Max(Math.Abs(p[i + 1] - bg), Math.Abs(p[i + 2] - br))) > 40) ink++;
            }
        return ink >= 0.55 * b.Width * b.Height;
    }
    private static bool Continues(Segment previous, Segment next)
    {
        var a = previous.Box; var b = next.Box;
        var h = Math.Max(a.Height, b.Height);
        var gap = b.Y - (a.Y + a.Height);
        return gap >= -0.2 * h && gap <= 0.8 * h
            && Math.Min(a.Height, b.Height) >= 0.6 * h
            && (Math.Abs(a.X - b.X) <= 0.6 * h || Math.Abs(a.X + a.Width / 2.0 - (b.X + b.Width / 2.0)) <= 0.6 * h)
            && a.Width >= 8 * h; // A wrapped line is long; short labels one above another stay apart.
    }
    private static void Add(List<TextUnit> units, List<Segment>? segments)
    {
        if (segments is not { Count: > 0 }) return;
        var text = segments[0].Text;
        foreach (var s in segments.Skip(1))
            text = text.EndsWith('-') && s.Text.Length > 0 && char.IsLower(s.Text[0]) ? text[..^1] + s.Text : JoinWords([text, s.Text]);
        if (!text.Any(char.IsLetterOrDigit)) return;
        var lines = segments.Select(s => s.Box).ToList();
        var align = AnnotationAlign.Left;
        if (lines.Count > 1)
        {
            var h = Median(lines.Select(l => l.Height));
            bool Same(Func<Int32Rect, double> at) => lines.Max(at) - lines.Min(at) <= 0.3 * h;
            align = Same(l => l.X) ? AnnotationAlign.Left : Same(l => l.X + l.Width / 2.0) ? AnnotationAlign.Centre : Same(l => l.X + l.Width) ? AnnotationAlign.Right : AnnotationAlign.Left;
        }
        units.Add(new("u" + (units.Count + 1).ToString(CultureInfo.InvariantCulture), text, Union(lines), lines, [.. segments.SelectMany(s => s.Words)], Median(lines.Select(l => l.Height)), align)
            { UnsureNumber = segments.Any(s => s.UnsureNumber) });
    }
    // Words are joined with a space, except between two characters of a script written without spaces (Chinese, Japanese).
    internal static string JoinWords(IEnumerable<string> words)
    {
        var text = "";
        foreach (var w in words)
        {
            if (w.Length == 0) continue;
            text = text.Length == 0 ? w : NoSpace(text[^1]) && NoSpace(w[0]) ? text + w : text + " " + w;
        }
        return text;
    }
    /// <summary>3.6.1 DEF-06: Chinese, Japanese or Korean text: most of its letters are ideographs, kana or hangul.</summary>
    internal static bool Cjk(string text)
    {
        int cjk = 0, letters = 0;
        foreach (var c in text)
        {
            if (!char.IsLetter(c)) continue;
            letters++;
            if (c is >= '\u3040' and <= '\u30FF' or >= '\u3400' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF' or >= '\uAC00' and <= '\uD7AF' or >= '\u1100' and <= '\u11FF') cjk++;
        }
        return letters > 0 && 2 * cjk > letters;
    }
    private static bool NoSpace(char c) => c is >= '　' and <= 'ヿ' or >= '㐀' and <= '鿿' or >= '豈' and <= '﫿' or >= '＀' and <= '￯';
    internal static int Median(IEnumerable<int> values) { var v = values.OrderBy(x => x).ToArray(); return v.Length == 0 ? 0 : v[v.Length / 2]; }
    internal static Int32Rect Union(IReadOnlyList<Int32Rect> boxes)
    {
        int left = boxes.Min(b => b.X), top = boxes.Min(b => b.Y), right = boxes.Max(b => b.X + b.Width), bottom = boxes.Max(b => b.Y + b.Height);
        return new(left, top, right - left, bottom - top);
    }
}

/// <summary>3.6.1 DEF-02: solid blocks of one colour (a chart's bar, a colour swatch, a filled box), found as connected
/// marks: at least <see cref="Least"/> pixels each way, filling nearly all of their own rectangle, nearly all one colour.
/// No letter is that: letters have counters, curves and gaps, and a letter's solid stem is thin. Tall narrow blocks must be
/// wider still (<see cref="LeastTall"/>), so that the stem of a large "I" or "l" is not taken for one. Nothing here uses
/// what OCR read or how sure it was.</summary>
internal static class Blocks
{
    internal const int Least = 8, LeastTall = 12;
    internal const double Solid = 0.9, OneColour = 0.9;
    private const int Ink = 40, Tone = 14;

    /// <summary>The blocks among the connected marks inside <paramref name="area"/> (pixel indexes for which
    /// <paramref name="ink"/> is true, joined across corners), as rectangles.</summary>
    internal static List<Int32Rect> Find(byte[] p, int width, Int32Rect area, Func<int, bool> ink)
    {
        var found = new List<Int32Rect>();
        if (area.Width < Least || area.Height < Least) return found;
        var seen = new bool[area.Width * area.Height]; var stack = new Stack<int>(); var part = new List<int>();
        for (var sy = area.Y; sy < area.Y + area.Height; sy++)
            for (var sx = area.X; sx < area.X + area.Width; sx++)
            {
                var s = (sy - area.Y) * area.Width + sx - area.X;
                if (seen[s] || !ink(sy * width + sx)) continue;
                seen[s] = true; stack.Push(sy * width + sx); part.Clear();
                int left = sx, right = sx, top = sy, bottom = sy;
                while (stack.Count > 0)
                {
                    var i = stack.Pop(); part.Add(i);
                    int x = i % width, y = i / width;
                    left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                    for (var dy = -1; dy <= 1; dy++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx, ny = y + dy;
                            if (nx < area.X || ny < area.Y || nx >= area.X + area.Width || ny >= area.Y + area.Height) continue;
                            var n = (ny - area.Y) * area.Width + nx - area.X;
                            if (seen[n] || !ink(ny * width + nx)) continue;
                            seen[n] = true; stack.Push(ny * width + nx);
                        }
                }
                int w = right - left + 1, h = bottom - top + 1;
                if (Math.Min(w, h) < Least || h > w && w < LeastTall || part.Count < Solid * w * h) continue;
                byte Mid(int c) { var v = part.Select(i => p[i * 4 + c]).OrderBy(b => b).ToArray(); return v[v.Length / 2]; }
                var (mb, mg, mr) = (Mid(0), Mid(1), Mid(2));
                var same = part.Count(i => Math.Max(Math.Abs(p[i * 4] - mb), Math.Max(Math.Abs(p[i * 4 + 1] - mg), Math.Abs(p[i * 4 + 2] - mr))) <= Tone);
                if (same >= OneColour * part.Count) found.Add(new(left, top, w, h));
            }
        return found;
    }

    /// <summary>Whether a word's box is mostly a solid block: the marks unlike the background round the box (the middle
    /// colour of the ring two pixels outside it) hold a block covering at least half the box.</summary>
    internal static bool Covers(Picture picture, Int32Rect b)
    {
        if (b.Width < Least || b.Height < Least || MarksIn(picture, b) is not { } marks) return false;
        var width = picture.Width;
        bool Marked(int i) => marks.Ink[(i / width - b.Y) * b.Width + i % width - b.X];
        return Find(picture.Pixels, width, b, Marked).Any(k => (long)k.Width * k.Height >= 0.5 * b.Width * b.Height);
    }

    /// <summary>The background round a box (the middle colour of the ring two pixels outside it), which pixels inside
    /// differ clearly from it, and the colour of the strongest of those (the ink's own colour, not its anti-aliased edge).
    /// Null when the box is at the picture's edge or holds no clear marks.</summary>
    private sealed record Marks(bool[] Ink, int Width, int Height, (byte B, byte G, byte R) Colour);
    private static Marks? MarksIn(Picture picture, Int32Rect b)
    {
        if (b.X < 2 || b.Y < 2 || b.X + b.Width + 2 > picture.Width || b.Y + b.Height + 2 > picture.Height) return null;
        var (p, width) = (picture.Pixels, picture.Width);
        var ring = new List<int>();
        for (var x = b.X - 2; x < b.X + b.Width + 2; x++) { ring.Add(((b.Y - 2) * width + x) * 4); ring.Add(((b.Y + b.Height + 1) * width + x) * 4); }
        for (var y = b.Y - 2; y < b.Y + b.Height + 2; y++) { ring.Add((y * width + b.X - 2) * 4); ring.Add((y * width + b.X + b.Width + 1) * 4); }
        byte Mid(int c) { var v = ring.Select(i => p[i + c]).OrderBy(x => x).ToArray(); return v[v.Length / 2]; }
        var (bb, bg, br) = (Mid(0), Mid(1), Mid(2));
        var diff = new int[b.Width * b.Height]; var strongest = 0;
        for (var y = 0; y < b.Height; y++)
            for (var x = 0; x < b.Width; x++)
            {
                var i = ((b.Y + y) * width + b.X + x) * 4;
                var d = Math.Max(Math.Abs(p[i] - bb), Math.Max(Math.Abs(p[i + 1] - bg), Math.Abs(p[i + 2] - br)));
                diff[y * b.Width + x] = d; strongest = Math.Max(strongest, d);
            }
        if (strongest <= Ink) return null;
        var strong = new List<int>();
        for (var k = 0; k < diff.Length; k++) if (diff[k] >= 0.7 * strongest) strong.Add(((b.Y + k / b.Width) * width + b.X + k % b.Width) * 4);
        byte Of(int c) { var v = strong.Select(i => p[i + c]).OrderBy(x => x).ToArray(); return v[v.Length / 2]; }
        return new([.. diff.Select(d => d > Ink)], b.Width, b.Height, (Of(0), Of(1), Of(2)));
    }

    internal const int OtherColour = 48;
    /// <summary>3.6.1 DEF-01: a "word" of one or two characters (no digit) in an about square box that is really a
    /// graphic: an outlined box (a tick box: marks along all four sides of their rectangle, nothing inside), or a shape
    /// drawn in clearly another colour than the text beside it (an icon before a menu item). The caller has already found
    /// it set apart from that text.</summary>
    /// <summary>A small flat mark read as a letter (a drop-down's arrow read as "x" or "v"): one or two characters with a
    /// letter and no digit, under two fifths as tall as the word beside it and at least half as wide again as it is tall.
    /// A letter on its own is at least as tall as the small letters of the words beside it and about as wide as tall.</summary>
    internal static bool Mark(RecognizedWord word, RecognizedWord? beside)
    {
        var t = word.Text.Trim(); var b = word.Bounds;
        return beside != null && t.Length is 1 or 2 && t.Any(char.IsLetter) && !t.Any(char.IsDigit)
            && b.Height < SmallMark * beside.Bounds.Height && b.Width >= 1.5 * b.Height;
    }
    internal const double SmallMark = 0.4;

    /// <summary>3.6.1 DEF-06: a CJK full stop or comma ("。", "、") straight after CJK text is punctuation, though it is a small
    /// ring or tick: it is at most half as tall as the characters before it, which an icon or a tick box beside text never is.</summary>
    internal static bool CjkPunctuation(RecognizedWord word, RecognizedWord? before) =>
        word.Text.Trim() is "\u3002" or "\u3001" or "\uFF0C" or "\uFF0E" && before != null && TextUnits.Cjk(before.Text)
        && word.Bounds.Height <= 0.5 * before.Bounds.Height;

    internal static bool Graphic(Picture picture, RecognizedWord word, RecognizedWord? beside)
    {
        // Full stops and commas after it are the engine's guess at the icon's edge ("Ql.", "Q,"), not letters.
        var t = word.Text.Trim().TrimEnd('.', ',', ':', ';'); var b = word.Bounds;
        if (t.Length is 0 or > 2 || t.Any(char.IsDigit) || b.Width < Least || b.Height < Least || b.Width > 1.35 * b.Height || b.Height > 1.35 * b.Width) return false;
        var marks = MarksIn(picture, b);
        if (marks == null) return false;
        if (Frame(marks)) return true;
        if (beside == null || MarksIn(picture, beside.Bounds) is not { } text) return false;
        var (c, o) = (marks.Colour, text.Colour);
        return Math.Max(Math.Abs(c.B - o.B), Math.Max(Math.Abs(c.G - o.G), Math.Abs(c.R - o.R))) > OtherColour;
    }

    /// <summary>Marks that outline a rectangle: along each side, nearly every position has a mark within two pixels of
    /// that side, and the inside (a quarter in from each side) is nearly empty. Round letters ("O", "Q") touch their
    /// rectangle's sides only near the middle; letters with straight sides leave one side open or fill the middle.</summary>
    private static bool Frame(Marks m)
    {
        int left = m.Width, right = -1, top = m.Height, bottom = -1;
        for (var y = 0; y < m.Height; y++)
            for (var x = 0; x < m.Width; x++)
                if (m.Ink[y * m.Width + x]) { left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
        int w = right - left + 1, h = bottom - top + 1;
        if (right < 0 || w < Least || h < Least || w > 1.35 * h || h > 1.35 * w) return false;
        bool Any(int x0, int y0, int x1, int y1)
        {
            for (var y = Math.Max(top, y0); y <= Math.Min(bottom, y1); y++)
                for (var x = Math.Max(left, x0); x <= Math.Min(right, x1); x++)
                    if (m.Ink[y * m.Width + x]) return true;
            return false;
        }
        double Side(Func<int, bool> at, int from, int to) => Enumerable.Range(from, to - from + 1).Count(at) / (double)(to - from + 1);
        if (Side(y => Any(left, y, left + 2, y), top, bottom) < 0.85 || Side(y => Any(right - 2, y, right, y), top, bottom) < 0.85
            || Side(x => Any(x, top, x, top + 2), left, right) < 0.85 || Side(x => Any(x, bottom - 2, x, bottom), left, right) < 0.85) return false;
        int ix = Math.Max(3, w / 4), iy = Math.Max(3, h / 4), inside = 0, count = 0;
        for (var y = top + iy; y <= bottom - iy; y++)
            for (var x = left + ix; x <= right - ix; x++) { count++; if (m.Ink[y * m.Width + x]) inside++; }
        return count > 0 && inside <= 0.05 * count;
    }
}

/// <summary>Why a piece of text was or wasn't replaced.</summary>
internal enum UnitStatus { Replaced, NotTranslated, Excluded, Protected, ComplexBackground, DoesNotFit, Kept, ValuesChanged, UnsureNumber }

internal sealed record UnitResult(TextUnit Unit, UnitStatus Status, string? Translation, Annotation? Text)
{
    /// <summary>Stage F: what the old text looked like, when it was measured (for the diagnostics).</summary>
    public Look? Look { get; init; }
    public string Reason => Status switch
    {
        UnitStatus.Replaced => "translated",
        UnitStatus.NotTranslated => "not translated",
        UnitStatus.Excluded => "left out",
        UnitStatus.Protected => "next to a redaction, so left as it was",
        UnitStatus.ComplexBackground => "on a background TRT can't safely repaint",
        UnitStatus.Kept => "kept as it was",
        UnitStatus.ValuesChanged => "with a number, date, code or address the translation would have changed",
        UnitStatus.UnsureNumber => "with a number OCR could not read for certain, so left as it was",
        _ => "the translation doesn't fit",
    };
}

/// <summary>The repainted picture (Bgra32, same size as the input), each piece's outcome, and which pixels changed.</summary>
internal sealed record ReconstructionResult(byte[] Pixels, int Width, int Height, IReadOnlyList<UnitResult> Units, bool[] Changed)
{
    public int Replaced => Units.Count(u => u.Status == UnitStatus.Replaced);
}

internal static class Reconstruction
{
    public const string Font = "Segoe UI";
    private const int Pad = 2;          // Word boxes from OCR are tight round the ink; the anti-aliased edge sits just outside.
    private const int Noise = 14;       // How far (0-255 per channel) a background pixel may stray from the estimate.
    private const double Plain = 0.85;  // The share of sampled background that must match the estimate.

    /// <param name="translations">Each piece's translation by ID; a piece without one keeps its pixels.</param>
    /// <param name="excluded">Pieces the user left out at review.</param>
    /// <param name="protect">Redaction coverage (one flag per pixel), or null. Nothing within it, or beside it, is repainted.</param>
    /// <param name="kept">Pieces kept as they were (numbers, prices, names, text already in the target language, or what
    /// the service gave back unchanged): their pixels are left alone and they are not outlined.</param>
    /// <param name="valuesChanged">3.6.1 DEF-14: pieces whose translation would have changed a number, date, code or
    /// address (Invariants): left as they were and outlined, with that reason.</param>
    public static ReconstructionResult Run(byte[] source, int width, int height, IReadOnlyList<TextUnit> units,
        IReadOnlyDictionary<string, string> translations, IReadOnlySet<string> excluded, bool[]? protect, IReadOnlySet<string>? kept = null, IReadOnlySet<string>? valuesChanged = null)
    {
        if (source.Length != checked(width * height * 4)) throw new ArgumentException("The picture's size doesn't match its pixels.");
        if (protect != null && protect.Length != width * height) throw new ArgumentException("The protected area doesn't match the picture.");
        var pixels = (byte[])source.Clone();
        var changed = new bool[width * height];
        // Every word box (with its edge) of every piece: never sampled as background.
        var text = new bool[width * height];
        foreach (var u in units) foreach (var w in u.Words) Fill(text, width, height, Inflate(w, Pad));
        var results = new UnitResult?[units.Count]; var claimed = new List<Int32Rect>();
        var ready = new List<(int Index, TextUnit Unit, string Translation, BackgroundAt Background, Mask Mask, Look Look)>();
        for (var k = 0; k < units.Count; k++)
        {
            var unit = units[k];
            if (excluded.Contains(unit.Id)) { results[k] = new(unit, UnitStatus.Excluded, null, null); continue; }
            if (kept != null && kept.Contains(unit.Id)) { results[k] = new(unit, UnitStatus.Kept, null, null); continue; }
            if (valuesChanged != null && valuesChanged.Contains(unit.Id)) { results[k] = new(unit, UnitStatus.ValuesChanged, null, null); continue; }
            // 3.6.1 DEF-07: an OCR error must never replace a correct number.
            if (unit.UnsureNumber) { results[k] = new(unit, UnitStatus.UnsureNumber, null, null); continue; }
            if (!translations.TryGetValue(unit.Id, out var translation) || string.IsNullOrWhiteSpace(translation)) { results[k] = new(unit, UnitStatus.NotTranslated, null, null); continue; }
            if (protect != null && Any(protect, width, height, Inflate(unit.Bounds, Pad + 3))) { results[k] = new(unit, UnitStatus.Protected, translation, null); continue; }
            var background = Background(source, width, height, unit, text, protect);
            var mask = background == null ? null : GlyphMask(source, width, height, unit, background, out _, text, protect);
            if (background == null || mask == null) { results[k] = new(unit, UnitStatus.ComplexBackground, translation, null); continue; }
            ready.Add((k, unit, translation, background, mask, Typography.Measure(source, width, unit, mask.Core, background)));
        }
        // Stage F: bold is decided across the page, against its regular text.
        var bold = Typography.Bold([.. ready.Select(r => (r.Look, r.Unit.Text.Count(char.IsLetter)))]);
        bold = Typography.OneWeightPerRow([.. ready.Select(r => (r.Look, r.Unit.Text.Count(char.IsLetter)))], bold);
        for (var n = 0; n < ready.Count; n++)
        {
            var (k, unit, translation, background, mask, measured) = ready[n];
            var look = measured with { Bold = bold[n] };
            var annotation = Fit(source, width, height, unit, units, translation, look, background, text, protect, claimed);
            if (annotation == null) { results[k] = new(unit, UnitStatus.DoesNotFit, translation, null) { Look = look }; continue; }
            claimed.Add(new((int)annotation.Box.X, (int)annotation.Box.Y, (int)annotation.Box.Width, (int)annotation.Box.Height));
            // Validated and fitted: only now is the old text painted out.
            foreach (var i in mask.Pixels)
            {
                var (b, g, r) = background(i % width, i / width);
                pixels[i * 4] = b; pixels[i * 4 + 1] = g; pixels[i * 4 + 2] = r; pixels[i * 4 + 3] = 255;
                changed[i] = true;
            }
            results[k] = new(unit, UnitStatus.Replaced, translation, annotation) { Look = look };
        }
        return new(pixels, width, height, [.. results.Select(r => r!)], changed);
    }

    // ---- Background ------------------------------------------------------------------------------------------------
    internal delegate (byte B, byte G, byte R) BackgroundAt(int x, int y);

    /// <summary>The background behind a piece, from the pixels round and between its words (not text, not redaction):
    /// one colour when nearly all agree, else a smooth (linear) gradient when that explains them; else null.</summary>
    internal static BackgroundAt? Background(byte[] source, int width, int height, TextUnit unit, bool[] text, bool[]? protect)
    {
        var ring = Math.Clamp(unit.LineHeight / 3, 3, 10);
        var area = Clip(Inflate(unit.Bounds, ring), width, height);
        var samples = new List<(int X, int Y, byte B, byte G, byte R)>();
        for (var y = area.Y; y < area.Y + area.Height; y++)
            for (var x = area.X; x < area.X + area.Width; x++)
            {
                var i = y * width + x;
                if (text[i] || protect?[i] == true) continue;
                if (source[i * 4 + 3] != 255) return null; // See-through pictures are left alone.
                samples.Add((x, y, source[i * 4], source[i * 4 + 1], source[i * 4 + 2]));
            }
        if (samples.Count < 12) return null;
        byte Mid(Func<(int X, int Y, byte B, byte G, byte R), byte> c) { var v = samples.Select(c).OrderBy(b => b).ToArray(); return v[v.Length / 2]; }
        var (mb, mg, mr) = (Mid(s => s.B), Mid(s => s.G), Mid(s => s.R));
        if (Share(samples, (_, _) => (mb, mg, mr)) >= Plain) return (_, _) => (mb, mg, mr);
        // A gradient: each channel as a + b·x + c·y, by least squares, used only if it explains the background.
        var cx = samples.Average(s => s.X); var cy = samples.Average(s => s.Y);
        double sxx = 0, sxy = 0, syy = 0;
        foreach (var s in samples) { var dx = s.X - cx; var dy = s.Y - cy; sxx += dx * dx; sxy += dx * dy; syy += dy * dy; }
        var det = sxx * syy - sxy * sxy;
        if (Math.Abs(det) < 1e-6) return null;
        (double A, double Bx, double Cy) Plane(Func<(int X, int Y, byte B, byte G, byte R), byte> c)
        {
            var mean = samples.Average(s => (double)c(s)); double sx = 0, sy = 0;
            foreach (var s in samples) { var v = c(s) - mean; sx += v * (s.X - cx); sy += v * (s.Y - cy); }
            return (mean, (sx * syy - sy * sxy) / det, (sy * sxx - sx * sxy) / det);
        }
        var pb = Plane(s => s.B); var pg = Plane(s => s.G); var pr = Plane(s => s.R);
        static byte At((double A, double Bx, double Cy) p, double dx, double dy) => (byte)Math.Clamp(Math.Round(p.A + p.Bx * dx + p.Cy * dy), 0, 255);
        BackgroundAt gradient = (x, y) => (At(pb, x - cx, y - cy), At(pg, x - cx, y - cy), At(pr, x - cx, y - cy));
        // Stage E: row by row when that explains the background clearly better (a band of two tones, which a gradient
        // fits only roughly, leaving a smear of the middle tone where the two meet).
        var rows = Rows(samples, area);
        var fits = Share(samples, gradient) >= Plain;
        if (rows != null && (!fits || Error(samples, rows) < 0.5 * Error(samples, gradient))) return rows;
        return fits ? gradient : null;
    }
    private static double Error(List<(int X, int Y, byte B, byte G, byte R)> samples, BackgroundAt at) =>
        samples.Average(s => { var (b, g, r) = at(s.X, s.Y); return (double)Distance(s.B, s.G, s.R, b, g, r); });

    /// <summary>Stage E: a background that changes down the piece but not across it (a glossy button, a band of two
    /// tones): each row's colour is the middle of that row's samples either side of the text, rows without enough
    /// samples taking the nearest row that has them. Used only if it explains the background as well as the others must.</summary>
    private static BackgroundAt? Rows(List<(int X, int Y, byte B, byte G, byte R)> samples, Int32Rect area)
    {
        var rows = new (byte B, byte G, byte R)?[area.Height];
        foreach (var row in samples.GroupBy(s => s.Y - area.Y))
        {
            if (row.Count() < 4) continue;
            byte Mid(Func<(int X, int Y, byte B, byte G, byte R), byte> c) { var v = row.Select(c).OrderBy(b => b).ToArray(); return v[v.Length / 2]; }
            rows[row.Key] = (Mid(s => s.B), Mid(s => s.G), Mid(s => s.R));
        }
        if (rows.All(r => r == null)) return null;
        for (var pass = 0; pass < 2; pass++)
            for (var i = 0; i < rows.Length; i++)
                if (rows[i] == null)
                {
                    var j = Enumerable.Range(1, rows.Length).Select(d => pass == 0 ? i - d : i + d).FirstOrDefault(k => k >= 0 && k < rows.Length && rows[k] != null, -1);
                    if (j >= 0) rows[i] = rows[j];
                }
        if (rows.Any(r => r == null)) return null;
        var top = area.Y; var last = rows.Length - 1;
        BackgroundAt byRow = (_, y) => rows[Math.Clamp(y - top, 0, last)]!.Value;
        return Share(samples, byRow) >= Plain ? byRow : null;
    }
    private static double Share(List<(int X, int Y, byte B, byte G, byte R)> samples, BackgroundAt at)
    {
        var near = 0;
        foreach (var s in samples) { var (b, g, r) = at(s.X, s.Y); if (Distance(s.B, s.G, s.R, b, g, r) <= Noise) near++; }
        return near / (double)samples.Count;
    }
    private static int Distance(byte b1, byte g1, byte r1, byte b2, byte g2, byte r2) => Math.Max(Math.Abs(b1 - b2), Math.Max(Math.Abs(g1 - g2), Math.Abs(r1 - r2)));
    private static int Distance(byte[] source, int i, BackgroundAt background, int width)
    {
        var (b, g, r) = background(i % width, i / width);
        return Distance(source[i * 4], source[i * 4 + 1], source[i * 4 + 2], b, g, r);
    }

    // ---- Glyph mask ------------------------------------------------------------------------------------------------
    internal sealed record Mask(IReadOnlyList<int> Pixels, IReadOnlyList<int> Core);

    /// <summary>The old text's pixels: inside the word boxes (and their edge), those clearly unlike the background (the
    /// core), their anti-aliased fringe, and one pixel round them. Null when there is no clear text, or when the marks
    /// run out of the word boxes (a border, a box or an icon touching the text), so nothing nearby is painted over.</summary>
    internal static Mask? GlyphMask(byte[] source, int width, int height, TextUnit unit, BackgroundAt background, out int coreCount, bool[]? text = null, bool[]? protect = null)
    {
        coreCount = 0;
        var allowed = new bool[width * height];
        foreach (var w in unit.Words) Fill(allowed, width, height, Inflate(w, Pad));
        var area = Clip(Inflate(unit.Bounds, Pad), width, height);
        var strongest = 0;
        for (var y = area.Y; y < area.Y + area.Height; y++)
            for (var x = area.X; x < area.X + area.Width; x++)
                if (allowed[y * width + x]) strongest = Math.Max(strongest, Distance(source, y * width + x, background, width));
        if (strongest < 24) return null; // Nothing that reads as text against this background.
        var coreLevel = Math.Max(20, strongest * 45 / 100);
        var core = new List<int>(); var isCore = new bool[width * height];
        for (var y = area.Y; y < area.Y + area.Height; y++)
            for (var x = area.X; x < area.X + area.Width; x++)
            {
                var i = y * width + x;
                if (allowed[i] && Distance(source, i, background, width) >= coreLevel) { core.Add(i); isCore[i] = true; }
            }
        if (core.Count == 0) return null;
        // 3.6.1 DEF-02: a solid block among the marks (a bar or swatch inside a word box) is a graphic, not text: the piece
        // is left as it was rather than painting the graphic out.
        if (Blocks.Find(source, width, area, i => isCore[i]).Count > 0) return null;
        var inMask = new bool[width * height];
        // Fringe: unlike the background and within two pixels of the core; then one pixel more, all inside the boxes.
        for (var y = area.Y; y < area.Y + area.Height; y++)
            for (var x = area.X; x < area.X + area.Width; x++)
            {
                var i = y * width + x;
                if (!allowed[i] || isCore[i]) { if (isCore[i]) inMask[i] = true; continue; }
                if (Distance(source, i, background, width) > Noise && Near(isCore, width, height, x, y, 2)) inMask[i] = true;
            }
        // Stage E: and what joins on to it, inside the boxes or just past them (the rest of an accent on the box's edge,
        // an italic letter leaning out of its box), never into another piece's words or redaction.
        var lean = Math.Max(2, unit.LineHeight / 8);
        var reach = new bool[width * height];
        foreach (var w in unit.Words) Fill(reach, width, height, Inflate(w, Pad + lean));
        bool Open(int j) => allowed[j] || reach[j] && text?[j] != true && protect?[j] != true;
        var zone = Clip(Inflate(unit.Bounds, Pad + lean), width, height);
        var follow = new Stack<int>();
        for (var y = area.Y; y < area.Y + area.Height; y++)
            for (var x = area.X; x < area.X + area.Width; x++) if (inMask[y * width + x]) follow.Push(y * width + x);
        while (follow.Count > 0)
        {
            var i = follow.Pop(); int fx = i % width, fy = i / width;
            for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    int nx = fx + dx, ny = fy + dy, j = ny * width + nx;
                    if (nx < zone.X || ny < zone.Y || nx >= zone.X + zone.Width || ny >= zone.Y + zone.Height || inMask[j] || !Open(j)) continue;
                    if (Distance(source, j, background, width) > Noise) { inMask[j] = true; follow.Push(j); }
                }
        }
        var grown = (bool[])inMask.Clone();
        for (var y = zone.Y; y < zone.Y + zone.Height; y++)
            for (var x = zone.X; x < zone.X + zone.Width; x++)
                if (Open(y * width + x) && !inMask[y * width + x] && Near(inMask, width, height, x, y, 1)) grown[y * width + x] = true;
        // Marks reaching the edge of the boxes belong to something else as well: leave the piece alone.
        int edge = 0, touching = 0;
        for (var y = area.Y; y < area.Y + area.Height; y++)
            for (var x = area.X; x < area.X + area.Width; x++)
            {
                var i = y * width + x;
                if (!allowed[i]) continue;
                var outer = x == 0 || y == 0 || x == width - 1 || y == height - 1 || !allowed[i - 1] || !allowed[i + 1] || !allowed[i - width] || !allowed[i + width];
                if (!outer) continue;
                edge++; if (inMask[i] && Distance(source, i, background, width) > Noise) touching++;
            }
        if (edge == 0 || touching > edge * 0.12) return null;
        var pixels = new List<int>();
        for (var y = zone.Y; y < zone.Y + zone.Height; y++)
            for (var x = zone.X; x < zone.X + zone.Width; x++)
                if (grown[y * width + x]) pixels.Add(y * width + x);
        pixels.AddRange(Accents(source, width, height, unit, background, allowed, text, protect));
        if (TextUnits.Cjk(unit.Text)) pixels.AddRange(Strokes(source, width, height, unit, background, allowed, text, protect));
        coreCount = core.Count;
        return new(pixels, core);
    }
    /// <summary>Candidate 3: accents OCR left out of the word boxes (the stroke over an É): small marks just above a word,
    /// standing alone in the space there (not reaching its top or sides, so not a line or another row of text), clear of
    /// other pieces' words and of redaction, with one pixel round them.</summary>
    private static IEnumerable<int> Accents(byte[] source, int width, int height, TextUnit unit, BackgroundAt background, bool[] allowed, bool[]? text, bool[]? protect)
    {
        var h = Math.Max(1, unit.LineHeight);
        var found = new HashSet<int>();
        foreach (var w in unit.Words)
        {
            // Stage E: two pixels wider than the word, for an accent's fringe hanging past a narrow letter ("í").
            int x0 = Math.Max(0, w.X - Pad - 2), x1 = Math.Min(width, w.X + w.Width + Pad + 2), y1 = Math.Max(0, w.Y - Pad), y0 = Math.Max(0, y1 - (int)Math.Ceiling(0.45 * h));
            if (y1 - y0 < 2 || x1 - x0 < 2) continue;
            bool Mark(int x, int y) => !allowed[y * width + x] && Distance(source, y * width + x, background, width) > Noise;
            var seen = new bool[(x1 - x0) * (y1 - y0)];
            for (var sy = y0; sy < y1; sy++)
                for (var sx = x0; sx < x1; sx++)
                {
                    if (seen[(sy - y0) * (x1 - x0) + sx - x0] || !Mark(sx, sy)) continue;
                    var part = new List<int>(); var queue = new Queue<(int X, int Y)>(); queue.Enqueue((sx, sy)); seen[(sy - y0) * (x1 - x0) + sx - x0] = true;
                    var alone = true; var inText = false;
                    while (queue.Count > 0)
                    {
                        var (x, y) = queue.Dequeue(); part.Add(y * width + x);
                        if (y == y0 && y0 > 0 || x == x0 || x == x1 - 1 || protect?[y * width + x] == true) alone = false;
                        if (text?[y * width + x] == true) inText = true;
                        for (var dy = -1; dy <= 1; dy++)
                            for (var dx = -1; dx <= 1; dx++)
                            {
                                int nx = x + dx, ny = y + dy;
                                if (nx < x0 || ny < y0 || nx >= x1 || ny >= y1 || seen[(ny - y0) * (x1 - x0) + nx - x0] || !Mark(nx, ny)) continue;
                                seen[(ny - y0) * (x1 - x0) + nx - x0] = true; queue.Enqueue((nx, ny));
                            }
                    }
                    // Stage E: inside another piece's word box only when a clear row sets it apart from that piece's
                    // letters above (OCR boxes often reach below the ink).
                    if (inText)
                    {
                        var top = part.Min(i => i / width);
                        if (top < 2 || Enumerable.Range(x0, x1 - x0).Any(x => Distance(source, (top - 1) * width + x, background, width) > Noise)
                            || Enumerable.Range(x0, x1 - x0).Any(x => Distance(source, (top - 2) * width + x, background, width) > Noise)) alone = false;
                    }
                    if (!alone || part.Count > 0.2 * h * h) continue;
                    foreach (var i in part)
                        for (var dy = -1; dy <= 1; dy++)
                            for (var dx = -1; dx <= 1; dx++)
                            {
                                int nx = i % width + dx, ny = i / width + dy;
                                if (nx >= x0 && ny >= y0 && nx < x1 && ny < y1 && !allowed[ny * width + nx] && protect?[ny * width + nx] != true) found.Add(ny * width + nx);
                            }
                }
        }
        return found;
    }
    /// <summary>3.6.1 DEF-06: the parts of CJK characters OCR's word boxes leave out (a dot or a short stroke above, beside or
    /// between the boxes, apart from the rest of its character): small marks within a third of the line's height round a
    /// line (so the gaps between its word boxes too), standing alone there (not reaching the edge of that space, so not a rule, a border or another row of text),
    /// clear of every other piece's words and of redaction, with one pixel round them.</summary>
    private static IEnumerable<int> Strokes(byte[] source, int width, int height, TextUnit unit, BackgroundAt background, bool[] allowed, bool[]? text, bool[]? protect)
    {
        var h = Math.Max(1, unit.LineHeight); var reach = (int)Math.Ceiling(h / 3.0);
        var found = new HashSet<int>();
        foreach (var w in unit.Lines.Count > 0 ? unit.Lines : unit.Words)
        {
            int x0 = Math.Max(0, w.X - Pad - reach), x1 = Math.Min(width, w.X + w.Width + Pad + reach), y0 = Math.Max(0, w.Y - Pad - reach), y1 = Math.Min(height, w.Y + w.Height + Pad + reach);
            if (y1 - y0 < 2 || x1 - x0 < 2) continue;
            int sw = x1 - x0;
            bool Mark(int x, int y) => !allowed[y * width + x] && Distance(source, y * width + x, background, width) > Noise;
            var seen = new bool[sw * (y1 - y0)];
            for (var sy = y0; sy < y1; sy++)
                for (var sx = x0; sx < x1; sx++)
                {
                    if (seen[(sy - y0) * sw + sx - x0] || !Mark(sx, sy)) continue;
                    var part = new List<int>(); var queue = new Queue<(int X, int Y)>(); queue.Enqueue((sx, sy)); seen[(sy - y0) * sw + sx - x0] = true;
                    var alone = true;
                    while (queue.Count > 0)
                    {
                        var (x, y) = queue.Dequeue(); part.Add(y * width + x);
                        if (y == y0 && y0 > 0 || y == y1 - 1 && y1 < height || x == x0 && x0 > 0 || x == x1 - 1 && x1 < width
                            || protect?[y * width + x] == true || text?[y * width + x] == true) alone = false;
                        for (var dy = -1; dy <= 1; dy++)
                            for (var dx = -1; dx <= 1; dx++)
                            {
                                int nx = x + dx, ny = y + dy;
                                if (nx < x0 || ny < y0 || nx >= x1 || ny >= y1 || seen[(ny - y0) * sw + nx - x0] || !Mark(nx, ny)) continue;
                                seen[(ny - y0) * sw + nx - x0] = true; queue.Enqueue((nx, ny));
                            }
                    }
                    if (!alone || part.Count > 0.2 * h * h) continue;
                    foreach (var i in part)
                        for (var dy = -1; dy <= 1; dy++)
                            for (var dx = -1; dx <= 1; dx++)
                            {
                                int nx = i % width + dx, ny = i / width + dy;
                                if (nx >= x0 && ny >= y0 && nx < x1 && ny < y1 && !allowed[ny * width + nx] && protect?[ny * width + nx] != true && text?[ny * width + nx] != true) found.Add(ny * width + nx);
                            }
                }
        }
        return found;
    }
    private static bool Near(bool[] set, int width, int height, int x, int y, int reach)
    {
        for (var dy = -reach; dy <= reach; dy++)
            for (var dx = -reach; dx <= reach; dx++)
            {
                int nx = x + dx, ny = y + dy;
                if (nx >= 0 && ny >= 0 && nx < width && ny < height && set[ny * width + nx]) return true;
            }
        return false;
    }

    // ---- Style and fit ---------------------------------------------------------------------------------------------
    /// <summary>The translation as a text item where the old text was: its capitals' tops level with the old text's top,
    /// in a box as wide as the old text (or up to a quarter wider, over plain background only) and as deep as the space
    /// below allows. When that is too narrow, the box may run on over plain background (never over another piece's text
    /// or translation) before the text is made smaller. The size starts at the old text's (from its width, or its height
    /// when that is smaller) and shrinks to 70 % (never below 8 px) to fit, measured with the renderer that draws and
    /// exports text; null when it still doesn't fit or a word would have to be cut.</summary>
    internal static Annotation? Fit(byte[] source, int width, int height, TextUnit unit, IReadOnlyList<TextUnit> all, string translation, Look look,
        BackgroundAt background, bool[] text, bool[]? protect, IReadOnlyList<Int32Rect>? claimed = null)
    {
        var b = unit.Bounds; var h = Math.Max(1, unit.LineHeight);
        bool Clear(int x0, int y0, int x1, int y1)
        {
            if (x0 < 0 || y0 < 0 || x1 > width || y1 > height) return false;
            for (var y = y0; y < y1; y++)
                for (var x = x0; x < x1; x++)
                {
                    var i = y * width + x;
                    if (protect?[i] == true) return false;
                    // The piece's own old text is painted out, so its pixels (and their edge) don't block the new text.
                    if (text[i] && unit.Words.Any(w => Inside(Inflate(w, Pad), x, y))) continue;
                    if (text[i] || Distance(source, i, background, width) > Noise) return false;
                }
            return claimed == null || !claimed.Any(c => x0 < c.X + c.Width && c.X < x1 && y0 < c.Y + c.Height && c.Y < y1);
        }
        // 3.6.1 Stage 7 (H02, approved): where the translation runs on past the old text, it keeps a gap from anything
        // else drawn there (an arrow, a border, another piece's text or translation) of a quarter of the old text's line
        // height, at least two pixels. The old text's own place is not narrowed: the gap applies only to the space gained
        // beside or below it. In the gap, what counts is what is drawn (ink, graphics, the other pieces' words as OCR
        // boxed them), not the margin the text mask adds round every word.
        var gap = Clearance(h);
        bool Gap(int x0, int y0, int x1, int y1)
        {
            x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(width, x1); y1 = Math.Min(height, y1);
            for (var y = y0; y < y1; y++)
                for (var x = x0; x < x1; x++)
                {
                    var i = y * width + x;
                    if (protect?[i] == true) return false;
                    if (unit.Words.Any(w => Inside(Inflate(w, Pad), x, y))) continue;
                    if (Distance(source, i, background, width) > Noise) return false;
                    if (text[i] && all.Any(o => !ReferenceEquals(o, unit) && o.Words.Any(w => Inside(w, x, y)))) return false;
                }
            return claimed == null || !claimed.Any(c => x0 < c.X + c.Width && c.X < x1 && y0 < c.Y + c.Height && c.Y < y1);
        }
        // Space below: plain rows under the old text, up to half a line more for descenders and wrapping.
        var bottom = b.Y + b.Height;
        var maxBottom = Math.Min(height, bottom + (int)Math.Ceiling(h * (unit.Lines.Count > 1 ? 0.5 : 0.6)));
        while (bottom < maxBottom && Clear(b.X, bottom, b.X + b.Width, bottom + 1) && Gap(b.X, bottom + 1, b.X + b.Width, bottom + 1 + gap)) bottom++;
        // Width: the old text's, plus plain columns beside it (to the right, or both sides when centred).
        (int Left, int Right) Grow(int extra, AnnotationAlign align)
        {
            int left = b.X, right = b.X + b.Width;
            for (var n = 0; n < extra; n++)
            {
                var grew = false;
                if (align != AnnotationAlign.Left && left > 0 && Clear(left - 1, b.Y, left, bottom) && Gap(left - 1 - gap, b.Y, left - 1, bottom)) { left--; grew = true; n++; }
                if (align != AnnotationAlign.Right && n < extra && right < width && Clear(right, b.Y, right + 1, bottom) && Gap(right + 1, b.Y, right + 1 + gap, bottom)) { right++; grew = true; }
                if (!grew) break;
            }
            return (left, right);
        }
        // The boxes tried, in order: the old text's (a quarter wider at most); then, candidate 3, one running on into the
        // empty space beside it; then, for one line of left-aligned text with no room after it (a label before a
        // drop-down, a word between two boxes), one growing both ways, centred on the old text.
        var room = Math.Max(b.Width, 8 * h);
        var narrow = Grow((int)Math.Floor(b.Width * 0.25), unit.Align);
        var tries = new List<(int Left, int Right, AnnotationAlign Align, bool Trim, bool Both)> { (narrow.Left, narrow.Right, unit.Align, false, false) };
        var wide = Grow(room, unit.Align);
        if (wide != narrow) tries.Add((wide.Left, wide.Right, unit.Align, true, false));
        if (unit.Lines.Count == 1 && unit.Align == AnnotationAlign.Left)
        {
            var both = Grow(room, AnnotationAlign.Centre);
            if (both.Left < b.X) tries.Add((both.Left, both.Right, AnnotationAlign.Centre, true, true));
        }
        // One line of old text is kept to one line if any size or box allows: first where it was (made at most a sixth
        // smaller), then grown both ways; only then may the translation wrap.
        (bool OneLine, bool? Both, double Least)[] passes = unit.Lines.Count == 1 ? [(true, false, 0.85), (true, true, 0), (false, null, 0)] : [(false, null, 0)];
        // Stage F: the font and size measured on the old text's ink, its weight and slant; else Segoe UI, sized from the
        // old text's width or its height when that is smaller.
        var (font, measured) = Typography.Font(unit, look);
        var typeface = Typography.Face(font, look.Bold, look.Italic);
        var start = Math.Clamp(measured is { } m ? Math.Min(m, h / 0.7) : Math.Min(h / 0.8, SizeFromWidth(unit, typeface) ?? double.MaxValue), Annotation.MinFontSize, Annotation.MaxFontSize);
        var smallest = Math.Max(Math.Max(8, Annotation.MinFontSize), start * 0.7);
        foreach (var (oneLine, bothWays, least) in passes)
        for (var size = start; size >= Math.Max(smallest, least * start) - 1e-9; size = size > smallest ? Math.Max(smallest, size * 0.95) : 0)
        {
            foreach (var (left, right, align, trim, both) in tries)
            {
                if (bothWays is { } wanted && both != wanted) continue;
                var formatted = Measure(translation, typeface, size, right - left, align);
                if (oneLine && formatted.Height > Measure(translation, typeface, size, 1e6, align).Height + 0.5) continue;
                // Baseline to baseline (Stage F); without a measured baseline, the capitals' tops level with the box's top.
                // 3.6.1 DEF-06: under CJK text the measured line is the bottom of the ideographs' ink, which reaches a little
                // below the baseline Latin letters stand on.
                var top = Math.Max(0, (int)Math.Round(look.Baseline is { } line ? line - (look.Cjk ? Typography.IdeographDescent * size : 0) - formatted.Baseline : b.Y - (formatted.Baseline - typeface.CapsHeight * size)));
                var needed = (int)Math.Ceiling(formatted.Height) + 1;
                if (formatted.MinWidth <= right - left + 0.01 && top + needed <= Math.Max(bottom, b.Y + b.Height) + (int)Math.Ceiling(h * 0.35) && top + needed <= height)
                {
                    // A grown box is trimmed to the text (no narrower than the old text), placed as the text was
                    // aligned, so it claims no more of the empty space than it uses.
                    int x = left, w = right - left;
                    if (trim)
                    {
                        w = Math.Min(right - left, Math.Max(b.Width, (int)Math.Ceiling(formatted.Width) + 2));
                        x = align switch
                        {
                            AnnotationAlign.Right => right - w,
                            AnnotationAlign.Centre => Math.Clamp((int)Math.Round(b.X + b.Width / 2.0 - w / 2.0), left, right - w),
                            _ => left,
                        };
                    }
                    var hex = $"#{look.Foreground.R:X2}{look.Foreground.G:X2}{look.Foreground.B:X2}";
                    return new Annotation
                    {
                        Kind = AnnotationKind.Text, Box = new(x, top, w, needed), Text = translation, FontFamily = font,
                        FontSize = Math.Round(size, 2), Bold = look.Bold, Italic = look.Italic, Align = align, Color = hex,
                    };
                }
            }
            if (size <= smallest) break;
        }
        return null;
    }
    /// <summary>3.6.1 Stage 7: the least gap between a translation that runs past its old text and anything else drawn
    /// beside it: a quarter of the old text's line height (not the translation's size, which may be smaller), at least 2 px.</summary>
    internal static int Clearance(int lineHeight) => Math.Max(2, (int)Math.Ceiling(0.25 * Math.Max(1, lineHeight)));

    /// <summary>The size at which the old text, set in the font that will draw the translation, is as wide as it was on
    /// screen; null for text too short to tell by (an OCR line height includes accents and tails, so is often too big).</summary>
    internal static double? SizeFromWidth(TextUnit unit, Typeface typeface)
    {
        if (unit.Text.Count(char.IsLetterOrDigit) < 4) return null;
        var single = new FormattedText(unit.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 100, Brushes.Black, 1.0).WidthIncludingTrailingWhitespace;
        var shown = unit.Lines.Sum(l => (double)l.Width) + 0.25 * unit.LineHeight * (unit.Lines.Count - 1);
        return single <= 0 ? null : 100 * shown / single;
    }
    /// <summary>The text laid out as the renderer lays out a text item (one media pixel per unit).</summary>
    internal static FormattedText Measure(string text, Typeface typeface, double size, double width, AnnotationAlign align) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, Brushes.Black, 1.0)
        {
            MaxTextWidth = Math.Max(1, width),
            TextAlignment = align switch { AnnotationAlign.Centre => TextAlignment.Center, AnnotationAlign.Right => TextAlignment.Right, _ => TextAlignment.Left },
        };

    // ---- Rectangles ------------------------------------------------------------------------------------------------
    internal static Int32Rect Inflate(Int32Rect r, int by) => new(r.X - by, r.Y - by, r.Width + 2 * by, r.Height + 2 * by);
    internal static Int32Rect Clip(Int32Rect r, int width, int height)
    {
        int left = Math.Clamp(r.X, 0, width), top = Math.Clamp(r.Y, 0, height), right = Math.Clamp(r.X + r.Width, 0, width), bottom = Math.Clamp(r.Y + r.Height, 0, height);
        return new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }
    private static bool Inside(Int32Rect r, int x, int y) => x >= r.X && y >= r.Y && x < r.X + r.Width && y < r.Y + r.Height;
    private static void Fill(bool[] set, int width, int height, Int32Rect r)
    {
        var c = Clip(r, width, height);
        for (var y = c.Y; y < c.Y + c.Height; y++) for (var x = c.X; x < c.X + c.Width; x++) set[y * width + x] = true;
    }
    private static bool Any(bool[] set, int width, int height, Int32Rect r)
    {
        var c = Clip(r, width, height);
        for (var y = c.Y; y < c.Y + c.Height; y++) for (var x = c.X; x < c.X + c.Width; x++) if (set[y * width + x]) return true;
        return false;
    }
}
