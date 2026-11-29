namespace TinyRedaction.Desktop.Scrolling;

// 3.5.3 (specs/02): how far the content moved between two screens, and how sure that is. Candidate shifts come from
// exact row fingerprints (fast) and, when a screen was drawn a little differently (fractional scrolling on scaled
// screens), from the correlation of row brightness profiles. Each candidate is then checked cell by cell (each row
// in 16 column bands) with a tolerant pixel comparison, in three horizontal stripes of the overlap. Cells that stayed
// put while the page moved (a sticky bar, a floating button) and blank cells take no part. A match must be strong and
// clearly better than any other shift; look-alike content (repeated table rows, blank stretches) is accepted only
// when the scroll control's reported position corroborates it. A displacement is never made up.
internal enum AlignKind { Aligned, NoMotion, Ambiguous, InsufficientDetail, Failed }

internal sealed record AlignResult(AlignKind Kind, int Shift, double Score, double RunnerUp, int InformativeCells, bool Corroborated, string Reason)
{
    public bool Ok => Kind == AlignKind.Aligned && Shift > 0;
    public override string ToString() => $"{Kind} shift {Shift} score {Score:0.000} runner-up {RunnerUp:0.000} cells {InformativeCells}{(Corroborated ? " corroborated" : "")}: {Reason}";
}

// A screen prepared for comparison: brightness, and per row and column band a fingerprint and whether it has detail.
internal sealed class AlignFrame
{
    public const int Bands = 16, FlatContrast = 24;
    public PixelFrame Frame { get; }
    public int Width => Frame.Width;
    public int Height => Frame.Height;
    public int UsedWidth { get; }
    public byte[] Luma { get; }
    public ulong[] RowHash { get; }
    public ulong[] CellHash { get; }
    public bool[] CellDetail { get; }
    public byte[] CellMean { get; }
    public double[] RowMean { get; }
    public double[] RowEdge { get; }
    public bool[] CellLive { get; } // The cell lies on a part of the screen that changes by itself (an animation).
    public int BandStart(int k) => k * UsedWidth / Bands;
    public AlignFrame(PixelFrame frame, int rightMargin)
    {
        Frame = frame; var w = frame.Width; var h = frame.Height;
        UsedWidth = Math.Max(Bands, w - Math.Clamp(rightMargin, 0, w / 4));
        if (UsedWidth > w) UsedWidth = w;
        Luma = new byte[w * h];
        for (var i = 0; i < Luma.Length; i++) { var p = frame.Px[i]; Luma[i] = (byte)(((p >> 16 & 0xFF) * 30 + (p >> 8 & 0xFF) * 59 + (p & 0xFF) * 11) / 100); }
        RowHash = new ulong[h]; CellHash = new ulong[h * Bands]; CellDetail = new bool[h * Bands]; CellMean = new byte[h * Bands];
        RowMean = new double[h]; RowEdge = new double[h]; CellLive = new bool[h * Bands];
        if (frame.Live != null)
            for (var y = 0; y < h; y++)
                for (var k = 0; k < Bands; k++)
                {
                    int x0 = BandStart(k), x1 = Math.Max(x0 + 1, BandStart(k + 1));
                    for (var x = x0 - x0 % PixelFrame.LiveBlock; x < x1; x += PixelFrame.LiveBlock) if (frame.LiveAt(Math.Max(x, x0), y)) { CellLive[y * Bands + k] = true; break; }
                }
        for (var y = 0; y < h; y++)
        {
            var rowHash = 14695981039346656037UL; long rowSum = 0, edge = 0;
            for (var k = 0; k < Bands; k++)
            {
                int x0 = BandStart(k), x1 = Math.Max(x0 + 1, BandStart(k + 1));
                var hash = 14695981039346656037UL; int lo = 255, hi = 0; long sum = 0;
                for (var x = x0; x < x1; x++)
                {
                    var i = y * w + x; var c = (uint)(frame.Px[i] & 0xFFFFFF);
                    hash = (hash ^ c) * 1099511628211UL; rowHash = (rowHash ^ c) * 1099511628211UL;
                    var l = Luma[i]; if (l < lo) lo = l; if (l > hi) hi = l; sum += l;
                    if (x > 0) edge += Math.Abs(l - Luma[i - 1]);
                }
                CellHash[y * Bands + k] = hash; CellDetail[y * Bands + k] = hi - lo >= FlatContrast; CellMean[y * Bands + k] = (byte)(sum / (x1 - x0)); rowSum += sum;
            }
            RowHash[y] = rowHash; RowMean[y] = rowSum / (double)UsedWidth; RowEdge[y] = edge / (double)UsedWidth;
        }
    }
    public bool RowDetail(int y) { for (var k = 0; k < Bands; k++) if (CellDetail[y * Bands + k]) return true; return false; }
}

