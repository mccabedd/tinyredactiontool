using System.Runtime.InteropServices;
using Drawing = System.Drawing;
using DrawingImaging = System.Drawing.Imaging;

namespace TinyRedaction.Desktop.Scrolling;

// 3.5.3 (specs/02): joins the screens as they arrive. Only the strip a verified scroll newly exposed is added, so no
// row is added twice and none is skipped; the header is taken once (with the first screen) and the footer once (from
// the last). Each strip is held back until the next screen arrives, so pixels of a floating button that stays put while
// the page moves under it can be replaced by the page from the next screen. Only the latest screens are kept; the
// joined rows are held as strips and copied into the picture once, at the end (no repeated full-canvas copies).
// The size is bounded by memory (width x height x 4 bytes) and a pixel-height limit; reaching it is reported, never
// silently cut.
internal sealed class ScrollStitcher
{
    internal const int MaxDimension = 60000;
    private readonly List<int[]> strips = [];
    private readonly int width, frameHeight, header, footer;
    private int committedRows;
    private int[]? pending; private int pendingTop, pendingRows; // A strip of the current screen not yet committed.
    private PixelFrame? current;
    public int MaxRows { get; }
    public int Width => width;
    public int Rows => committedRows + pendingRows;
    public int Header => header;
    public int Footer => footer;
    public long HeldBytes => (long)(committedRows + pendingRows) * width * 4;
    public long PeakBytes { get; private set; }
    public PixelFrame? Current => current;

    // above: rows of the page just above the scrolling pane, kept once at the top (a title over the part that scrolls).
    public ScrollStitcher(PixelFrame first, int header, int footer, long budgetBytes, PixelFrame? above = null)
    {
        width = first.Width; frameHeight = first.Height; this.header = header; this.footer = footer;
        MaxRows = (int)Math.Clamp(budgetBytes / Math.Max(1, (long)width * 4), frameHeight, MaxDimension);
        if (above != null && above.Width == width && above.Height + frameHeight <= MaxRows) { strips.Add(above.Px.ToArray()); committedRows = above.Height; }
        current = first; pendingTop = 0; pendingRows = frameHeight - footer; pending = CopyRows(first, 0, pendingRows);
        PeakBytes = HeldBytes;
    }

    // Room for a strip of this many rows plus the footer still to come.
    public bool Fits(int shift) => Rows + shift + footer <= MaxRows;

    // The next screen, verified to have moved the content up by shift pixels.
    public void Append(PixelFrame next, int shift)
    {
        if (next.Width != width || next.Height != frameHeight) throw new ArgumentException("The screen changed size.");
        if (shift <= 0 || shift > frameHeight - header - footer) throw new ArgumentOutOfRangeException(nameof(shift));
        if (!Fits(shift)) throw new InvalidOperationException("The size limit is reached.");
        Commit(next, shift);
        current = next; pendingTop = frameHeight - footer - shift; pendingRows = shift; pending = CopyRows(next, pendingTop, shift);
        PeakBytes = Math.Max(PeakBytes, HeldBytes);
    }

    // Floating pixels in the held strip: the same in the next screen although the page under them moved on.
    private void Commit(PixelFrame? next, int shift)
    {
        if (pending == null || current == null) return;
        if (next != null)
        {
            var w = width; var covered = new bool[pendingRows * w];
            for (var r = 0; r < pendingRows; r++)
            {
                var row = pendingTop + r; var below = row - shift;
                if (row < header || row >= frameHeight - footer || below < header) continue;
                for (var x = 0; x < w; x++)
                {
                    var v = current.Px[row * w + x];
                    if (Alike(next.Px[row * w + x], v) && !Alike(next.Px[below * w + x], v))
                        for (var dy = -2; dy <= 2; dy++) for (var dx = -2; dx <= 2; dx++)
                        {
                            int rr = r + dy, xx = x + dx;
                            if (rr >= 0 && rr < pendingRows && xx >= 0 && xx < w && pendingTop + rr - shift >= header) covered[rr * w + xx] = true;
                        }
                }
            }
            for (var r = 0; r < pendingRows; r++)
                for (var x = 0; x < w; x++)
                    if (covered[r * w + x]) pending[r * w + x] = next.Px[(pendingTop + r - shift) * w + x];
        }
        strips.Add(pending); committedRows += pendingRows; pending = null; pendingRows = 0;
    }
    private static bool Alike(int p, int q) => Math.Abs((p & 0xFF) - (q & 0xFF)) <= 24 && Math.Abs((p >> 8 & 0xFF) - (q >> 8 & 0xFF)) <= 24 && Math.Abs((p >> 16 & 0xFF) - (q >> 16 & 0xFF)) <= 24;
    private static int[] CopyRows(PixelFrame frame, int top, int rows)
    {
        var result = new int[rows * frame.Width]; Array.Copy(frame.Px, top * frame.Width, result, 0, result.Length); return result;
    }

    // The joined picture: the held strip as it is, then the last screen's footer. The strips are let go as they are copied.
    public Drawing.Bitmap Finish()
    {
        if (current == null) throw new InvalidOperationException("Already finished.");
        Commit(null, 0);
        if (footer > 0) { strips.Add(CopyRows(current, frameHeight - footer, footer)); committedRows += footer; }
        current = null;
        var result = new Drawing.Bitmap(width, committedRows, DrawingImaging.PixelFormat.Format32bppRgb);
        var data = result.LockBits(new(0, 0, width, committedRows), DrawingImaging.ImageLockMode.WriteOnly, DrawingImaging.PixelFormat.Format32bppRgb);
        try
        {
            var y = 0;
            for (var i = 0; i < strips.Count; i++)
            {
                var strip = strips[i]; var rows = strip.Length / width;
                for (var r = 0; r < rows; r++, y++) Marshal.Copy(strip, r * width, data.Scan0 + y * data.Stride, width);
                strips[i] = [];
            }
        }
        finally { result.UnlockBits(data); }
        strips.Clear();
        return result;
    }

    // The memory budget for the joined rows: a quarter of the memory free now, at least 64 MiB and at most 1 GiB (the
    // final picture needs as much again while it is handed to the editor).
    internal static long DefaultBudget()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        var free = GlobalMemoryStatusEx(ref status) ? (long)Math.Min(status.ullAvailPhys, long.MaxValue) : 512L << 20;
        return Math.Clamp(free / 4, 64L << 20, 1L << 30);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);
}
