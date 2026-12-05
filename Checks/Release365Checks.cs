// TRT 3.6.5 (DEF-17, David): an area copied in one tab and pasted into another showed only an empty box. Since 3.6.3
// (DEF-15) TRT copies a 24-bit device-independent bitmap only, and WPF reads it back in the same process as 32-bit
// pixels with alpha 0, so the pasted picture was entirely see-through. These checks copy through the product's own
// Copy path, paste through its own reading, and require the pasted picture to be solid and drawn.
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;
using TinyRedaction.Desktop;

internal static class Release365Checks
{
    private static byte[] Bgra(BitmapSource image)
    {
        var bgra = image.Format.Equals(PixelFormats.Bgra32) ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4]; bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0); return pixels;
    }
    private static int Opaque(byte[] pixels) { var n = 0; for (var i = 3; i < pixels.Length; i += 4) if (pixels[i] == 255) n++; return n; }
    private static BitmapSource Solid(int w, int h, Color c, byte alpha = 255)
    {
        var pixels = new byte[w * h * 4];
        for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = c.B; pixels[i + 1] = c.G; pixels[i + 2] = c.R; pixels[i + 3] = alpha; }
        var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4); image.Freeze(); return image;
    }

    public static void Run(string output, Action<bool, string> check)
    {
        string? savedText = null;
        try { if (Clipboard.ContainsText()) savedText = Clipboard.GetText(); } catch (System.Runtime.InteropServices.COMException) { }
        try
        {
            // The area David copied: 160 × 23, solid (as Copy makes it: Bgra32, every pixel opaque).
            const int W = 160, H = 23; var green = Color.FromRgb(40, 200, 90);
            check(CaptureController.CopyImage(Solid(W, H, green)), "3.6.5 DEF-17: Copy puts a solid 160 × 23 area on the clipboard");

            // Control: WPF's own reading of TRT's copy, in the same process, is entirely see-through (the cause).
            var raw = Clipboard.GetImage();
            var rawPixels = raw != null ? Bgra(raw) : [];
            check(raw != null && Opaque(rawPixels) == 0, $"3.6.5 DEF-17: the measurement sees WPF read TRT's copy as see-through ({(raw == null ? "nothing" : $"{Opaque(rawPixels)} of {W * H} opaque")})");

            // The fix: TRT's paste reads it as the solid picture, with its colours.
            var pasted = Transparency.ClipboardPicture();
            var pastedPixels = pasted != null ? Bgra(pasted) : [];
            check(pasted is { PixelWidth: W, PixelHeight: H } && Opaque(pastedPixels) == W * H && pastedPixels[0] == green.B && pastedPixels[1] == green.G && pastedPixels[2] == green.R,
                $"3.6.5 DEF-17: Paste reads the copied area as a solid picture with its colours ({(pasted == null ? "nothing" : $"{Opaque(pastedPixels)} of {W * H} opaque")})");

            // Pasted onto another tab's picture, the item is drawn: rendered as Copy and Save render it, the item's
            // pixels are green over the grey picture underneath.
            var project = new RedactionProject { Media = new MediaReference(Path.Combine(output, "def17.png"), 1, new string('0', 64), 400, 300, 0, false) };
            project.Annotations.Add(new Annotation { Kind = AnnotationKind.Picture, Picture = AnnotationRenderer.PictureText(pasted!), Box = new(120, 140, W, H), Order = 1 });
            var picture = MainWindow.RenderForCopy(Solid(400, 300, Color.FromRgb(128, 128, 128)), project, 0, null, CancellationToken.None);
            var drawn = Bgra(picture); var at = ((140 + 10) * 400 + 120 + 80) * 4;
            check(drawn[at] == green.B && drawn[at + 1] == green.G && drawn[at + 2] == green.R,
                $"3.6.5 DEF-17: the pasted item is drawn on the other tab's picture (pixel {drawn[at + 2]},{drawn[at + 1]},{drawn[at]})");

            // A transparent copy still pastes with its transparency (the PNG beside it is read first).
            check(CaptureController.CopyImage(Solid(20, 10, green, 128)) && Transparency.ClipboardPicture() is { } half && Bgra(half)[3] == 128,
                "3.6.5 DEF-17: a half-transparent copy still pastes half-transparent");
            // A picture that is partly see-through is left as it is; only an entirely see-through one is read as solid.
            var partly = Solid(4, 4, green, 0); var partlyPixels = Bgra(partly); partlyPixels[3] = 255;
            var mixed = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, partlyPixels, 16);
            check(ReferenceEquals(Transparency.Solid(mixed), mixed), "3.6.5 DEF-17: a picture with some see-through pixels keeps them");
        }
        finally { try { if (savedText != null) Clipboard.SetText(savedText); } catch (System.Runtime.InteropServices.COMException) { } }
    }
}
