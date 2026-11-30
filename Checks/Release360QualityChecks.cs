// 3.6.0 Grab & Translate quality overhaul (docs/GRAB-TRANSLATE-QUALITY-RESULTS.md): checks for each stage, on small drawn
// pictures. Stage B, OCR preparation: a dark page is read as dark text on light, text on a coloured button that the page
// reading misses is looked for again, and plain OCR is left as it was.
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;
using TinyRedaction.Desktop.Ocr;

internal static class Release360QualityChecks
{
    public static void Run(string output, Action<bool, string> check)
    {
        StageB(check);
    }

    // ---- Drawing ---------------------------------------------------------------------------------------------------
    private sealed class Canvas(int width, int height, Color paper)
    {
        public readonly int Width = width, Height = height;
        private readonly List<Action<DrawingContext>> draws = [];
        public void Text(string text, double size, Point at, Color ink, bool bold = false) => draws.Add(dc => dc.DrawText(Formatted(text, size, ink, bold), at));
        public void Fill(Rect r, Color colour) => draws.Add(dc => dc.DrawRectangle(new SolidColorBrush(colour), null, r));
        public BitmapSource Bitmap()
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) { dc.DrawRectangle(new SolidColorBrush(paper), null, new Rect(0, 0, Width, Height)); foreach (var d in draws) d(dc); }
            var rtb = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32); rtb.Render(visual);
            var p = new byte[Width * Height * 4]; rtb.CopyPixels(p, Width * 4, 0);
            for (var i = 3; i < p.Length; i += 4) p[i] = 255; // A screenshot is opaque.
            var b = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, p, Width * 4); b.Freeze();
            return b;
        }
    }
    private static FormattedText Formatted(string text, double size, Color ink, bool bold) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal), size, new SolidColorBrush(ink), 1.0);
    private static Int32Rect Box(string text, double size, Point at, bool bold = false)
    {
        var f = Formatted(text, size, Colors.Black, bold); var g = f.BuildGeometry(at).Bounds;
        return new((int)Math.Floor(g.X), (int)Math.Floor(g.Y), (int)Math.Ceiling(g.Width) + 1, (int)Math.Ceiling(g.Height) + 1);
    }
    private static bool Overlap(Int32Rect a, Int32Rect b) => a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;

    // ---- Stage B ---------------------------------------------------------------------------------------------------
    private static readonly Color Dark = Color.FromRgb(0x1E, 0x1E, 0x22), Light = Color.FromRgb(0xE6, 0xE6, 0xE6), Orange = Color.FromRgb(255, 165, 0);

    private static void StageB(Action<bool, string> check)
    {
        // A dark page: light text on near black, and a white word on an orange button.
        var page = new Canvas(520, 110, Dark);
        page.Text("Welcome back to the forum", 20, new Point(12, 14), Light);
        page.Fill(new Rect(330, 60, 96, 34), Orange);
        page.Text("Search", 18, new Point(348, 64), Colors.White, bold: true);
        var bitmap = page.Bitmap();
        var bgra = OcrPreprocess.Bgra(bitmap);
        var welcome = Box("Welcome back to the forum", 20, new Point(12, 14));
        var search = Box("Search", 18, new Point(348, 64), bold: true);

        var grey = OcrPreprocess.Luminance(bgra, bitmap.PixelWidth, bitmap.PixelHeight);
        byte At(int x, int y) => grey.Pixels[y * grey.Width + x];
        var inkDarkest = Enumerable.Range(welcome.X, welcome.Width).SelectMany(x => Enumerable.Range(welcome.Y, welcome.Height).Select(y => At(x, y))).Min();
        check(At(4, 4) > 200 && inkDarkest < 80, $"3.6.0 quality B: a dark page is given to the engine as dark text on light paper (paper {At(4, 4)}, text {inkDarkest})");

        var ink = OcrPreprocess.Page(bgra, bitmap.PixelWidth, bitmap.PixelHeight);
        var areas = OcrPreprocess.Uncovered(ink, [welcome]);
        check(areas.Count >= 1 && areas.Any(a => Overlap(a, search)) && !areas.Any(a => Overlap(a, welcome)),
            $"3.6.0 quality B: white text on an orange button that no word covers is found as a line to read again ({areas.Count} areas)");
        var left = OcrPreprocess.Uncovered(ink, [welcome, search]);
        check(left.Count == 0, $"3.6.0 quality B: nothing is looked for again where a line was read, nor round it ({string.Join(", ", left.Select(a => $"{a.X},{a.Y} {a.Width}x{a.Height}"))})");

        using var service = new OcrService(new ManagedPolicy());
        OcrService.RescueTried = 0;
        var plain = service.ReadAsync(bitmap, "eng", true, null, CancellationToken.None).GetAwaiter().GetResult();
        check(OcrService.RescueTried == 0, "3.6.0 quality B: plain OCR reads as before, with no second look for missed text");
        var refined = service.ReadAsync(bitmap, "eng", true, null, CancellationToken.None, OcrRefinement.GrabTranslate).GetAwaiter().GetResult();
        var text = OcrDocument.TextOf(refined.Result);
        check(text.Contains("Welcome back to the forum") && text.Contains("Search"),
            $"3.6.0 quality B: Grab and Translate reads a dark page and a coloured button's text (read “{text.ReplaceLineEndings(" / ")}”; plain OCR “{OcrDocument.TextOf(plain.Result).ReplaceLineEndings(" / ")}”)");
        var words = refined.Result.Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Words).ToList();
        check(words.Count(w => w.Text.Contains("Search")) == 1 && words.Where(w => w.Text.Contains("Search")).All(w => Overlap(w.Bounds, search)),
            "3.6.0 quality B: text found on the second look is placed where it is in the picture, and read once");
    }
}