internal static class ScrollAligner
{
    internal const double MatchScore = 0.95, UniqueMargin = 0.10, StripeScore = 0.85;
    internal const int MinInformativeCells = 48;

    // Rows at the top and bottom that are identical in every frame given (sticky header and footer), each limited to a
    // third of the height. Blank rows at the inner edge of a run are given back to the content: a stretch of empty
    // page looks the same before and after a scroll, and is not chrome.
    internal static (int Header, int Footer) StickyMargins(IReadOnlyList<AlignFrame> frames)
    {
        if (frames.Count < 2) return (0, 0);
        var h = frames[0].Height; var limit = h / 3;
        bool Same(int y) { for (var i = 1; i < frames.Count; i++) if (frames[i].RowHash[y] != frames[0].RowHash[y]) return false; return true; }
        var header = 0; while (header < limit && Same(header)) header++;
        var footer = 0; while (footer < limit && Same(h - 1 - footer)) footer++;
        if (header >= limit && footer >= limit) return (0, 0); // Nothing moved at all.
        if (header >= limit) header = 0; if (footer >= limit) footer = 0;
        // Plain rows that stayed put count too: taking too much as footer loses nothing (rows behind it are joined
        // once they scroll up), while too little would repeat a plain band of the footer at every join.
        return (header, footer);
    }

    // Cells (row, band) that changed between two screens at the same place: none means nothing moved.
    internal static int ChangedCells(AlignFrame a, AlignFrame b, int top, int bottom)
    {
        var changed = 0;
        for (var i = top * AlignFrame.Bands; i < bottom * AlignFrame.Bands; i++) if (a.CellHash[i] != b.CellHash[i] && !a.CellLive[i] && !b.CellLive[i]) changed++;
        return changed;
    }

