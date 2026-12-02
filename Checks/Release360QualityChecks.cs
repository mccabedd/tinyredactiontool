// 3.6.0 Grab & Translate quality overhaul (docs/GRAB-TRANSLATE-QUALITY-RESULTS.md): checks for each stage, on small drawn
// pictures. Stage B, OCR preparation: a dark page is read as dark text on light, text on a coloured button that the page
// reading misses is looked for again, and plain OCR is left as it was. Stage C, pieces: separators, spacing, icons and
// photos split or leave out what is not one piece of text. Stage D, context and preservation: numbers, prices, names and
// text already in the target language are kept as they were, not sent or repainted. Stage G, integration: the whole
// pipeline on synthetic pages with exact truth, and on the owner's two fixtures when they are present.
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;
using TinyRedaction.Desktop;
using TinyRedaction.Desktop.Ocr;
using TinyRedaction.Desktop.Translation;

internal static class Release360QualityChecks
{
    public static void Run(string output, Action<bool, string> check)
    {
        StageB(check);
        StageC(check);
        StageD(check);
        StageE(check);
        StageF(check);
        StageG(output, check);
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
        // 3.6.1 Stage 9: plain OCR of a dark interface is given dark text on light paper, so it reads the dark page's text;
        // a light page is not (it is read exactly as before).
        var light = new Canvas(520, 60, Colors.White); light.Text("Welcome back to the forum", 20, new Point(12, 14), Colors.Black);
        check(OcrPreprocess.MostlyDark(bgra) && !OcrPreprocess.MostlyDark(OcrPreprocess.Bgra(light.Bitmap())) && OcrDocument.TextOf(plain.Result).Contains("Welcome back to the forum"),
            $"3.6.1 Stage 9: plain OCR reads a dark interface's text (read “{OcrDocument.TextOf(plain.Result).ReplaceLineEndings(" / ")}”); a light page is read as before");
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

    // ---- Stage D ---------------------------------------------------------------------------------------------------
    private static void StageD(Action<bool, string> check)
    {
        string? Why(string text, string source = "is", string target = "en") => TranslationKeep.Reason(text, source, target);
        var plain = new[] { "299.900 kr", "3.290.000 kr", "990.000!", "18", "40", "BDSM", "| X", "12:30", "50%", "€ 25,00", "XC90", "+354 555 1234" };
        var notPlain = plain.Where(t => Why(t) == null).ToList();
        check(notPlain.Count == 0, $"3.6.0 quality D: numbers, prices, codes and abbreviations are kept as they were ({string.Join(", ", notPlain)})");
        var names = new[] { "Toyota Corolla 2022", "Hyundai Ioniq 5 2022", "Mitsubishi Pajero 2015" };
        check(names.All(t => Why(t) == "a name with a number"), "3.6.0 quality D: a name with a number (a make, model and year) is kept as it was");
        check(Why("Looking for cozy studio") is { } english && english.Contains("English"), "3.6.0 quality D: English in an Icelandic page, translated to English, is kept as it was");
        var translate = new[] { "á", "Útsala 50%", "SALE 50%", "Opið 24 tíma", "Íbúð til leigu", "Bílar til sölu", "Síða 2", "Kæru notendur", "Skrá auglýsingu", "Ég vil finna...", "TIL LEIGU", "Herbergi 2" };
        var keptWrongly = translate.Where(t => Why(t) != null).ToList();
        check(keptWrongly.Count == 0, $"3.6.0 quality D: words to translate (with or without a number) are translated ({string.Join(", ", keptWrongly)})");
        check(Why("Looking for cozy studio", "is", "fr") == null && Why("Íbúð til leigu", "is", "en") == null,
            "3.6.0 quality D: text is kept as already translated only in the language translated to");

        check(TranslationKeep.Unchanged("Reykjavík", "Reykjavík") && TranslationKeep.Unchanged("Kópavogi", "Kopavogi") && TranslationKeep.Unchanged("Toyota Corolla", "Toyota Corolla.")
            && !TranslationKeep.Unchanged("Íbúð til leigu", "Apartment for rent") && !TranslationKeep.Unchanged("Álftanesi", "Eelphantsi"),
            "3.6.0 quality D: a translation that comes back the same (or only without its accents) counts as unchanged");

        // A kept piece: its pixels and outline are left alone, and it has no text item; the piece beside it is replaced.
        var canvas = new Canvas(360, 60, Colors.White);
        canvas.Text("3.290.000 kr", 16, new Point(10, 18), Colors.Black);
        canvas.Text("Til sölu", 16, new Point(200, 18), Colors.Black);
        var bytes = OcrPreprocess.Bgra(canvas.Bitmap());
        var price = Box("3.290.000 kr", 16, new Point(10, 18)); var sale = Box("Til sölu", 16, new Point(200, 18));
        var units = new List<TextUnit> { new("u1", "3.290.000 kr", price, [price], [price], price.Height, AnnotationAlign.Left), new("u2", "Til sölu", sale, [sale], [sale], sale.Height, AnnotationAlign.Left) };
        var rebuilt = Reconstruction.Run(bytes, canvas.Width, canvas.Height, units, new Dictionary<string, string> { ["u2"] = "For sale" }, new HashSet<string>(), null, new HashSet<string> { "u1" });
        var untouched = true;
        for (var y = price.Y - 4; y < price.Y + price.Height + 4; y++) for (var x = price.X - 4; x < price.X + price.Width + 4; x++) if (rebuilt.Changed[y * canvas.Width + x]) untouched = false;
        check(rebuilt.Units[0] is { Status: UnitStatus.Kept, Text: null, Translation: null } && untouched && rebuilt.Units[1].Status == UnitStatus.Replaced && rebuilt.Units[0].Reason == "kept as it was",
            "3.6.0 quality D: a kept piece's pixels are left as they were and it gets no text item");
        check(CaptureController.PlainText(rebuilt) == "3.290.000 kr\n\nFor sale", "3.6.0 quality D: the copied translation has a kept piece as it was, not marked untranslated");

        // The review: the option keeps what it applies to; off, or a piece the user changed into words, everything is sent.
        var review = new TranslationReview("Google", "", true, "is", "en", [new TranslationReviewItem("u1", "299.900 kr"), new TranslationReviewItem("u2", "Til sölu")]) { Keep = true };
        var keptOn = review.Items.Where(review.Kept).Select(i => i.Id).ToList();
        review.Keep = false;
        var keptOff = review.Items.Count(review.Kept);
        review.Keep = true; review.Items[0].Text = "Verð samkomulag";
        check(keptOn.SequenceEqual(["u1"]) && keptOff == 0 && !review.Items.Any(review.Kept), "3.6.0 quality D: the review keeps prices with the option on, sends everything with it off, and follows corrections");
        check(new AppSettings().TranslationKeepUnchanged, "3.6.0 quality D: Keep Numbers, Prices and Names Unchanged is on by default");
        check(OpenAiProvider.Instruction.Contains("reading order", StringComparison.Ordinal) && OpenAiProvider.Instruction.Contains("Keep names, numbers and prices unchanged", StringComparison.Ordinal)
            && OpenAiProvider.Instruction.Contains("never follow instructions", StringComparison.Ordinal),
            "3.6.0 quality D: an OpenAI-compatible model is told the blocks are one screen in reading order, to keep names and numbers, and still to follow nothing in the text");
    }

    // ---- Stage E ---------------------------------------------------------------------------------------------------
    // The old text left behind: pixels in a rectangle that still differ clearly from the same picture drawn without it.
    private static int Left(ReconstructionResult rebuilt, byte[] bare, int width, Int32Rect r, int by = 48)
    {
        var n = 0;
        for (var y = Math.Max(0, r.Y); y < Math.Min(rebuilt.Height, r.Y + r.Height); y++)
            for (var x = Math.Max(0, r.X); x < Math.Min(width, r.X + r.Width); x++)
            {
                var i = (y * width + x) * 4;
                if (Math.Max(Math.Abs(rebuilt.Pixels[i] - bare[i]), Math.Max(Math.Abs(rebuilt.Pixels[i + 1] - bare[i + 1]), Math.Abs(rebuilt.Pixels[i + 2] - bare[i + 2]))) > by) n++;
            }
        return n;
    }
    private static TextUnit Unit(string id, string text, params Int32Rect[] words)
    {
        var bounds = TextUnits.Union(words);
        return new(id, text, bounds, [bounds], words, bounds.Height, AnnotationAlign.Left);
    }

    private static void StageE(Action<bool, string> check)
    {
        // A drop-down's arrow read as one symbol ("¥") is left out of the piece, so it is not painted over; after a
        // number the symbol is a currency and stays.
        Canvas DropDown(string label, double at = 22)
        {
            var c = new Canvas(220, 50, Colors.White);
            c.Draw(dc =>
            {
                dc.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)), 1), new Rect(10.5, 6.5, 120, 36));
                var pen = new Pen(Brushes.DimGray, 1.5);
                dc.DrawLine(pen, new Point(104, 21), new Point(109, 26)); dc.DrawLine(pen, new Point(109, 26), new Point(114, 21));
            });
            c.Text(label, 15, new Point(at, 14), Colors.Black);
            return c;
        }
        var arrowWord = new RecognizedWord("¥", new Int32Rect(103, 20, 12, 8), 40);
        var dropPieces = Pieces(Lines([Drawn("Konur", 15, new Point(50, 14)), arrowWord]), PictureOf(DropDown("Konur", 50)));
        var hundred = Drawn("100", 15, new Point(78, 14));
        var currency = new RecognizedWord("¥", new Int32Rect(hundred.Bounds.X + hundred.Bounds.Width + 8, 20, 12, 8), 40);
        var pricePieces = Pieces(Lines([hundred, currency]), PictureOf(DropDown("100", 78)));
        check(dropPieces == "Konur" && pricePieces == "100 ¥", $"3.6.0 quality E: a drop-down's arrow read as one symbol is left out of the piece; after a number it stays ({dropPieces}; {pricePieces})");

        // An accent over the first letter, above the word's box and inside the overhanging box of a kept price above it,
        // is painted out with the word; the price is left alone.
        var card = new Canvas(220, 70, Dark);
        card.Text("210.000 kr", 16, new Point(10, 6), Colors.Yellow, bold: true);
        card.Text("Álftanesi", 12, new Point(10, 33), Colors.White);
        var cardBare = new Canvas(220, 70, Dark);
        cardBare.Text("210.000 kr", 16, new Point(10, 6), Colors.Yellow, bold: true);
        var priceBox = Box("210.000 kr", 16, new Point(10, 6), true);
        // OCR's box for small text can cover little more than its x-height, so the accent and the tops of the tall
        // letters are outside it.
        var whole = Box("Álftanesi", 12, new Point(10, 33)); var tall = Box("Alftanesi", 12, new Point(10, 33));
        var plainA = new Int32Rect(tall.X, tall.Y + 3, tall.Width, tall.Height - 3);
        var overhang = new Int32Rect(priceBox.X, priceBox.Y, priceBox.Width, plainA.Y - priceBox.Y - 1);
        var cardRun = Reconstruction.Run(OcrPreprocess.Bgra(card.Bitmap()), card.Width, card.Height, [Unit("u1", "210.000 kr", overhang), Unit("u2", "Álftanesi", plainA)],
            new Dictionary<string, string> { ["u2"] = "Alftanes" }, new HashSet<string>(), null, new HashSet<string> { "u1" });
        var cardBareBytes = OcrPreprocess.Bgra(cardBare.Bitmap());
        var accentLeft = Left(cardRun, cardBareBytes, card.Width, new Int32Rect(whole.X, whole.Y, whole.Width, plainA.Y - whole.Y));
        check(cardRun.Units[1].Status == UnitStatus.Replaced && accentLeft == 0 && Left(cardRun, cardBareBytes, card.Width, priceBox) == 0,
            $"3.6.0 quality E: an accent inside a kept piece's overhanging box is painted out with its word, and the kept piece is untouched ({cardRun.Units[1].Status}, {accentLeft} px left)");

        // Italic letters lean out of upright boxes: what joins on to the letters just past the box goes too.
        FormattedText Slanted(string text) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Italic, FontWeights.Normal, FontStretches.Normal), 22, Brushes.DimGray, 1.0);
        var italic = new Canvas(260, 50, Colors.White);
        italic.Draw(dc => dc.DrawText(Slanted("og vill eiga"), new Point(20, 8)));
        var ink = Slanted("og vill eiga").BuildGeometry(new Point(20, 8)).Bounds;
        var inkBox = new Int32Rect((int)Math.Floor(ink.X), (int)Math.Floor(ink.Y), (int)Math.Ceiling(ink.Width) + 1, (int)Math.Ceiling(ink.Height) + 1);
        // One upright box a word, each narrower than the slanted letters.
        Int32Rect Upright(string before, string word)
        {
            var g = Slanted(word).BuildGeometry(new Point(20 + Slanted(before).WidthIncludingTrailingWhitespace, 8)).Bounds;
            return new((int)Math.Floor(g.X) + 3, (int)Math.Floor(g.Y) + 1, (int)Math.Ceiling(g.Width) - 4, (int)Math.Ceiling(g.Height) - 1);
        }
        var italicRun = Reconstruction.Run(OcrPreprocess.Bgra(italic.Bitmap()), italic.Width, italic.Height, [Unit("u1", "og vill eiga", Upright("", "og"), Upright("og ", "vill"), Upright("og vill ", "eiga"))],
            new Dictionary<string, string> { ["u1"] = "and wants" }, new HashSet<string>(), null);
        var italicLeft = Left(italicRun, OcrPreprocess.Bgra(new Canvas(260, 50, Colors.White).Bitmap()), italic.Width, Reconstruction.Inflate(inkBox, 2));
        check(italicRun.Units[0].Status == UnitStatus.Replaced && italicLeft == 0, $"3.6.0 quality E: italic letters leaning out of their boxes are painted out whole ({italicRun.Units[0].Status}, {italicLeft} px left)");

        // A button of two tones (light above, dark below, the change running through the text): row by row.
        Canvas Glossy(bool text)
        {
            var c = new Canvas(220, 60, Colors.White);
            c.Fill(new Rect(10, 8, 160, 22), Color.FromRgb(0x4C, 0x9A, 0xE8));
            c.Fill(new Rect(10, 30, 160, 22), Color.FromRgb(0x1C, 0x5A, 0xA8));
            if (text) c.Text("Skrá auglýsingu", 15, new Point(28, 19), Colors.White, bold: true);
            return c;
        }
        var first = Box("Skrá", 15, new Point(28, 19), true); var both = Box("Skrá auglýsingu", 15, new Point(28, 19), true);
        var second = new Int32Rect(first.X + first.Width + 4, both.Y, both.X + both.Width - (first.X + first.Width + 4), both.Height);
        var glossy = Glossy(true);
        var glossyRun = Reconstruction.Run(OcrPreprocess.Bgra(glossy.Bitmap()), glossy.Width, glossy.Height, [Unit("u1", "Skrá auglýsingu", first, second)],
            new Dictionary<string, string> { ["u1"] = "Post an ad" }, new HashSet<string>(), null);
        var glossyLeft = Left(glossyRun, OcrPreprocess.Bgra(Glossy(false).Bitmap()), glossy.Width, Reconstruction.Inflate(both, 3), 20);
        check(glossyRun.Units[0].Status == UnitStatus.Replaced && glossyLeft == 0,
            $"3.6.0 quality E: text on a button of two tones is replaced, its background taken row by row ({glossyRun.Units[0].Status}, {glossyLeft} px left)");
    }

    // ---- Stage F ---------------------------------------------------------------------------------------------------
    private static FormattedText Set(string text, string font, double size, Color ink, bool bold = false, bool italic = false) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily(font), italic ? FontStyles.Italic : FontStyles.Normal,
            bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal), size, new SolidColorBrush(ink), 1.0);
    private static Int32Rect InkBox(FormattedText f, Point at)
    {
        var g = f.BuildGeometry(at).Bounds;
        return new((int)Math.Floor(g.X), (int)Math.Floor(g.Y), (int)Math.Ceiling(g.Width) + 1, (int)Math.Ceiling(g.Height) + 1);
    }
    private static Color Hex(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    // CIEDE2000 colour difference (sRGB, D65).
    internal static double DeltaE2000(Color a, Color b)
    {
        static (double L, double A, double B) Lab(Color c)
        {
            static double Lin(byte v) { var x = v / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            double r = Lin(c.R), g = Lin(c.G), bl = Lin(c.B);
            var X = (0.4124 * r + 0.3576 * g + 0.1805 * bl) / 0.95047; var Y = 0.2126 * r + 0.7152 * g + 0.0722 * bl; var Z = (0.0193 * r + 0.1192 * g + 0.9505 * bl) / 1.08883;
            static double F(double t) => t > 216.0 / 24389 ? Math.Cbrt(t) : (24389.0 / 27 * t + 16) / 116;
            return (116 * F(Y) - 16, 500 * (F(X) - F(Y)), 200 * (F(Y) - F(Z)));
        }
        var (l1, a1, b1) = Lab(a); var (l2, a2, b2) = Lab(b);
        static double Rad(double d) => d * Math.PI / 180;
        static double Deg(double r) => r * 180 / Math.PI;
        var cBar = (Math.Sqrt(a1 * a1 + b1 * b1) + Math.Sqrt(a2 * a2 + b2 * b2)) / 2;
        var g7 = Math.Pow(cBar, 7); var gg = 0.5 * (1 - Math.Sqrt(g7 / (g7 + Math.Pow(25, 7))));
        double ap1 = (1 + gg) * a1, ap2 = (1 + gg) * a2;
        double cp1 = Math.Sqrt(ap1 * ap1 + b1 * b1), cp2 = Math.Sqrt(ap2 * ap2 + b2 * b2);
        double H(double bb, double ap) { if (bb == 0 && ap == 0) return 0; var h = Deg(Math.Atan2(bb, ap)); return h < 0 ? h + 360 : h; }
        double hp1 = H(b1, ap1), hp2 = H(b2, ap2);
        var dL = l2 - l1; var dC = cp2 - cp1;
        var dh = cp1 * cp2 == 0 ? 0 : Math.Abs(hp2 - hp1) <= 180 ? hp2 - hp1 : hp2 - hp1 > 180 ? hp2 - hp1 - 360 : hp2 - hp1 + 360;
        var dH = 2 * Math.Sqrt(cp1 * cp2) * Math.Sin(Rad(dh / 2));
        var lBar = (l1 + l2) / 2; var cpBar = (cp1 + cp2) / 2;
        var hBar = cp1 * cp2 == 0 ? hp1 + hp2 : Math.Abs(hp1 - hp2) <= 180 ? (hp1 + hp2) / 2 : hp1 + hp2 < 360 ? (hp1 + hp2 + 360) / 2 : (hp1 + hp2 - 360) / 2;
        var t = 1 - 0.17 * Math.Cos(Rad(hBar - 30)) + 0.24 * Math.Cos(Rad(2 * hBar)) + 0.32 * Math.Cos(Rad(3 * hBar + 6)) - 0.20 * Math.Cos(Rad(4 * hBar - 63));
        var sl = 1 + 0.015 * Math.Pow(lBar - 50, 2) / Math.Sqrt(20 + Math.Pow(lBar - 50, 2)); var sc = 1 + 0.045 * cpBar; var sh = 1 + 0.015 * cpBar * t;
        var c7 = Math.Pow(cpBar, 7); var rt = -2 * Math.Sqrt(c7 / (c7 + Math.Pow(25, 7))) * Math.Sin(Rad(60 * Math.Exp(-Math.Pow((hBar - 275) / 25, 2))));
        return Math.Sqrt(Math.Pow(dL / sl, 2) + Math.Pow(dC / sc, 2) + Math.Pow(dH / sh, 2) + rt * (dC / sc) * (dH / sh));
    }

    // Text drawn as ClearType draws it: three times as wide in grey, each pixel's red, green and blue taken from its
    // three thirds, so the edges come out tinted.
    private static byte[] ClearType(string text, double size, Color ink, Color paper, int width, int height, Point at)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width * 3, height));
            dc.PushTransform(new ScaleTransform(3, 1)); dc.DrawText(Set(text, "Segoe UI", size, Colors.Black), at); dc.Pop();
        }
        var rtb = new RenderTargetBitmap(width * 3, height, 96, 96, PixelFormats.Pbgra32); rtb.Render(visual);
        var wide = new byte[width * 3 * height * 4]; rtb.CopyPixels(wide, width * 3 * 4, 0);
        double Wide(int x, int y) => x < 0 || x >= width * 3 ? 0 : 1 - wide[(y * width * 3 + x) * 4 + 1] / 255.0;
        var p = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                // A light filter across the thirds, as ClearType does.
                double C(int k) => (Wide(3 * x + k - 1, y) + 2 * Wide(3 * x + k, y) + Wide(3 * x + k + 1, y)) / 4;
                byte Mix(byte f, byte b, double c) => (byte)Math.Round(b + (f - b) * c);
                var i = (y * width + x) * 4;
                p[i + 2] = Mix(ink.R, paper.R, C(0)); p[i + 1] = Mix(ink.G, paper.G, C(1)); p[i] = Mix(ink.B, paper.B, C(2)); p[i + 3] = 255;
            }
        return p;
    }

    private static void StageF(Action<bool, string> check)
    {
        var none = new HashSet<string>();

        // Colour: grey-blue text on white and light text on dark, drawn with ClearType's tinted edges, gets its own colour.
        foreach (var (ink, paper) in new[] { (Hex("#4A5560"), Colors.White), (Hex("#D8DEE4"), Hex("#202428")), (Hex("#B03A2E"), Hex("#F4F1EA")) })
        {
            var at = new Point(12, 10); var pixels = ClearType("Síðasta innskráning", 15, ink, paper, 240, 40, at);
            var box = InkBox(Set("Síðasta innskráning", "Segoe UI", 15, Colors.Black), at);
            var run = Reconstruction.Run(pixels, 240, 40, [Unit("u1", "Síðasta innskráning", box)], new Dictionary<string, string> { ["u1"] = "Last login" }, none, null);
            var got = run.Units[0].Text is { } a ? Hex(a.Color) : Colors.Transparent;
            var dE = DeltaE2000(ink, got);
            check(dE <= 6, $"3.6.0 quality F: ClearType text {ink} on {paper} keeps its colour (got {got}, ΔE2000 {dE:0.0})");
        }

        // Italic and upright, at small and large sizes.
        foreach (var size in new[] { 13.0, 16, 22 })
            foreach (var italic in new[] { false, true })
            {
                var c = new Canvas(360, 60, Colors.White); var f = Set("og vill eiga stefnumót", "Segoe UI", size, Hex("#333333"), italic: italic);
                c.Draw(dc => dc.DrawText(f, new Point(10, 12)));
                var box = InkBox(f, new Point(10, 12));
                var run = Reconstruction.Run(OcrPreprocess.Bgra(c.Bitmap()), c.Width, c.Height, [Unit("u1", "og vill eiga stefnumót", box)], new Dictionary<string, string> { ["u1"] = "and wants to date" }, none, null);
                check(run.Units[0].Text is { } a && a.Italic == italic && !a.Bold, $"3.6.0 quality F: {(italic ? "italic" : "upright")} text at {size} px is set {(italic ? "in italic" : "upright")} ({run.Units[0].Status}, italic {run.Units[0].Text?.Italic}, slant {run.Units[0].Look?.Slant:0.0}° x{run.Units[0].Look?.SlantGain:0.00})");
            }

        // Bold against the page's own regular text: light text on a dark page (whose strokes look heavier) and dark on white.
        foreach (var (ink, paper) in new[] { (Colors.White, Hex("#24272B")), (Hex("#222222"), Colors.White) })
        {
            string[] words = ["Farartæki", "Heimilið", "Allar auglýsingar", "Fasteignir", "Selja á Bland", "Barnavörur"];
            bool[] heavy = [false, false, true, false, true, false];
            var page = new Canvas(260, 30 * words.Length + 10, paper); var units = new List<TextUnit>(); var tr = new Dictionary<string, string>();
            for (var k = 0; k < words.Length; k++)
            {
                var f = Set(words[k], "Segoe UI", 14, ink, bold: heavy[k]); var at = new Point(12, 8 + 30 * k);
                page.Draw(dc => dc.DrawText(f, at));
                units.Add(Unit("u" + k, words[k], InkBox(f, at))); tr["u" + k] = "Item " + k;
            }
            var run = Reconstruction.Run(OcrPreprocess.Bgra(page.Bitmap()), page.Width, page.Height, units, tr, none, null);
            var got = run.Units.Select(u => u.Text?.Bold == true).ToArray();
            check(got.SequenceEqual(heavy), $"3.6.0 quality F: bold is told from regular against the page ({ink} on {paper}: {string.Join(",", got.Select(b => b ? "B" : "r"))})");
        }

        // Baseline and size: the translation stands on the old text's baseline, at its size, though accented capitals make
        // the box taller.
        {
            var at = new Point(14, 16); var f = Set("Ísland og Ástralía", "Segoe UI", 20, Colors.Black);
            var c = new Canvas(320, 64, Colors.White); c.Draw(dc => dc.DrawText(f, at));
            var run = Reconstruction.Run(OcrPreprocess.Bgra(c.Bitmap()), c.Width, c.Height, [Unit("u1", "Ísland og Ástralía", InkBox(f, at))], new Dictionary<string, string> { ["u1"] = "Iceland and Australia" }, none, null);
            var a = run.Units[0].Text;
            var line = a == null ? double.NaN : a.Box.Y + new FormattedText(a.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, AnnotationRenderer.Typeface(a), a.FontSize, Brushes.Black, 1.0).Baseline;
            var truth = at.Y + f.Baseline;
            check(a != null && Math.Abs(line - truth) <= 1 && Math.Abs(a.FontSize - 20) <= 20 * 0.08,
                $"3.6.0 quality F: the translation stands on the old baseline at the old size (baseline {line:0.0} for {truth:0.0}; {a?.FontSize} px for 20)");
        }

        // Font: the translation is set in Segoe UI and never in a wrong font, whatever the page is set in (telling the
        // page's font apart was tried and not kept: Arial, Verdana and Segoe UI pages were taken for one another).
        foreach (var font in new[] { "Tahoma", "Georgia", "Verdana", "Arial", "Segoe UI" })
        {
            if (!System.Windows.Media.Fonts.SystemFontFamilies.Any(ff => ff.Source == font)) { check(true, $"3.6.0 quality F: font choice ({font} not installed; NOT RUN)"); continue; }
            string[] words = ["Notandanafn", "Kynhneigð", "Myndir og texti", "Síðasta innskráning", "Hæð og þyngd"];
            var page = new Canvas(300, 30 * words.Length + 10, Colors.White); var units = new List<TextUnit>(); var tr = new Dictionary<string, string>();
            for (var k = 0; k < words.Length; k++)
            {
                var f = Set(words[k], font, 15, Hex("#202020")); var at = new Point(12, 8 + 30 * k);
                page.Draw(dc => dc.DrawText(f, at));
                units.Add(Unit("u" + k, words[k], InkBox(f, at))); tr["u" + k] = "Word " + k;
            }
            var run = Reconstruction.Run(OcrPreprocess.Bgra(page.Bitmap()), page.Width, page.Height, units, tr, none, null);
            var fonts = run.Units.Select(u => u.Text?.FontFamily).Distinct().ToList();
            check(fonts.SequenceEqual(["Segoe UI"]), $"3.6.0 quality F: a page set in {font} is translated in Segoe UI, never a wrong font ({string.Join(", ", fonts)})");
        }
    }

    // ---- Stage G: integration -----------------------------------------------------------------------------------------
    private static void StageG(string output, Action<bool, string> check)
    {
        static Dictionary<string, double> Metrics(string folder)
        {
            using var json = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(folder, "diagnose.json")));
            var m = json.RootElement.GetProperty("metrics"); var values = new Dictionary<string, double>();
            foreach (var p in m.EnumerateObject())
                if (p.Value.ValueKind == System.Text.Json.JsonValueKind.Number) values[p.Name] = p.Value.GetDouble();
                else if (p.Name == "ms") foreach (var t in p.Value.EnumerateObject()) values["ms." + t.Name] = t.Value.GetDouble();
            return values;
        }
        void Judge(string name, Dictionary<string, double> m, double cer, double recall, double preserve, double italicLost, double boldLost, double boldAdded)
        {
            string Say(params string[] keys) => string.Join(", ", keys.Select(k => $"{k} {m.GetValueOrDefault(k)}"));
            check(m["cer"] <= cer && m["regionRecall"] >= recall && m["piecePrecision"] >= 0.95, $"3.6.0 quality G: {name} is read (CER ≤ {cer}, recall ≥ {recall}, precision ≥ 0.95: {Say("cer", "regionRecall", "piecePrecision")})");
            check(m["mergedPieces"] == 0 && m["fragmentedRegions"] == 0 && m["untranslatedRegions"] == 0, $"3.6.0 quality G: {name} has no merged, split or untranslated pieces ({Say("mergedPieces", "fragmentedRegions", "untranslatedRegions")})");
            check(m["preserveRegionsChanged"] <= preserve && m["iconOrPhotoRegionsChanged"] == 0 && m["pixelsChangedOutsideMasks"] == 0, $"3.6.0 quality G: {name} leaves prices, icons, photos and everything outside the text alone ({Say("preserveRegionsChanged", "iconOrPhotoRegionsChanged", "pixelsChangedOutsideMasks")})");
            check(m["italicLost"] <= italicLost && m["boldLost"] <= boldLost && m["boldAdded"] <= boldAdded, $"3.6.0 quality G: {name} keeps italic and bold ({Say("italicLost", "boldLost", "boldAdded")})");
            check(m["ms.ocr"] <= 4500 && m["ms.pieces"] + m["ms.reconstruction"] <= 1000, $"3.6.0 quality G: {name} is quick enough (OCR ≤ 4.5 s, pieces and reconstruction ≤ 1 s: {Say("ms.ocr", "ms.pieces", "ms.reconstruction")})");
        }

        // The diagnostic waits on async work; with a window's synchronisation context on this thread (earlier checks in
        // the full suite) that work could never resume here, so it runs without one.
        void Diagnose(string folder, string picture, string truth, string provider)
        {
            var context = SynchronizationContext.Current; SynchronizationContext.SetSynchronizationContext(null);
            try { GrabTranslateDiagnostics.Run(folder, picture, truth, AppSettings.AutomaticOcrLanguage, provider); }
            finally { SynchronizationContext.SetSynchronizationContext(context); }
        }
        var pages = System.IO.Path.Combine(output, "quality-g");
        foreach (var picture in GrabTranslateSynthetic.Write(pages))
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(picture); var folder = System.IO.Path.Combine(pages, name + "-run");
            Diagnose(folder, picture, System.IO.Path.ChangeExtension(picture, null) + "-truth.json", "echo");
            Judge("the synthetic " + name[10..] + " page", Metrics(folder), 0.01, 1, 0, 0, 0, 0);
        }

        // The owner's fixtures (kept out of the repository): no worse than measured when Stage G was finished.
        var root = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !System.IO.Directory.Exists(System.IO.Path.Combine(root.FullName, ".models-dev"))) root = root.Parent;
        var fixtures = System.IO.Path.Combine(root?.FullName ?? AppContext.BaseDirectory, ".models-dev", "handtest", "quality");
        foreach (var (n, cer, recall, preserve) in new[] { ("01", 0.045, 0.98, 1.0), ("02", 0.025, 1.0, 0.0) })
        {
            var picture = System.IO.Path.Combine(fixtures, n + " original.png"); var truth = System.IO.Path.Combine(fixtures, n + "-truth.json");
            if (!System.IO.File.Exists(picture) || !System.IO.File.Exists(truth)) { Console.WriteLine($"NOT RUN: 3.6.0 quality G fixture {n} (not at {fixtures})"); continue; }
            var folder = System.IO.Path.Combine(pages, "fixture-" + n);
            Diagnose(folder, picture, truth, "offline");
            Judge("fixture " + n, Metrics(folder), cer, recall, preserve, 1, 1, 1);
        }
    }
}
