// Grab & Translate quality, Stage B: what the engine is given to read. Tesseract reads dark text on a light page best,
// and finds text by the contrast of its strokes, so a screenshot (light-on-dark pages, white text on coloured buttons,
// grey text, ClearType's coloured edges) is turned into an "ink" picture first: each pixel's distance from the local
// background colour, dark where it differs (whatever the text's colour or polarity), white where it is background.
//  - Page: the background is the dominant colour of the cells round each pixel (so a button's colour is the background
//    of the text on it, and the page's colour elsewhere).
//  - Line: for a second, closer reading of one line, the background is the colour round the line itself; the line is
//    then scaled to the height the engine reads best and given a margin.
// Only the engine sees these pictures. Positions read from them are mapped back to the picture's own pixels.
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TinyRedaction.Desktop.Ocr;

internal static class OcrPreprocess
{
    /// <summary>One byte per pixel: 0 ink, 255 paper.</summary>
    internal sealed record Grey(byte[] Pixels, int Width, int Height);

    internal const int Cell = 8;            // Page: background is found per 8 × 8 cell...
    internal const int Reach = 2;           // ...from the cells up to two away (a 40-pixel window).
    internal const int Agree = 24;          // Cells whose colours are this close (0-255, per channel) agree.
    internal const int Noise = 10;          // Differences up to this are background (compression, dithering).
    internal const int LineHeight = 40;     // Line: scaled so that a line of text is about this tall...
    internal const int Margin = 12;         // ...with this much paper round it.

    internal static byte[] Bgra(BitmapSource source)
    {
        var frozen = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[checked(frozen.PixelWidth * frozen.PixelHeight * 4)];
        frozen.CopyPixels(pixels, frozen.PixelWidth * 4, 0);
        return pixels;
    }

    internal static BitmapSource ToBitmap(Grey grey)
    {
        var bitmap = BitmapSource.Create(grey.Width, grey.Height, 96, 96, PixelFormats.Gray8, null, grey.Pixels, grey.Width);
        bitmap.Freeze();
        return bitmap;
    }

    private static int Distance(byte[] p, int i, int b, int g, int r) => Math.Max(Math.Abs(p[i] - b), Math.Max(Math.Abs(p[i + 1] - g), Math.Abs(p[i + 2] - r)));