    public static AlignResult Align(AlignFrame prev, AlignFrame next, int header, int footer, int? predicted = null, int tolerance = 0)
    {
        if (prev.Width != next.Width || prev.Height != next.Height) return new(AlignKind.Failed, 0, 0, 0, 0, false, "the screens are different sizes");
        var h = prev.Height; int top = header, bottom = h - footer, content = bottom - top;
        if (content < 24) return new(AlignKind.Failed, 0, 0, 0, 0, false, "too little content between the header and footer");
        var cells = content * AlignFrame.Bands;
        var changed = ChangedCells(prev, next, top, bottom);
        if (changed == 0) return new(AlignKind.NoMotion, 0, 1, 0, 0, false, "nothing changed");
        // A spinner or blinking caret alone: a few cells in a few rows.
        if (changed * 100 < cells && ChangedRows(prev, next, top, bottom) * 20 < content) return new(AlignKind.NoMotion, 0, 1, 0, 0, false, $"only {changed} small changes (animation)");
        var minOverlap = Math.Max(24, content / 8); var maxShift = content - minOverlap;
        if (maxShift < 1) return new(AlignKind.Failed, 0, 0, 0, 0, false, "the pane is too short to join");

        var candidates = new SortedSet<int>();
        // 1. Exact row fingerprints: for every shift, the share of detailed rows of the new screen found exactly that far down
        //    in the old one. Rows that stayed put are left out.
        var fast = new double[maxShift + 1];
        for (var s = 1; s <= maxShift; s++)
        {
            int considered = 0, hits = 0;
            for (var y = top; y < bottom - s; y++)
            {
                if (!next.RowDetail(y) || next.RowHash[y] == prev.RowHash[y]) continue;
                considered++; if (next.RowHash[y] == prev.RowHash[y + s]) hits++;
            }
            fast[s] = considered < 8 ? 0 : hits / (double)considered;
        }
        foreach (var s in Peaks(fast, 6)) candidates.Add(s);
        // 2. Correlation of row brightness and edge profiles (drawn a little differently after a fractional scroll).
        var ncc = new double[maxShift + 1];
        for (var s = 1; s <= maxShift; s++) ncc[s] = Correlation(prev, next, top, bottom, s);
        foreach (var s in Peaks(ncc, 6)) candidates.Add(s);
        if (predicted is { } p) for (var s = p - tolerance - 1; s <= p + tolerance + 1; s++) if (s >= 1 && s <= maxShift) candidates.Add(s);
        foreach (var s in candidates.ToList()) { if (s > 1) candidates.Add(s - 1); if (s < maxShift) candidates.Add(s + 1); }

        // 3. Tolerant cell-by-cell check of every candidate.
        var scored = new List<(int Shift, double Score, int Cells)>();
        foreach (var s in candidates) { var (score, informative) = Verify(prev, next, top, bottom, s); scored.Add((s, score, informative)); }
        if (scored.Count == 0) return new(AlignKind.Failed, 0, 0, 0, 0, false, "no candidate shift");
        var best = scored.MaxBy(c => (c.Score, -c.Shift));
        var runnerUp = scored.Where(c => Math.Abs(c.Shift - best.Shift) > 2).Select(c => c.Score).DefaultIfEmpty(0).Max();
        if (best.Cells < MinInformativeCells)
        {
            // Blank or nearly blank: only the scroll position can say how far it moved.
            // Nothing at that distance may disagree (blank cells of a different colour count as disagreeing).
            if (predicted is { } q && q > 0 && q <= maxShift && Verify(prev, next, top, bottom, q) is var at && (at.Cells == 0 || at.Score >= MatchScore))
                return new(AlignKind.Aligned, q, best.Score, runnerUp, best.Cells, true, "too little detail to measure; the reported scroll position agrees with the screens");
            return new(AlignKind.InsufficientDetail, 0, best.Score, runnerUp, best.Cells, false, $"too little detail in the overlap ({best.Cells} cells)");
        }
        if (best.Score >= MatchScore && best.Score - runnerUp >= UniqueMargin)
        {
            var agreesWithPosition = predicted is { } r && Math.Abs(best.Shift - r) <= tolerance;
            return new(AlignKind.Aligned, best.Shift, best.Score, runnerUp, best.Cells, agreesWithPosition, "unique match");
        }
        if (best.Score >= MatchScore)
        {
            // Look-alike content: several shifts match. Only the reported position can choose, and only one may fit it.
            if (predicted is { } r)
            {
                var near = scored.Where(c => Math.Abs(c.Shift - r) <= tolerance && c.Score >= MatchScore && c.Cells >= MinInformativeCells).ToList();
                if (near.Count > 0 && near.Max(c => c.Shift) - near.Min(c => c.Shift) <= 2)
                {
                    var chosen = near.MaxBy(c => c.Score);
                    return new(AlignKind.Aligned, chosen.Shift, chosen.Score, runnerUp, chosen.Cells, true, "repeated content; the reported scroll position chose between look-alike matches");
                }
            }
            return new(AlignKind.Ambiguous, best.Shift, best.Score, runnerUp, best.Cells, false, "repeated content matches at more than one distance");
        }
        return new(AlignKind.Failed, best.Shift, best.Score, runnerUp, best.Cells, false, "no distance lines the screens up");
    }

    private static int ChangedRows(AlignFrame a, AlignFrame b, int top, int bottom)
    {
        var rows = 0;
        for (var y = top; y < bottom; y++)
            for (var k = 0; k < AlignFrame.Bands; k++)
            {
                var i = y * AlignFrame.Bands + k;
                if (a.CellHash[i] != b.CellHash[i] && !a.CellLive[i] && !b.CellLive[i]) { rows++; break; }
            }
        return rows;
    }
    private static IEnumerable<int> Peaks(double[] values, int count) =>
        Enumerable.Range(1, values.Length - 1).Where(s => values[s] > 0 && (s == 1 || values[s] >= values[s - 1]) && (s == values.Length - 1 || values[s] >= values[s + 1]))
            .OrderByDescending(s => values[s]).Take(count);

