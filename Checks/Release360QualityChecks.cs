// 3.6.0 Grab & Translate quality overhaul (docs/GRAB-TRANSLATE-QUALITY-RESULTS.md): checks for each stage, on small drawn
// pictures. Stage B, OCR preparation: a dark page is read as dark text on light, text on a coloured button that the page
// reading misses is looked for again, and plain OCR is left as it was. Stage C, pieces: separators, spacing, icons and
// photos split or leave out what is not one piece of text.
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;
using TinyRedaction.Desktop.Ocr;
using TinyRedaction.Desktop.Translation;

internal static class Release360QualityChecks
{
    public static void Run(string output, Action<bool, string> check)
    {
        StageB(check);
        StageC(check);
    }

    // ---- Drawing ---------------------------------------------------------------------------------------------------
    private sealed class Canvas(int width, int height, Color paper)
    {
        public readonly int Width = width, Height = height;
        private readonly List<Action<DrawingContext>> draws = [];
        public void Text(string text, double size, Point at, Color ink, bool bold = false) => draws.Add(dc => dc.DrawText(Formatted(text, size, ink, bold), at));
        public void Fill(Rect r, Color colour) => draws.Add(dc => dc.DrawRectangle(new SolidColorBrush(colour), null, r));
        public void Draw(Action<DrawingContext> draw) => draws.Add(draw);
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

    // ---- Stage C ---------------------------------------------------------------------------------------------------
    private static RecognizedWord W(string text, int x, int y, int w, int h = 16, float confidence = 92) => new(text, new Int32Rect(x, y, w, h), confidence);
    private static RecognitionResult Lines(params RecognizedWord[][] lines) => new(1200, 800, default, "eng", "", 90,
        [new RecognizedBlock(0, 0, default, lines.Select((words, n) => new RecognizedLine(n, string.Join(" ", words.Select(w => w.Text)),
            new Int32Rect(words.Min(w => w.Bounds.X), words.Min(w => w.Bounds.Y), words.Max(w => w.Bounds.X + w.Bounds.Width) - words.Min(w => w.Bounds.X), words.Max(w => w.Bounds.Y + w.Bounds.Height) - words.Min(w => w.Bounds.Y)),
            words, true)).ToList())], [], default, default);
    private static string Pieces(RecognitionResult result, Picture? picture = null) => string.Join(" | ", TextUnits.From(result, picture).Select(u => u.Text));
    private static RecognizedWord Drawn(string text, double size, Point at, bool bold = false, float confidence = 92) => new(text, Box(text, size, at, bold), confidence);
    private static Picture PictureOf(Canvas canvas) => new(OcrPreprocess.Bgra(canvas.Bitmap()), canvas.Width, canvas.Height);

