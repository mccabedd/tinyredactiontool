using System.Globalization;
using System.Windows;
using System.Windows.Media;
using TinyRedaction.Desktop.Ocr;

namespace TinyRedaction.Desktop.Translation;

/// <summary>3.6.0 quality Stage F: what the old text looked like, measured on its glyph mask. Colour from the core
/// without the coloured fringe of ClearType; the strokes' thickness against the size (bold is decided across the page);
/// the slant (italic) from the shear that lines the strokes up best; the baseline and the x-height or cap height from
/// the rows of ink; and the font (one of a few Windows fonts) whose width agrees best with that height.</summary>
/// <param name="Plateau">The height of the band most letters fill: x-height when <paramref name="Small"/>, else cap height.</param>
internal sealed record Look(Color Foreground, double Weight, double Slant, double SlantGain, double? Baseline, double? Plateau, bool Small)
{
    /// <summary>Leaning right by a font's italic angle (5-20°), clearly better lined up than upright.</summary>
    public bool Italic => Slant >= Typography.ItalicFrom && SlantGain >= Typography.ItalicGain;
    public bool Bold { get; init; }
    /// <summary>The font the translation is set in (the page's).</summary>
    public string Font { get; init; } = Reconstruction.Font;
    /// <summary>The strokes' thickness across, in pixels.</summary>
    public double Stroke { get; init; }
    /// <summary>3.6.1 DEF-06: the old text is Chinese, Japanese or Korean. Its <see cref="Plateau"/> is then the ink height of
    /// the first line and <see cref="Baseline"/> the bottom of that ink.</summary>
    public bool Cjk { get; init; }
}

internal static class Typography
{
    internal const double ItalicFrom = 5.5, ItalicGain = 1.12;
    /// <summary>Bold: strokes this much heavier than the page's regular text (its lighter quarter), or than a typical
    /// regular weight (strokes about a tenth of the size, in linear light) when the page doesn't say.</summary>
    internal const double HeavierBy = 1.33, RegularWeight = 0.1, MinStroke = 1.05;
    // The translation is set in Segoe UI. Telling the page's own font from its text's x-height and widths was tried
    // (3.6.0 quality F) and not kept: anti-aliased x-heights differ by less than the fonts do, so pages in Arial, Verdana
    // and Segoe UI were taken for one another (see docs/GRAB-TRANSLATE-QUALITY-RESULTS.md).

    internal static Typeface Face(string font, bool bold, bool italic) =>
        new(new FontFamily(font), italic ? FontStyles.Italic : FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal, new FontFamily(Reconstruction.Font));

    /// <summary>3.6.1 DEF-06: how much of the em square ideographs fill, top to bottom, and how far their ink reaches below
    /// the baseline Latin letters stand on (a share of the em), in the fonts CJK text is shown in.</summary>
    internal const double IdeographHeight = 0.9, IdeographDescent = 0.1;

    internal static Look Measure(byte[] source, int width, TextUnit unit, IReadOnlyList<int> core, Reconstruction.BackgroundAt? background = null)
    {
        if (TextUnits.Cjk(unit.Text)) return MeasureCjk(source, width, unit, core, background);
        // Light or dark text: against the background when it is known (a thin light core is mostly its grey edges, which
        // would make it look like dark text), else by the core's own pixels.
        bool? light = null;
        if (background != null && core.Count > 0)
        {
            var (bb, bg, br) = background(unit.Bounds.X + unit.Bounds.Width / 2, unit.Bounds.Y + unit.Bounds.Height / 2);
            light = core.Average(i => source[i * 4] + 2 * source[i * 4 + 1] + source[i * 4 + 2]) > bb + 2 * bg + br;
        }
        var colour = Colour(source, core, light);
        var line = Line(width, unit, core);
        // Slant from how much of each pixel is ink when the background is known (small text's core is too thin to say).
        var cover = background == null ? null : Coverage(source, width, unit, colour, background);
        var (slant, gain) = Slant(width, unit, cover ?? [.. core.Select(i => (i % width, i / width, 1.0))]);
        // Size from the rows of ink: x-height when most letters stop at it (a, e, n, o...), cap height when most reach
        // higher (capitals, figures, b, d, h, k, l...); when neither is clearly most, the height doesn't say.
        var shorter = unit.Text.Count(IsShort); var taller = unit.Text.Count(c => char.IsLetterOrDigit(c) && !IsShort(c));
        var small = shorter > taller;
        if (shorter == taller || shorter + taller < 3) line = null;
        double? HeightSize(Typeface t) => line is { } l ? l.Plateau / (small ? t.XHeight : t.CapsHeight) : null;
        // Strokes against the size (Segoe UI's, before a font is chosen): the middle length of the core's runs across.
        var stroke = cover == null ? CoreStroke(width, core) : Stroke(width, unit, cover);
        var regular = Face(Reconstruction.Font, false, false);
        var fromWidth = Reconstruction.SizeFromWidth(unit, regular);
        // A height far from what the width says was misread (a crossbar taken for the letters' tops): not used.
        if (HeightSize(regular) is { } hs && fromWidth is { } check && Math.Abs(check - hs) > 0.25 * Math.Max(check, hs)) line = null;
        var sizeForWeight = HeightSize(regular) ?? Math.Max(1, unit.LineHeight) / 0.8;
        if (fromWidth is { } fw && fw < sizeForWeight) sizeForWeight = Math.Max(fw, 0.8 * sizeForWeight);
        return new(colour, stroke / Math.Max(1, sizeForWeight), slant, gain, line?.Baseline, line?.Plateau, small) { Stroke = stroke };
    }

