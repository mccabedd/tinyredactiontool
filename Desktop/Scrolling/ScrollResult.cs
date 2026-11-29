using System.Runtime.InteropServices;
using Drawing = System.Drawing;
using DrawingImaging = System.Drawing.Imaging;

namespace TinyRedaction.Desktop.Scrolling;

// 3.5.3 (specs/02): how a scrolling capture ended. Only Completed means the end was verified (the scroll control said
// it was at the end); EndInferred says plainly that the end was guessed from the page no longer moving.
internal enum ScrollStatus { Completed, EndInferred, ScrollFailed, AlignmentFailed, SizeLimitReached, Cancelled, TargetLost }

// The result contract: status, reason, dimensions, captured extent, last verified position, confidence and evidence,
// and the picture joined so far (null when nothing meaningful was captured). The caller owns the bitmap.
internal sealed class ScrollResult : IDisposable
{
    public required ScrollStatus Status { get; init; }
    public required string Reason { get; init; }
    public Drawing.Bitmap? Bitmap { get; set; }
    public int Width => Bitmap?.Width ?? 0;
    public int Height => Bitmap?.Height ?? 0;
    public int CapturedExtent { get; init; }          // Pixels of scrolled content joined (the first screen included).
    public int LastVerifiedPosition { get; init; }    // Content offset of the last verified screen, from where the capture started.
    public double Confidence { get; init; }           // The weakest join's score (1 when there was nothing to join).
    public int Joins { get; init; }
    public string Strategy { get; init; } = "";
    public TimeSpan Elapsed { get; init; }
    public long PeakWorkingBytes { get; init; }       // The joined rows held at the peak (the frames in hand are small and fixed).
    public IReadOnlyList<string> Evidence { get; init; } = [];
    public bool TargetAlive { get; init; } = true;
    public string? ContinueBlocked { get; init; }     // Why "Continue manually" is not offered; null when it is.
    public bool VerifiedComplete => Status == ScrollStatus.Completed;
    public bool Incomplete => Status is not (ScrollStatus.Completed or ScrollStatus.EndInferred);
    public void Dispose() { Bitmap?.Dispose(); Bitmap = null; }
    public static string Describe(ScrollStatus status) => status switch
    {
        ScrollStatus.Completed => "Reached the end",
        ScrollStatus.EndInferred => "Stopped where the page stopped moving (the end was not confirmed by the window)",
        ScrollStatus.ScrollFailed => "The window could not be scrolled",
        ScrollStatus.AlignmentFailed => "The next screen could not be joined safely",
        ScrollStatus.SizeLimitReached => "The size limit was reached",
        ScrollStatus.Cancelled => "Stopped",
        _ => "The window was closed, moved or resized",
    };
}

// A captured screen as 32-bit pixels (the alpha byte ignored), so frames are compared without locking bitmaps again.
internal sealed class PixelFrame
{
    public int Width { get; }
    public int Height { get; }
    public int[] Px { get; }
    // 3.5.3: blocks of LiveBlock x LiveBlock pixels that changed by themselves while the screen was otherwise at rest (an
    // animated picture, a video, a carousel). Set by the settler; left out when screens are compared. Null: none seen.
    public const int LiveBlock = 8;
    public bool[]? Live { get; set; }
    public int LiveColumns => (Width + LiveBlock - 1) / LiveBlock;
    public int LiveRows => (Height + LiveBlock - 1) / LiveBlock;
    public bool LiveAt(int x, int y) => Live != null && x >= 0 && y >= 0 && x < Width && y < Height && Live[y / LiveBlock * LiveColumns + x / LiveBlock];
    public PixelFrame(int width, int height, int[] pixels)
    {
        if (width < 1 || height < 1 || pixels.Length != width * height) throw new ArgumentException("The frame size does not match its pixels.");
        Width = width; Height = height; Px = pixels;
    }
    public static PixelFrame From(Drawing.Bitmap bitmap)
    {
        var data = bitmap.LockBits(new(0, 0, bitmap.Width, bitmap.Height), DrawingImaging.ImageLockMode.ReadOnly, DrawingImaging.PixelFormat.Format32bppRgb);
        try
        {
            var px = new int[bitmap.Width * bitmap.Height];
            for (var y = 0; y < bitmap.Height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, px, y * bitmap.Width, bitmap.Width);
            return new(bitmap.Width, bitmap.Height, px);
        }
        finally { bitmap.UnlockBits(data); }
    }
    public Drawing.Bitmap ToBitmap()
    {
        var result = new Drawing.Bitmap(Width, Height, DrawingImaging.PixelFormat.Format32bppRgb);
        var data = result.LockBits(new(0, 0, Width, Height), DrawingImaging.ImageLockMode.WriteOnly, DrawingImaging.PixelFormat.Format32bppRgb);
        try { for (var y = 0; y < Height; y++) Marshal.Copy(Px, y * Width, data.Scan0 + y * data.Stride, Width); }
        finally { result.UnlockBits(data); }
        return result;
    }
    public PixelFrame Crop(Drawing.Rectangle area)
    {
        area.Intersect(new(0, 0, Width, Height));
        if (area.Width < 1 || area.Height < 1) throw new ArgumentException("The crop is outside the frame.");
        var px = new int[area.Width * area.Height];
        for (var y = 0; y < area.Height; y++) Array.Copy(Px, (area.Y + y) * Width + area.X, px, y * area.Width, area.Width);
        var crop = new PixelFrame(area.Width, area.Height, px);
        if (Live != null)
        {
            // A block of the crop is live if any block of this frame under it is (its corners reach at most four).
            var live = new bool[crop.LiveColumns * crop.LiveRows]; var any = false;
            for (var by = 0; by < crop.LiveRows; by++)
                for (var bx = 0; bx < crop.LiveColumns; bx++)
                {
                    int x0 = area.X + bx * LiveBlock, y0 = area.Y + by * LiveBlock;
                    int x1 = Math.Min(area.Right, x0 + LiveBlock) - 1, y1 = Math.Min(area.Bottom, y0 + LiveBlock) - 1;
                    if (LiveAt(x0, y0) || LiveAt(x1, y0) || LiveAt(x0, y1) || LiveAt(x1, y1)) { live[by * crop.LiveColumns + bx] = true; any = true; }
                }
            if (any) crop.Live = live;
        }
        return crop;
    }
    // One FNV-1a fingerprint per row (colour only), leaving out the right-hand edge where a scroll bar thumb moves.
    public ulong[] RowHashes(int rightMargin = 0)
    {
        var w = Math.Max(1, Width - rightMargin); var result = new ulong[Height];
        for (var y = 0; y < Height; y++)
        {
            var hash = 14695981039346656037UL;
            for (int i = y * Width, end = i + w; i < end; i++) { hash = (hash ^ (uint)(Px[i] & 0xFFFFFF)) * 1099511628211UL; }
            result[y] = hash;
        }
        return result;
    }
    public bool SameAs(PixelFrame other)
    {
        if (other.Width != Width || other.Height != Height) return false;
        for (var i = 0; i < Px.Length; i++) if (((Px[i] ^ other.Px[i]) & 0xFFFFFF) != 0) return false;
        return true;
    }
}