    private static void StageC(Action<bool, string> check)
    {
        // Menu items set apart by spacing alone: wider than four of the line's ordinary gaps, though under the old fixed limit.
        var menu = Pieces(Lines([W("All", 10, 10, 24), W("adverts", 39, 10, 52), W("Sell", 113, 10, 30), W("on", 148, 10, 16), W("Market", 169, 10, 48), W("Help", 239, 10, 32)]));
        check(menu == "All adverts | Sell on Market | Help", $"3.6.0 quality C: menu items set apart by wide spacing are separate pieces ({menu})");
        var sentence = Pieces(Lines([W("Prices", 10, 10, 44), W("start", 59, 10, 36), W("at", 100, 10, 14), W("ten", 119, 10, 24), W("crowns", 148, 10, 48)]));
        check(sentence == "Prices start at ten crowns", $"3.6.0 quality C: evenly spaced words stay one piece ({sentence})");

        // Separators: a "=" or "»" between items, and a lone dash in a short heading, end a piece; a dash in a sentence doesn't.
        var separated = Pieces(Lines([W("All", 10, 10, 24), W("adverts", 39, 10, 52), W("=", 96, 10, 8), W("Sell", 109, 10, 30), W("»", 144, 10, 8), W("Help", 157, 10, 32)]));
        check(separated == "All adverts | Sell | Help", $"3.6.0 quality C: separator glyphs (=, ») end a piece and are left out ({separated})");
        var heading = Pieces(Lines([W("Vehicles", 10, 10, 60), W("-", 75, 10, 6), W("View", 86, 10, 34)]));
        check(heading == "Vehicles | View", $"3.6.0 quality C: a lone dash in a short heading separates its parts ({heading})");
        var dashSentence = Pieces(Lines([W("We", 10, 10, 20), W("never", 35, 10, 40), W("ask", 80, 10, 26), W("-", 111, 10, 6), W("not", 122, 10, 24), W("once", 151, 10, 34), W("-", 190, 10, 6), W("for", 201, 10, 22), W("payment", 228, 10, 58)]));
        check(dashSentence == "We never ask - not once - for payment", $"3.6.0 quality C: a dash inside a sentence stays in it ({dashSentence})");

        // A drawing read as letters with a bar inside ("B|L|A|N|D|") is left out; a bar first is a misread letter and kept.
        var logo = Pieces(Lines([W("B|L|aA|N|D|", 10, 10, 90, 24, 0)], [W("|nbox", 10, 50, 40)]));
        check(logo == "|nbox", $"3.6.0 quality C: a word with a bar inside it is a drawing and left out ({logo})");

        // An "&" read as "8." close between two words is text, not an icon.
        var amp = new Canvas(360, 50, Colors.White);
        amp.Text("Sports & health", 16, new Point(10, 12), Colors.Black);
        var sports = Box("Sports", 16, new Point(10, 12)); var and = Box("Sports &", 16, new Point(10, 12)); var health = Box("Sports & health", 16, new Point(10, 12));
        var andBox = new Int32Rect(sports.X + sports.Width + 2, and.Y, and.X + and.Width - (sports.X + sports.Width + 2), and.Height);
        var healthBox = new Int32Rect(and.X + and.Width + 3, health.Y, health.X + health.Width - (and.X + and.Width + 3), health.Height);
        var ampPieces = Pieces(Lines([new RecognizedWord("Sports", sports, 95), new RecognizedWord("8.", andBox, 70), new RecognizedWord("health", healthBox, 95)]), PictureOf(amp));
        check(ampPieces == "Sports 8. health", $"3.6.0 quality C: a glyph set close between two words stays in the piece ({ampPieces})");

        // A photo: noise of many colours, with OCR's guesses in it; a caption under it and a line on plain paper are kept.
        var page = new Canvas(400, 260, Colors.White);
        var random = new Random(7);
        page.Draw(dc =>
        {
            for (var y = 0; y < 128; y += 2)
                for (var x = 0; x < 192; x += 2)
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256))), null, new Rect(16 + x, 16 + y, 2, 2));
        });
        page.Text("Toyota Corolla 2022", 15, new Point(16, 160), Colors.Black);
        page.Text("Posted today", 15, new Point(16, 210), Colors.Black);
        var picture = PictureOf(page);
        var photos = TextUnits.Photos(picture);
        var caption = Drawn("Toyota Corolla 2022", 15, new Point(16, 160));
        var posted = Drawn("Posted today", 15, new Point(16, 210));
        check(photos != null && photos.Contains(new Int32Rect(100, 70, 10, 10)) && !photos.Contains(caption.Bounds) && !photos.Contains(posted.Bounds),
            $"3.6.0 quality C: a photo is found, and the text beside it is not taken for one ({photos?.Count ?? 0} cells)");
        var photoPieces = Pieces(Lines([W("ee", 60, 50, 20, 12, 40)], [W("Pe", 120, 90, 18, 14, 55), W("Sarr", 142, 90, 34, 14, 60)], [W("SALE", 40, 110, 50, 16, 93)], [caption], [posted]), picture);
        check(photoPieces == "SALE | Toyota Corolla 2022 | Posted today",
            $"3.6.0 quality C: unsure words read in a photo are left out; a sure word on it, its caption and other text are kept ({photoPieces})");
        var plain = new Canvas(400, 120, Colors.White);
        plain.Text("Welcome to the forum", 18, new Point(10, 10), Colors.Black);
        plain.Fill(new Rect(10, 60, 160, 40), Color.FromRgb(0x33, 0x66, 0xCC));
        plain.Text("Sign in", 16, new Point(40, 68), Colors.White, bold: true);
        check(TextUnits.Photos(PictureOf(plain)) == null, "3.6.0 quality C: text and a coloured button on plain paper are not a photo");

        // A magnifier glued to a button's word ("QSearch") is cut off; a word that starts with a round letter is left alone.
        var button = new Canvas(260, 60, Colors.White);
        button.Fill(new Rect(10, 8, 150, 44), Orange);
        button.Draw(dc =>
        {
            var pen = new Pen(Brushes.White, 2.5);
            dc.DrawEllipse(null, pen, new Point(30, 25), 7, 7);
            dc.DrawLine(pen, new Point(35, 30), new Point(41, 37));
        });
        button.Text("Search", 16, new Point(50, 18), Colors.White, bold: true);
        button.Text("Online", 16, new Point(170, 18), Colors.Black);
        var buttonPicture = PictureOf(button);
        var search = Box("Search", 16, new Point(50, 18), bold: true);
        var glued = new RecognizedWord("QSearch", new Int32Rect(22, search.Y, search.X + search.Width - 22, search.Height), 85);
        var trimmed = TextUnits.LeadingIcon(buttonPicture, glued);
        check(trimmed.Text == "Search" && trimmed.Bounds.X >= 38 && trimmed.Bounds.X <= search.X + 1,
            $"3.6.0 quality C: an icon read as the first letter of a button's word is cut off (“{trimmed.Text}” at {trimmed.Bounds.X}, word at {search.X})");
        var online = Drawn("Online", 16, new Point(170, 18));
        check(TextUnits.LeadingIcon(buttonPicture, online) == online, "3.6.0 quality C: a word that starts with a round letter keeps it");
    }
}