    /// <summary>3.6.1 DEF-06: Chinese, Japanese and Korean text. Ideographs have no x-height, cap height or slant to measure:
    /// the size is the em the ink of the first line fills (<see cref="IdeographHeight"/>), and the text is never taken for
    /// italic (these scripts have none; the slant measure only lines up Latin stems).</summary>
    private static Look MeasureCjk(byte[] source, int width, TextUnit unit, IReadOnlyList<int> core, Reconstruction.BackgroundAt? background)
    {
        bool? light = null;
        if (background != null && core.Count > 0)
        {
            var (bb, bg, br) = background(unit.Bounds.X + unit.Bounds.Width / 2, unit.Bounds.Y + unit.Bounds.Height / 2);
            light = core.Average(i => source[i * 4] + 2 * source[i * 4 + 1] + source[i * 4 + 2]) > bb + 2 * bg + br;
        }
        var colour = Colour(source, core, light);
        var cover = background == null ? null : Coverage(source, width, unit, colour, background);
        var stroke = cover == null ? CoreStroke(width, core) : Stroke(width, unit, cover);
        var ink = Ink(width, unit, core);
        var size = ink is { } i ? i.Height / IdeographHeight : Math.Max(1, unit.LineHeight) / IdeographHeight;
        return new(colour, stroke / Math.Max(1, size), 0, 1, ink?.Bottom, ink?.Height, false) { Stroke = stroke, Cjk = true };
    }

    // The first line's ink, top to bottom: the rows of the core inside the line (a row needs two pixels, so a stray pixel
    // of the fringe does not count).
    private static (double Bottom, double Height)? Ink(int width, TextUnit unit, IReadOnlyList<int> core)
    {
        var first = unit.Lines.Count > 0 ? unit.Lines[0] : unit.Bounds;
        int y0 = first.Y - 3, y1 = first.Y + first.Height + 3;
        var counts = new int[y1 - y0];
        foreach (var i in core)
        {
            int x = i % width, y = i / width;
            if (y >= y0 && y < y1 && x >= first.X - 3 && x < first.X + first.Width + 3) counts[y - y0]++;
        }
        var top = Array.FindIndex(counts, c => c >= 2); var bottom = Array.FindLastIndex(counts, c => c >= 2);
        if (top < 0 || bottom - top + 1 < 4) return null;
        return (y0 + bottom + 1, bottom - top + 1);
    }

    // Small letters whose bodies stop at the x-height (accents and dots above it are small).
    private static bool IsShort(char c)
    {
        if (!char.IsLower(c)) return false;
        var plain = c.ToString().Normalize(System.Text.NormalizationForm.FormD)[0];
        return "bdfhkltðþß".IndexOf(plain) < 0;
    }

    private static double CoreStroke(int width, IReadOnlyList<int> core)
    {
        var runs = new List<int>(); var run = 0;
        for (var k = 0; k < core.Count; k++)
        {
            run++;
            if (k == core.Count - 1 || core[k + 1] != core[k] + 1 || core[k + 1] % width == 0) { runs.Add(run); run = 0; }
        }
        runs.Sort();
        return runs.Count == 0 ? 0 : runs[runs.Count / 2];
    }