    /// <summary>The page as ink on paper: each pixel's distance from the dominant colour of the cells round it.</summary>
    internal static Grey Page(byte[] bgra, int width, int height)
    {
        int cw = (width + Cell - 1) / Cell, ch = (height + Cell - 1) / Cell;
        var median = new (byte B, byte G, byte R)[cw * ch];
        var values = new byte[3][]; for (var c = 0; c < 3; c++) values[c] = new byte[Cell * Cell];
        for (var cy = 0; cy < ch; cy++)
            for (var cx = 0; cx < cw; cx++)
            {
                var n = 0;
                for (var y = cy * Cell; y < Math.Min(height, cy * Cell + Cell); y++)
                    for (var x = cx * Cell; x < Math.Min(width, cx * Cell + Cell); x++)
                    {
                        var i = (y * width + x) * 4;
                        values[0][n] = bgra[i]; values[1][n] = bgra[i + 1]; values[2][n] = bgra[i + 2]; n++;
                    }
                byte Mid(byte[] v) { Array.Sort(v, 0, n); return v[n / 2]; }
                median[cy * cw + cx] = (Mid(values[0]), Mid(values[1]), Mid(values[2]));
            }
        // Each cell's background: among the medians of the cells round it, the one most of the others agree with (ties
        // go to the one nearest the cell's own), so text covering a cell or two doesn't become the background.
        var background = new (byte B, byte G, byte R)[cw * ch];
        var near = new List<(byte B, byte G, byte R)>(25);
        for (var cy = 0; cy < ch; cy++)
            for (var cx = 0; cx < cw; cx++)
            {
                near.Clear();
                for (var dy = -Reach; dy <= Reach; dy++)
                    for (var dx = -Reach; dx <= Reach; dx++)
                    {
                        int x = cx + dx, y = cy + dy;
                        if (x >= 0 && y >= 0 && x < cw && y < ch) near.Add(median[y * cw + x]);
                    }
                var own = median[cy * cw + cx];
                var best = own; int bestVotes = -1, bestOwn = int.MaxValue;
                foreach (var candidate in near)
                {
                    var votes = 0;
                    foreach (var other in near) if (Close(candidate, other)) votes++;
                    var fromOwn = Gap(candidate, own);
                    if (votes > bestVotes || votes == bestVotes && fromOwn < bestOwn) { best = candidate; bestVotes = votes; bestOwn = fromOwn; }
                }
                background[cy * cw + cx] = best;
            }
        // Contrast: the strongest difference near each cell, so faint text is stretched as dark as strong text.
        var strongest = new int[cw * ch];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var c = y / Cell * cw + x / Cell; var bg = background[c];
                var d = Distance(bgra, (y * width + x) * 4, bg.B, bg.G, bg.R);
                if (d > strongest[c]) strongest[c] = d;
            }
        var stretch = new int[cw * ch];
        for (var cy = 0; cy < ch; cy++)
            for (var cx = 0; cx < cw; cx++)
            {
                var most = 0;
                for (var dy = -Reach; dy <= Reach; dy++)
                    for (var dx = -Reach; dx <= Reach; dx++)
                    {
                        int x = cx + dx, y = cy + dy;
                        if (x >= 0 && y >= 0 && x < cw && y < ch) most = Math.Max(most, strongest[y * cw + x]);
                    }
                stretch[cy * cw + cx] = Math.Max(60, most * 85 / 100);
            }
        var ink = new byte[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var c = y / Cell * cw + x / Cell; var bg = background[c];
                var d = Distance(bgra, (y * width + x) * 4, bg.B, bg.G, bg.R) - Noise;
                ink[y * width + x] = (byte)(255 - Math.Clamp(d * 255 / stretch[c], 0, 255));
            }
        return new(ink, width, height);
    }
    private static bool Close((byte B, byte G, byte R) a, (byte B, byte G, byte R) b) => Gap(a, b) <= Agree;
    private static int Gap((byte B, byte G, byte R) a, (byte B, byte G, byte R) b) => Math.Max(Math.Abs(a.B - b.B), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.R - b.R)));

    /// <summary>The picture as plain grey (luminance), dark text on light paper: inverted when most of it is dark.</summary>
    internal static Grey Luminance(byte[] bgra, int width, int height)
    {
        var grey = new byte[width * height]; long sum = 0;
        for (var i = 0; i < grey.Length; i++) { grey[i] = (byte)((bgra[i * 4] * 29 + bgra[i * 4 + 1] * 150 + bgra[i * 4 + 2] * 77) >> 8); sum += grey[i]; }
        if (sum < 128L * grey.Length) for (var i = 0; i < grey.Length; i++) grey[i] = (byte)(255 - grey[i]);
        return new(grey, width, height);
    }

    /// <summary>3.6.1 Stage 9: true when the picture is mostly dark, by the same rule <see cref="Luminance"/> inverts by.</summary>
    internal static bool MostlyDark(byte[] bgra)
    {
        long sum = 0; var n = bgra.Length / 4;
        for (var i = 0; i < n; i++) sum += (bgra[i * 4] * 29 + bgra[i * 4 + 1] * 150 + bgra[i * 4 + 2] * 77) >> 8;
        return n > 0 && sum < 128L * n;
    }

    /// <summary>The picture as grey (luminance), dark text on light paper area by area: where the colour round a pixel
    /// (the middle brightness of the cells within <see cref="Reach"/>) is dark, the pixel is inverted, so light text on
    /// a dark page and on dark buttons reads as dark text, while dark text on light areas is left as it is.</summary>
    internal static Grey Polarity(byte[] bgra, int width, int height)
    {
        var grey = new byte[width * height];
        for (var i = 0; i < grey.Length; i++) grey[i] = (byte)((bgra[i * 4] * 29 + bgra[i * 4 + 1] * 150 + bgra[i * 4 + 2] * 77) >> 8);
        int cw = (width + Cell - 1) / Cell, ch = (height + Cell - 1) / Cell;
        var cell = new byte[cw * ch]; var values = new byte[Cell * Cell];
        for (var cy = 0; cy < ch; cy++)
            for (var cx = 0; cx < cw; cx++)
            {
                var n = 0;
                for (var y = cy * Cell; y < Math.Min(height, cy * Cell + Cell); y++)
                    for (var x = cx * Cell; x < Math.Min(width, cx * Cell + Cell); x++) values[n++] = grey[y * width + x];
                Array.Sort(values, 0, n); cell[cy * cw + cx] = values[n / 2];
            }
        var dark = new bool[cw * ch]; var near = new byte[(2 * Reach + 1) * (2 * Reach + 1)];
        for (var cy = 0; cy < ch; cy++)
            for (var cx = 0; cx < cw; cx++)
            {
                var n = 0;
                for (var dy = -Reach; dy <= Reach; dy++)
                    for (var dx = -Reach; dx <= Reach; dx++)
                    {
                        int x = cx + dx, y = cy + dy;
                        if (x >= 0 && y >= 0 && x < cw && y < ch) near[n++] = cell[y * cw + x];
                    }
                Array.Sort(near, 0, n); dark[cy * cw + cx] = near[n / 2] < 128;
            }
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                if (dark[y / Cell * cw + x / Cell]) grey[y * width + x] = (byte)(255 - grey[y * width + x]);
        return new(grey, width, height);
    }

    /// <summary>Areas of ink in <paramref name="ink"/> that none of <paramref name="covered"/> (grown a little) touches,
    /// shaped like a line of text: ink joined across gaps of up to <see cref="Join"/> cells sideways (letters into words,
    /// words into a line), between <see cref="MinText"/> and <see cref="MaxText"/> pixels tall and wider than tall, with
    /// some of its area ink but not most (a photo or a filled shape is not text). At most <see cref="MaxAreas"/>, largest first.</summary>
    internal static List<Int32Rect> Uncovered(Grey ink, IReadOnlyList<Int32Rect> covered)
    {
        const int c = 3;
        int w = ink.Width, h = ink.Height, cw = (w + c - 1) / c, ch = (h + c - 1) / c;
        var blocked = new bool[cw * ch];
        foreach (var b in covered)
            for (var y = Math.Max(0, (b.Y - 3) / c); y <= Math.Min(ch - 1, (b.Y + b.Height + 3) / c); y++)
                for (var x = Math.Max(0, (b.X - 3) / c); x <= Math.Min(cw - 1, (b.X + b.Width + 3) / c); x++) blocked[y * cw + x] = true;
        var on = new bool[cw * ch]; var count = new int[cw * ch];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                if (ink.Pixels[y * w + x] < 110) count[y / c * cw + x / c]++;
        for (var i = 0; i < on.Length; i++) on[i] = count[i] > 0 && !blocked[i];
        // Components, joining across sideways gaps.
        var label = new int[cw * ch]; var next = 0; var boxes = new List<(int L, int T, int R, int B, int Ink)>();
        var stack = new Stack<int>();
        for (var start = 0; start < on.Length; start++)
        {
            if (!on[start] || label[start] != 0) continue;
            next++; label[start] = next; stack.Push(start);
            int l = int.MaxValue, t = int.MaxValue, r = -1, bo = -1, inked = 0;
            while (stack.Count > 0)
            {
                var i = stack.Pop(); int x = i % cw, y = i / cw;
                l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); bo = Math.Max(bo, y); inked += count[i];
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -Join; dx <= Join; dx++)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= cw || ny >= ch) continue;
                        var j = ny * cw + nx;
                        if (on[j] && label[j] == 0) { label[j] = next; stack.Push(j); }
                    }
            }
            boxes.Add((l * c, t * c, Math.Min(w, (r + 1) * c), Math.Min(h, (bo + 1) * c), inked));
        }
        return boxes.Where(b => b.B - b.T >= MinText && b.B - b.T <= MaxText && b.R - b.L >= 1.5 * (b.B - b.T))
            .Where(b => { var fill = b.Ink / (double)((b.R - b.L) * (b.B - b.T)); return fill is > 0.08 and < 0.6; })
            // A frame round words already read (a button's edge) is not text that was missed.
            .Where(b => !covered.Any(k => k.X + k.Width / 2 >= b.L && k.X + k.Width / 2 < b.R && k.Y + k.Height / 2 >= b.T && k.Y + k.Height / 2 < b.B))
            .OrderByDescending(b => (b.R - b.L) * (b.B - b.T)).Take(MaxAreas)
            .Select(b => new Int32Rect(b.L, b.T, b.R - b.L, b.B - b.T)).ToList();
    }
    internal const int Join = 3, MinText = 8, MaxText = 48, MaxAreas = 12;

    /// <summary>Enlarged by <paramref name="factor"/> with bilinear interpolation (smooth edges read better than blocks).</summary>
    internal static Grey Scale(Grey g, double factor)
    {
        if (Math.Abs(factor - 1) < 1e-9) return g;
        int w = Math.Max(1, (int)Math.Round(g.Width * factor)), h = Math.Max(1, (int)Math.Round(g.Height * factor));
        var output = new byte[w * h];
        for (var y = 0; y < h; y++)
        {
            var sy = Math.Clamp((y + 0.5) / factor - 0.5, 0, g.Height - 1); var y0 = (int)sy; var y1 = Math.Min(g.Height - 1, y0 + 1); var fy = sy - y0;
            for (var x = 0; x < w; x++)
            {
                var sx = Math.Clamp((x + 0.5) / factor - 0.5, 0, g.Width - 1); var x0 = (int)sx; var x1 = Math.Min(g.Width - 1, x0 + 1); var fx = sx - x0;
                var top = g.Pixels[y0 * g.Width + x0] * (1 - fx) + g.Pixels[y0 * g.Width + x1] * fx;
                var bottom = g.Pixels[y1 * g.Width + x0] * (1 - fx) + g.Pixels[y1 * g.Width + x1] * fx;
                output[y * w + x] = (byte)Math.Round(top * (1 - fy) + bottom * fy);
            }
        }
        return new(output, w, h);
    }

    /// <summary>One line of text, for a closer reading: the area round <paramref name="box"/> as ink against the colour
    /// round it, scaled so the line is about <see cref="LineHeight"/> tall, with a margin of paper. <paramref name="crop"/>
    /// and <paramref name="scale"/> map positions back: x = crop.X + (x' − Margin) / scale.</summary>
    /// <summary>The colour that covers most of <paramref name="box"/> when it is far from <paramref name="round"/>, and
    /// the rectangle where it lies.</summary>
    private static ((byte B, byte G, byte R) Colour, Int32Rect Inside)? Filled(byte[] bgra, int width, Int32Rect box, (byte B, byte G, byte R) round)
    {
        if (box.Width < 12 || box.Height < 12) return null;
        var counts = new Dictionary<int, (int N, long B, long G, long R)>();
        for (var y = box.Y; y < box.Y + box.Height; y++)
            for (var x = box.X; x < box.X + box.Width; x++)
            {
                var i = (y * width + x) * 4; var key = (bgra[i] >> 4) << 8 | (bgra[i + 1] >> 4) << 4 | bgra[i + 2] >> 4;
                counts.TryGetValue(key, out var c); counts[key] = (c.N + 1, c.B + bgra[i], c.G + bgra[i + 1], c.R + bgra[i + 2]);
            }
        var most = counts.Values.MaxBy(c => c.N);
        if (most.N < 0.5 * box.Width * box.Height) return null;
        (byte B, byte G, byte R) fill = ((byte)(most.B / most.N), (byte)(most.G / most.N), (byte)(most.R / most.N));
        if (Gap(fill, round) <= 40) return null;
        int l = int.MaxValue, t = int.MaxValue, r = -1, b = -1;
        for (var y = box.Y; y < box.Y + box.Height; y++)
            for (var x = box.X; x < box.X + box.Width; x++)
                if (Gap((bgra[(y * width + x) * 4], bgra[(y * width + x) * 4 + 1], bgra[(y * width + x) * 4 + 2]), fill) <= Agree)
                { l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); b = Math.Max(b, y); }
        return (fill, new(l, t, r - l + 1, b - t + 1));
    }

    internal static Grey? Line(byte[] bgra, int width, int height, Int32Rect box, out Int32Rect crop, out double scale)
    {
        var pad = Math.Max(3, (int)Math.Round(box.Height * 0.3));
        int left = Math.Max(0, box.X - pad), top = Math.Max(0, box.Y - pad), right = Math.Min(width, box.X + box.Width + pad), bottom = Math.Min(height, box.Y + box.Height + pad);
        crop = new(left, top, right - left, bottom - top); scale = 1;
        if (crop.Width < 4 || crop.Height < 4) return null;
        // The background: the middle colour of the crop's outer ring.
        var ring = new List<int>();
        for (var x = left; x < right; x++) { ring.Add((top * width + x) * 4); ring.Add(((bottom - 1) * width + x) * 4); }
        for (var y = top; y < bottom; y++) { ring.Add((y * width + left) * 4); ring.Add((y * width + right - 1) * 4); }
        byte Mid(int c) { var v = ring.Select(i => bgra[i + c]).OrderBy(b => b).ToArray(); return v[v.Length / 2]; }
        var (bb, bg, br) = (Mid(0), Mid(1), Mid(2));
        // Stage G: an area that is mostly one colour unlike the colour round it is a filled box (a button) with the
        // text inside: the box's colour is the background, and only its inside is read.
        if (Filled(bgra, width, box, (bb, bg, br)) is { } fill)
        {
            (bb, bg, br) = fill.Colour;
            left = fill.Inside.X + 2; top = fill.Inside.Y + 2; right = fill.Inside.X + fill.Inside.Width - 2; bottom = fill.Inside.Y + fill.Inside.Height - 2;
            crop = new(left, top, right - left, bottom - top);
            if (crop.Width < 4 || crop.Height < 4) return null;
        }
        var distances = new int[crop.Width * crop.Height];
        var strong = new List<int>();
        for (var y = top; y < bottom; y++)
            for (var x = left; x < right; x++)
            {
                var d = Distance(bgra, (y * width + x) * 4, bb, bg, br);
                distances[(y - top) * crop.Width + x - left] = d;
                if (d > 2 * Noise) strong.Add(d);
            }
        if (strong.Count == 0) return null;
        strong.Sort();
        var stretch = Math.Max(40, strong[(int)(strong.Count * 0.9)]);
        var ink = new byte[distances.Length];
        for (var i = 0; i < ink.Length; i++) ink[i] = (byte)(255 - Math.Clamp((distances[i] - Noise) * 255 / stretch, 0, 255));
        scale = Math.Clamp(LineHeight / (double)Math.Max(1, box.Height), 1, 4);
        var scaled = Scale(new Grey(ink, crop.Width, crop.Height), scale);
        var framed = new byte[(scaled.Width + 2 * Margin) * (scaled.Height + 2 * Margin)];
        Array.Fill(framed, (byte)255);
        var fw = scaled.Width + 2 * Margin;
        for (var y = 0; y < scaled.Height; y++) Array.Copy(scaled.Pixels, y * scaled.Width, framed, (y + Margin) * fw + Margin, scaled.Width);
        return new(framed, fw, scaled.Height + 2 * Margin);
    }
}
