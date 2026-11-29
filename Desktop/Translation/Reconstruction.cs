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
internal sealed record TextUnit(string Id, string Text, Int32Rect Bounds, IReadOnlyList<Int32Rect> Lines, IReadOnlyList<Int32Rect> Words, int LineHeight, AnnotationAlign Align);

internal static class TextUnits
{
    private sealed record Segment(string Text, Int32Rect Box, IReadOnlyList<Int32Rect> Words);

    public static IReadOnlyList<TextUnit> From(RecognitionResult result)
    {
        var units = new List<TextUnit>();
        foreach (var block in result.Blocks.OrderBy(b => b.ReadingOrder))
        {
            List<Segment>? current = null; var lastSingle = false;
            foreach (var line in block.Lines)
            {
                var segments = Segments(line);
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
    private static List<Segment> Segments(RecognizedLine line)
    {
        var words = line.Words.Where(w => w.Text.Trim().Length > 0 && w.Bounds.Width > 0 && w.Bounds.Height > 0).OrderBy(w => w.Bounds.X).ToList();
        if (words.Count == 0)
            return line.Text.Trim().Length > 0 && line.Bounds.Width > 0 && line.Bounds.Height > 0 ? [new(line.Text.Trim(), line.Bounds, [line.Bounds])] : [];
        var height = Math.Max(line.Bounds.Height, Median(words.Select(w => w.Bounds.Height)));
        var result = new List<Segment>(); var group = new List<RecognizedWord>();
        void Close()
        {
            if (group.Count == 0) return;
            var boxes = group.Select(w => w.Bounds).ToList();
            result.Add(new(JoinWords(group.Select(w => w.Text.Trim())), Union(boxes), boxes));
            group = [];
        }
        foreach (var word in words)
        {
            // What OCR makes of a control's glyph (a drop-down arrow, a tick box, a bullet) separates pieces and is
            // never part of one, so its pixels are not painted over.
            if (ControlGlyph(word.Text)) { Close(); continue; }
            if (group.Count > 0 && word.Bounds.X - (group[^1].Bounds.X + group[^1].Bounds.Width) > 1.5 * height) Close();
            group.Add(word);
        }
        Close();
        return result;
    }
    internal static bool ControlGlyph(string text)
    {
        var t = text.Trim();
        return t.Length is > 0 and <= 3 && t.All(c => "~|{}[]©®@•○●◯⊕¦".Contains(c));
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
        units.Add(new("u" + (units.Count + 1).ToString(CultureInfo.InvariantCulture), text, Union(lines), lines, [.. segments.SelectMany(s => s.Words)], Median(lines.Select(l => l.Height)), align));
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
    private static bool NoSpace(char c) => c is >= '　' and <= 'ヿ' or >= '㐀' and <= '鿿' or >= '豈' and <= '﫿' or >= '＀' and <= '￯';
    internal static int Median(IEnumerable<int> values) { var v = values.OrderBy(x => x).ToArray(); return v.Length == 0 ? 0 : v[v.Length / 2]; }
    internal static Int32Rect Union(IReadOnlyList<Int32Rect> boxes)
    {
        int left = boxes.Min(b => b.X), top = boxes.Min(b => b.Y), right = boxes.Max(b => b.X + b.Width), bottom = boxes.Max(b => b.Y + b.Height);
        return new(left, top, right - left, bottom - top);
    }
}

/// <summary>Why a piece of text was or wasn't replaced.</summary>
internal enum UnitStatus { Replaced, NotTranslated, Excluded, Protected, ComplexBackground, DoesNotFit }

internal sealed record UnitResult(TextUnit Unit, UnitStatus Status, string? Translation, Annotation? Text)
{
    public string Reason => Status switch
    {
        UnitStatus.Replaced => "translated",
        UnitStatus.NotTranslated => "not translated",
        UnitStatus.Excluded => "left out",
        UnitStatus.Protected => "next to a redaction, so left as it was",
        UnitStatus.ComplexBackground => "on a background TRT can't safely repaint",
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
    public static ReconstructionResult Run(byte[] source, int width, int height, IReadOnlyList<TextUnit> units,
        IReadOnlyDictionary<string, string> translations, IReadOnlySet<string> excluded, bool[]? protect)
    {
        if (source.Length != checked(width * height * 4)) throw new ArgumentException("The picture's size doesn't match its pixels.");
        if (protect != null && protect.Length != width * height) throw new ArgumentException("The protected area doesn't match the picture.");
        var pixels = (byte[])source.Clone();
        var changed = new bool[width * height];
        // Every word box (with its edge) of every piece: never sampled as background.
        var text = new bool[width * height];
        foreach (var u in units) foreach (var w in u.Words) Fill(text, width, height, Inflate(w, Pad));
        var results = new List<UnitResult>();
        foreach (var unit in units)
        {
            if (excluded.Contains(unit.Id)) { results.Add(new(unit, UnitStatus.Excluded, null, null)); continue; }
            if (!translations.TryGetValue(unit.Id, out var translation) || string.IsNullOrWhiteSpace(translation)) { results.Add(new(unit, UnitStatus.NotTranslated, null, null)); continue; }
            if (protect != null && Any(protect, width, height, Inflate(unit.Bounds, Pad + 3))) { results.Add(new(unit, UnitStatus.Protected, translation, null)); continue; }
            var background = Background(source, width, height, unit, text, protect);
            var mask = background == null ? null : GlyphMask(source, width, height, unit, background, out var core);
            if (background == null || mask == null) { results.Add(new(unit, UnitStatus.ComplexBackground, translation, null)); continue; }
            var (foreground, bold) = Style(source, width, unit, mask.Core, background);
            var annotation = Fit(source, width, height, unit, units, translation, foreground, bold, background, text, protect);
            if (annotation == null) { results.Add(new(unit, UnitStatus.DoesNotFit, translation, null)); continue; }
            // Validated and fitted: only now is the old text painted out.
            foreach (var i in mask.Pixels)
            {
                var (b, g, r) = background(i % width, i / width);
                pixels[i * 4] = b; pixels[i * 4 + 1] = g; pixels[i * 4 + 2] = r; pixels[i * 4 + 3] = 255;
                changed[i] = true;
            }
            results.Add(new(unit, UnitStatus.Replaced, translation, annotation));
        }
        return new(pixels, width, height, results, changed);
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
        return Share(samples, gradient) >= Plain ? gradient : null;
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
    internal static Mask? GlyphMask(byte[] source, int width, int height, TextUnit unit, BackgroundAt background, out int coreCount)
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
        var inMask = new bool[width * height];
        // Fringe: unlike the background and within two pixels of the core; then one pixel more, all inside the boxes.
        for (var y = area.Y; y < area.Y + area.Height; y++)
            for (var x = area.X; x < area.X + area.Width; x++)
            {
                var i = y * width + x;
                if (!allowed[i] || isCore[i]) { if (isCore[i]) inMask[i] = true; continue; }
                if (Distance(source, i, background, width) > Noise && Near(isCore, width, height, x, y, 2)) inMask[i] = true;
            }
        var grown = (bool[])inMask.Clone();
        for (var y = area.Y; y < area.Y + area.Height; y++)
            for (var x = area.X; x < area.X + area.Width; x++)
                if (allowed[y * width + x] && !inMask[y * width + x] && Near(inMask, width, height, x, y, 1)) grown[y * width + x] = true;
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
        for (var y = area.Y; y < area.Y + area.Height; y++)
            for (var x = area.X; x < area.X + area.Width; x++)
                if (grown[y * width + x]) pixels.Add(y * width + x);
        coreCount = core.Count;
        return new(pixels, core);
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
    /// <summary>The text colour (the middle of the strongest quarter of the core pixels, so anti-aliased edges don't
    /// lighten it) and whether it looks bold (much ink for its height).</summary>
    internal static (Color Foreground, bool Bold) Style(byte[] source, int width, TextUnit unit, IReadOnlyList<int> core, BackgroundAt background)
    {
        var strongest = core.OrderByDescending(i => Distance(source, i, background, width)).Take(Math.Max(1, core.Count / 4)).ToArray();
        byte Mid(int channel) { var v = strongest.Select(i => source[i * 4 + channel]).OrderBy(b => b).ToArray(); return v[v.Length / 2]; }
        var ink = core.Count / (double)Math.Max(1, unit.Words.Sum(w => (long)w.Width * w.Height));
        return (Color.FromRgb(Mid(2), Mid(1), Mid(0)), ink > 0.30);
    }

    /// <summary>The translation as a text item where the old text was: its capitals' tops level with the old text's top,
    /// in a box as wide as the old text (or up to a quarter wider, over plain background only) and as deep as the space
    /// below allows. Shrinks to 70 % (never below 8 px) to fit, measured with the renderer that draws and exports text;
    /// null when it still doesn't fit or a word would have to be cut.</summary>
    internal static Annotation? Fit(byte[] source, int width, int height, TextUnit unit, IReadOnlyList<TextUnit> all, string translation, Color foreground, bool bold,
        BackgroundAt background, bool[] text, bool[]? protect)
    {
        var b = unit.Bounds; var h = Math.Max(1, unit.LineHeight);
        bool Clear(int x0, int y0, int x1, int y1)
        {
            if (x0 < 0 || y0 < 0 || x1 > width || y1 > height) return false;
            for (var y = y0; y < y1; y++)
                for (var x = x0; x < x1; x++)
                {
                    var i = y * width + x;
                    if (protect?[i] == true || Distance(source, i, background, width) > Noise) return false;
                    if (text[i] && !unit.Words.Any(w => Inside(Inflate(w, Pad), x, y))) return false;
                }
            return true;
        }
        // Space below: plain rows under the old text, up to half a line more for descenders and wrapping.
        var bottom = b.Y + b.Height;
        var maxBottom = Math.Min(height, bottom + (int)Math.Ceiling(h * (unit.Lines.Count > 1 ? 0.5 : 0.6)));
        while (bottom < maxBottom && Clear(b.X, bottom, b.X + b.Width, bottom + 1)) bottom++;
        // Width: the old text's, plus plain columns beside it (to the right, or both sides when centred).
        int left = b.X, right = b.X + b.Width, extra = (int)Math.Floor(b.Width * 0.25);
        for (var n = 0; n < extra; n++)
        {
            var grew = false;
            if (unit.Align != AnnotationAlign.Left && left > 0 && Clear(left - 1, b.Y, left, bottom)) { left--; grew = true; n++; }
            if (unit.Align != AnnotationAlign.Right && n < extra && right < width && Clear(right, b.Y, right + 1, bottom)) { right++; grew = true; }
            if (!grew) break;
        }
        var typeface = new Typeface(new FontFamily(Font), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal, new FontFamily(Font));
        var start = Math.Clamp(h / 0.8, Annotation.MinFontSize, Annotation.MaxFontSize);
        var smallest = Math.Max(Math.Max(8, Annotation.MinFontSize), start * 0.7);
        for (var size = start; size >= smallest - 1e-9; size = size > smallest ? Math.Max(smallest, size * 0.95) : 0)
        {
            var formatted = Measure(translation, typeface, size, right - left, unit.Align);
            var capsTop = formatted.Baseline - typeface.CapsHeight * size;
            var top = Math.Max(0, (int)Math.Round(b.Y - capsTop));
            var needed = (int)Math.Ceiling(formatted.Height) + 1;
            if (formatted.MinWidth <= right - left + 0.01 && top + needed <= Math.Max(bottom, b.Y + b.Height) + (int)Math.Ceiling(h * 0.35) && top + needed <= height)
            {
                var hex = $"#{foreground.R:X2}{foreground.G:X2}{foreground.B:X2}";
                return new Annotation
                {
                    Kind = AnnotationKind.Text, Box = new(left, top, right - left, needed), Text = translation, FontFamily = Font,
                    FontSize = Math.Round(size, 2), Bold = bold, Align = unit.Align, Color = hex,
                };
            }
            if (size <= smallest) break;
        }
        return null;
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