    // The strokes' thickness across: along each row of the words, how much of each pixel is ink (between the background
    // and the text colour), summed over each run of ink; the middle run. Light text on dark is measured in linear light and
    // dark text on light as stored: text is drawn so its edges look alike either way, which makes light text spread in
    // stored values (and dark text in linear light).
    private static double Stroke(int width, TextUnit unit, IReadOnlyList<(int X, int Y, double C)> cover)
    {
        var runs = new List<double>(); var run = 0.0; var (lastX, lastY) = (-2, -2);
        foreach (var (x, y, c) in cover)
        {
            if (x != lastX + 1 || y != lastY) { if (run >= 0.6) runs.Add(run); run = 0; }
            run += c; (lastX, lastY) = (x, y);
        }
        if (run >= 0.6) runs.Add(run);
        runs.Sort();
        return runs.Count == 0 ? 0 : runs[runs.Count / 2];
    }

    // How much of each pixel in the words' boxes is ink, row by row (pixels under 0.12 left out).
    private static List<(int X, int Y, double C)> Coverage(byte[] s, int width, TextUnit unit, Color ink, Reconstruction.BackgroundAt background)
    {
        static double Lin(byte v) { var c = v / 255.0; return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
        var middle = unit.Bounds; var (mb, mg, mr) = background(middle.X + middle.Width / 2, middle.Y + middle.Height / 2);
        var light = ink.R + 2 * ink.G + ink.B > mr + 2 * mg + mb;
        double L(byte v) => light ? Lin(v) : v / 255.0;
        var cover = new List<(int, int, double)>();
        var height = s.Length / 4 / width;
        foreach (var w in unit.Words)
            for (var y = Math.Max(0, w.Y); y < Math.Min(height, w.Y + w.Height); y++)
                for (var x = Math.Max(0, w.X - 1); x <= Math.Min(width - 1, w.X + w.Width); x++)
                {
                    var i = y * width + x; var (bb, bg, br) = background(x, y);
                    double num = 0, den = 0;
                    foreach (var (p, b, f) in new[] { (s[i * 4], bb, ink.B), (s[i * 4 + 1], bg, ink.G), (s[i * 4 + 2], br, ink.R) })
                    {
                        var d = L(f) - L(b); num += (L(p) - L(b)) * d; den += d * d;
                    }
                    var c = den < 1e-4 ? 0 : Math.Clamp(num / den, 0, 1);
                    if (c >= 0.12) cover.Add((x, y, c));
                }
        return cover;
    }

    /// <summary>The font and size: the size the font's x-height (or cap height) gives for the old text's, or the size
    /// its width gives (the more exact) when the two are near.</summary>
    internal static (string Font, double? Size) Font(TextUnit unit, Look look) => (look.Font, look.Cjk ? CjkSize(unit, look) : Fit(unit, look, look.Font).Size);

    /// <summary>3.6.1 DEF-06: the translation of CJK text is set at the old text's em, never larger: the em its ink fills,
    /// or the em its characters' spacing gives when that is a little smaller (one ideograph is one em wide).</summary>
    private static double? CjkSize(TextUnit unit, Look look)
    {
        if (look.Plateau is not { } ink) return null;
        var byHeight = ink / IdeographHeight;
        return Reconstruction.SizeFromWidth(unit, Face(look.Font, false, false)) is { } w && w < byHeight && w >= 0.8 * byHeight ? w : byHeight;
    }

    /// <summary>3.6.1 DEF-06: pieces of CJK text side by side on one row (a table's header, a menu) at one size share one
    /// weight: the weight most of their letters were measured at. Measured one by one, a short heading of dense ideographs
    /// and one of open ones fall either side of the line between regular and bold.</summary>
    internal static bool[] OneWeightPerRow(IReadOnlyList<(Look Look, int Letters)> pieces, bool[] bold)
    {
        var result = (bool[])bold.Clone(); var done = new bool[pieces.Count];
        for (var a = 0; a < pieces.Count; a++)
        {
            if (done[a] || pieces[a].Look is not { Cjk: true, Baseline: { } line, Plateau: { } height }) continue;
            var row = Enumerable.Range(a, pieces.Count - a).Where(b => !done[b] && pieces[b].Look is { Cjk: true, Baseline: { } l, Plateau: { } h }
                && Math.Abs(l - line) <= 0.25 * Math.Max(h, height) && Math.Max(h, height) <= 1.25 * Math.Min(h, height)).ToList();
            foreach (var b in row) done[b] = true;
            if (row.Count < 2) continue;
            var heavy = row.Where(b => bold[b]).Sum(b => Math.Max(1, pieces[b].Letters)); var all = row.Sum(b => Math.Max(1, pieces[b].Letters));
            if (2 * heavy == all) continue;
            foreach (var b in row) result[b] = 2 * heavy > all;
        }
        return result;
    }

    private static (double Error, double? Size) Fit(TextUnit unit, Look look, string font)
    {
        if (look.Plateau is not { } plateau) return (double.MaxValue, null);
        var face = Face(font, look.Bold, look.Italic);
        var byHeight = plateau / (look.Small ? face.XHeight : face.CapsHeight);
        if (Reconstruction.SizeFromWidth(unit, face) is not { } w) return (double.MaxValue, byHeight);
        return (Math.Abs(w - byHeight) / byHeight, Math.Abs(w - byHeight) <= 0.2 * byHeight ? (double?)w : null);
    }

    /// <summary>Bold across the page: a piece is bold when its strokes are clearly heavier for its size than the page's
    /// regular text (the lighter pieces). With too few pieces to tell, or a page with nothing clearly regular, by the
    /// thickness alone.</summary>
    internal static bool[] Bold(IReadOnlyList<(Look Look, int Letters)> pieces)
    {
        // Small text is drawn with strokes of at least a pixel whatever its weight, so a stroke must also clear a pixel
        // and a third to count as bold.
        static bool Heavy(Look l, double regular) => l.Weight >= HeavierBy * regular && l.Stroke >= HeavierBy * MinStroke;
        var measured = pieces.Where(p => p.Letters >= 3 && p.Look.Weight > 0).Select(p => p.Look.Weight).OrderBy(w => w).ToList();
        var page = measured.Count < 4 ? double.NaN : measured[(int)Math.Floor((measured.Count - 1) * 0.25)];
        // Too few pieces, or nothing on the page clearly regular: against a typical regular weight.
        if (double.IsNaN(page) || page >= RegularWeight * HeavierBy) page = RegularWeight;
        return [.. pieces.Select(p => Heavy(p.Look, Math.Max(page, 0.7 * RegularWeight)))];
    }

    // The middle colour of the strongest quarter of the core, leaving out pixels tinted unlike the rest (the red and
    // blue edges ClearType gives grey text).
    private static Color Colour(byte[] s, IReadOnlyList<int> core, bool? light = null)
    {
        static int Mid(IEnumerable<int> v) { var a = v.OrderBy(x => x).ToArray(); return a[a.Length / 2]; }
        var ranked = core.ToArray();
        // Tint: red less green, green less blue.
        int Rg(int i) => s[i * 4 + 2] - s[i * 4 + 1];
        int Gb(int i) => s[i * 4 + 1] - s[i * 4];
        var rg = Mid(ranked.Select(Rg)); var gb = Mid(ranked.Select(Gb));
        var clean = ranked.Where(i => Math.Abs(Rg(i) - rg) <= 20 && Math.Abs(Gb(i) - gb) <= 20).ToArray();
        if (clean.Length < Math.Max(1, ranked.Length / 8)) clean = ranked;
        return Strongest(s, clean, light);
    }
    private static Color Strongest(byte[] s, int[] pixels, bool? light = null)
    {
        // The strongest are those farthest from the core's own lightest pixels (the edge, nearest the background).
        int Luma(int i) => s[i * 4] + 2 * s[i * 4 + 1] + s[i * 4 + 2];
        var lumas = pixels.Select(Luma).OrderBy(v => v).ToArray();
        var dark = light is { } l ? !l : lumas[lumas.Length / 2] <= (lumas[0] + lumas[^1]) / 2; // dark ink mostly
        var strongest = (dark ? pixels.OrderBy(Luma) : pixels.OrderByDescending(Luma)).Take(Math.Max(1, pixels.Length / 4)).ToArray();
        byte Mid(int channel) { var v = strongest.Select(i => s[i * 4 + channel]).OrderBy(b => b).ToArray(); return v[v.Length / 2]; }
        return Color.FromRgb(Mid(2), Mid(1), Mid(0));
    }

    // The first line's baseline (the bottom of the rows most letters reach, so not descenders) and the height of the
    // band most letters fill (x-height, or cap height for capitals and figures), from the rows of the core.
    private static (double Baseline, double Plateau)? Line(int width, TextUnit unit, IReadOnlyList<int> core)
    {
        var first = unit.Lines.Count > 0 ? unit.Lines[0] : unit.Bounds;
        int y0 = first.Y - 3, y1 = first.Y + first.Height + 3;
        var counts = new int[y1 - y0];
        foreach (var i in core)
        {
            int x = i % width, y = i / width;
            if (y >= y0 && y < y1 && x >= first.X - 3 && x < first.X + first.Width + 3) counts[y - y0]++;
        }
        var max = counts.Max();
        if (max < 3) return null;
        var bottom = Array.FindLastIndex(counts, c => c >= 0.35 * max);
        // The band's top: the sharpest rise in ink going down (the tops of the small letters, or of the capitals), not
        // where the stems alone leave the middle rows thinner.
        var top = -1; var rise = 0.0;
        for (var r = 1; r <= bottom - 2; r++)
        {
            var step = counts[r] + 0.5 * counts[Math.Min(r + 1, bottom)] - 1.5 * counts[r - 1];
            if (step > rise) (top, rise) = (r, step);
        }
        if (top < 0) return null;
        var full = Math.Max(1.0, counts[top]);
        // The bottom row may be part covered (anti-aliasing): the baseline is that far down it; the same for the top.
        var lower = Math.Clamp(counts[bottom] / (double)Math.Max(1, counts[bottom - 1]), 0, 1);
        var baseline = y0 + bottom + lower;
        var plateau = bottom - top + lower + Math.Clamp(counts[top - 1] / full, 0, 0.5);
        return plateau < Math.Max(2, 0.3 * first.Height) ? null : (baseline, plateau);
    }

    // The angle (degrees, leaning right positive) whose shear lines the strokes up best (the columns of ink sharpest),
    // and how much sharper that is than upright. Line by line, so lines don't blur each other.
    private static (double Angle, double Gain) Slant(int width, TextUnit unit, IReadOnlyList<(int X, int Y, double C)> core)
    {
        if (core.Count < 12) return (0, 1);
        var lines = unit.Lines.Count > 0 ? unit.Lines : [unit.Bounds];
        int LineOf(int y)
        {
            var best = 0; var gap = int.MaxValue;
            for (var k = 0; k < lines.Count; k++)
            {
                var d = y < lines[k].Y ? lines[k].Y - y : y >= lines[k].Y + lines[k].Height ? y - lines[k].Y - lines[k].Height + 1 : 0;
                if (d < gap) { gap = d; best = k; }
            }
            return best;
        }
        var points = core.Select(p => (p.X, p.Y, p.C, L: LineOf(p.Y))).ToArray();
        double Score(double degrees)
        {
            var t = Math.Tan(degrees * Math.PI / 180);
            var columns = new Dictionary<(int, int), double>();
            foreach (var (x, y, w, l) in points)
            {
                // Split each shifted pixel between the two columns it falls across, so small angles count.
                var bottom = lines[l].Y + lines[l].Height;
                var at = x + (y - bottom) * t; var c = (int)Math.Floor(at); var f = at - c;
                columns[(l, c)] = columns.GetValueOrDefault((l, c)) + w * (1 - f);
                columns[(l, c + 1)] = columns.GetValueOrDefault((l, c + 1)) + w * f;
            }
            return columns.Values.Sum(v => v * v);
        }
        // Upright letters' stems line up straight down, and lose as much leaning either way; slanted letters' line up
        // leaning one way, and lose more leaning the other (small italic text is soft enough that no lean beats upright,
        // but the two leanings still differ). The lean that gains most over its mirror, and by how much.
        var (angle, gain) = (0.0, 1.0);
        for (var a = 4; a <= 18; a++)
        {
            var (forward, back) = (Score(a), Score(-a));
            if (back > 0 && forward / back > gain) (angle, gain) = (a, forward / back);
        }
        return (angle, gain);
    }
}