    private static double Correlation(AlignFrame prev, AlignFrame next, int top, int bottom, int s)
    {
        int n = 0; double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
        for (var y = top; y < bottom - s; y++)
        {
            if (next.RowHash[y] == prev.RowHash[y] && next.RowDetail(y)) continue; // Stayed put.
            double a = next.RowMean[y] + 4 * next.RowEdge[y], b = prev.RowMean[y + s] + 4 * prev.RowEdge[y + s];
            n++; sa += a; sb += b; saa += a * a; sbb += b * b; sab += a * b;
        }
        if (n < 24) return 0;
        var cov = sab - sa * sb / n; var va = saa - sa * sa / n; var vb = sbb - sb * sb / n;
        return va <= 1e-6 || vb <= 1e-6 ? 0 : cov / Math.Sqrt(va * vb);
    }

    // The share of detailed cells that line up at shift s, in three horizontal stripes; rows at the very top of the
    // overlap that fail (a bar that appears once scrolled) may be left out, up to a third of the overlap.
    internal static (double Score, int Cells) Verify(AlignFrame prev, AlignFrame next, int top, int bottom, int s)
    {
        var end = bottom - s; if (end - top < 8) return (0, 0);
        var rows = end - top; var rowGood = new int[rows]; var rowConsidered = new int[rows];
        var w = next.Width; const int B = AlignFrame.Bands;
        for (var y = top; y < end; y++)
        {
            for (var k = 0; k < B; k++)
            {
                int i = y * B + k, j = (y + s) * B + k;
                if (next.CellLive[i] || prev.CellLive[j]) continue; // Changes by itself (an animation): no evidence either way.
                bool detailNext = next.CellDetail[i], detailPrev = prev.CellDetail[j];
                if (next.CellHash[i] == prev.CellHash[i] && detailNext) continue; // Stayed put: sticky or floating.
                if (prev.CellHash[j] == next.CellHash[j] && detailPrev) continue; // Where it is compared with stayed put.
                if (!detailNext && !detailPrev)
                {
                    if (Math.Abs(next.CellMean[i] - prev.CellMean[j]) > 16) { rowConsidered[y - top]++; } // Blank, but a different colour.
                    continue;
                }
                rowConsidered[y - top]++;
                if (next.CellHash[i] == prev.CellHash[j] || CellsAlike(next, prev, y, y + s, k, w)) rowGood[y - top]++;
            }
        }
        // Leave out failing rows at the top of the overlap (up to a third).
        var start = 0;
        while (start < rows / 3 && rowConsidered[start] > 0 && rowGood[start] * 2 < rowConsidered[start]) start++;
        while (start < rows / 3 && rowConsidered[start] == 0) start++;
        int good = 0, considered = 0; var stripeGood = new int[3]; var stripeCount = new int[3];
        for (var r = start; r < rows; r++)
        {
            good += rowGood[r]; considered += rowConsidered[r];
            var stripe = Math.Min(2, (r - start) * 3 / Math.Max(1, rows - start)); stripeGood[stripe] += rowGood[r]; stripeCount[stripe] += rowConsidered[r];
        }
        if (considered == 0) return (0, 0);
        var score = good / (double)considered;
        for (var i = 0; i < 3; i++) if (stripeCount[i] >= 16 && stripeGood[i] / (double)stripeCount[i] < StripeScore) score = Math.Min(score, stripeGood[i] / (double)stripeCount[i]);
        return (score, considered);
    }
    private static bool CellsAlike(AlignFrame a, AlignFrame b, int ya, int yb, int k, int w)
    {
        int x0 = a.BandStart(k), x1 = Math.Max(x0 + 1, a.BandStart(k + 1)); int bad = 0, sum = 0;
        for (var x = x0; x < x1; x++)
        {
            var d = Math.Abs(a.Luma[ya * w + x] - b.Luma[yb * w + x]); sum += d;
            if (d > 64) bad++;
        }
        var n = x1 - x0;
        return sum <= n * 10 && bad * 10 <= n;
    }
}
