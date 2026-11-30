// 3.6.0 checks. M4: Grab & Translate (specs/03 M4, specs/04). The picture work is checked directly on drawn text:
// grouping into pieces, painting out only the glyphs on plain and gradient backgrounds, every other pixel unchanged,
// and pieces left alone by a redaction, a busy background, a border touching the text, a missing translation or one
// that doesn't fit. The editor and capture bar are driven end to end with the bundled OCR engine and a local stand-in
// translation service (never the network): placement and tooltips, cancel at each step, the review, the new tab, the
// redaction coverage frozen with the selection, and policy.
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TinyRedaction.Core;
using TinyRedaction.Desktop;
using TinyRedaction.Desktop.Ocr;
using TinyRedaction.Desktop.Translation;

internal static class Release360M4Checks
{
    public static void Run(string output, Action<bool, string> check)
    {
        var watch = Stopwatch.StartNew();
        var failures = new List<string>();
        void Soft(bool ok, string name) { if (ok) check(true, name); else { failures.Add(name); Console.WriteLine($"FAILED (3.6.0 M4): {name}"); } }
        Units(Soft);
        Pictures(Soft);
        Ui(output, Soft);
        if (failures.Count > 0) check(false, $"{failures.Count} of the 3.6.0 M4 checks; first: {failures[0]}");
        Console.WriteLine($"3.6.0 M4 translate checks took {watch.ElapsedMilliseconds} ms");
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
    private static void Wait(Func<Task> operation)
    {
        Task? task = null; var frame = new DispatcherFrame(); var deadline = DateTime.UtcNow.AddMinutes(2);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        timer.Tick += (_, _) => { if (task?.IsCompleted == true || DateTime.UtcNow >= deadline) frame.Continue = false; };
        Dispatcher.CurrentDispatcher.BeginInvoke(() => { task = operation(); }); timer.Start(); Dispatcher.PushFrame(frame); timer.Stop();
        if (task?.IsCompleted != true) throw new TimeoutException("Translate check timed out.");
        task.GetAwaiter().GetResult();
    }
    private static void Until(Func<bool> done) => Wait(async () => { while (!done()) await Task.Delay(25); });

    // ---- Grouping ------------------------------------------------------------------------------------------------
    private static RecognizedWord W(string text, int x, int y, int w, int h = 16) => new(text, new Int32Rect(x, y, w, h), 92);
    private static RecognizedLine L(int id, bool paragraph, params RecognizedWord[] words)
    {
        var box = new Int32Rect(words.Min(w => w.Bounds.X), words.Min(w => w.Bounds.Y), words.Max(w => w.Bounds.X + w.Bounds.Width) - words.Min(w => w.Bounds.X), words.Max(w => w.Bounds.Y + w.Bounds.Height) - words.Min(w => w.Bounds.Y));
        return new(id, string.Join(' ', words.Select(w => w.Text)), box, words, paragraph);
    }
    private static RecognitionResult R(params RecognizedBlock[] blocks) => new(800, 600, default, "eng", "", 90, blocks, [], default, default);
    private static RecognizedBlock B(int order, params RecognizedLine[] lines) => new(order, order, default, lines);

    private static void Units(Action<bool, string> check)
    {
        // Two controls on one line, far apart: two pieces.
        var buttons = TextUnits.From(R(B(0, L(0, true, W("Save", 10, 10, 40), W("changes", 56, 10, 60), W("Cancel", 300, 10, 50)))));
        check(buttons.Select(u => u.Text).SequenceEqual(["Save changes", "Cancel"]), "3.6.0 M4 pieces: words far apart on one line are separate pieces");
        // A wrapped sentence: long lines, close and lined up, joined; the hyphen at a line end is removed.
        var paragraph = TextUnits.From(R(B(0,
            L(0, true, W("This", 10, 10, 30), W("sentence", 46, 10, 70), W("is", 122, 10, 12), W("long", 140, 10, 34), W("enough", 180, 10, 60), W("to", 246, 10, 14), W("wrap", 266, 10, 40), W("care-", 312, 10, 40)),
            L(1, false, W("fully", 10, 30, 36), W("here.", 52, 30, 40)))));
        check(paragraph.Count == 1 && paragraph[0].Text == "This sentence is long enough to wrap carefully here." && paragraph[0].Lines.Count == 2,
            "3.6.0 M4 pieces: a wrapped paragraph is one piece, de-hyphenated");
        // Short labels one above another stay apart, as do lines starting a paragraph.
        var labels = TextUnits.From(R(B(0, L(0, true, W("Name", 10, 10, 40)), L(1, false, W("Email", 10, 30, 44)), L(2, true, W("Phone", 10, 50, 46)))));
        check(labels.Select(u => u.Text).SequenceEqual(["Name", "Email", "Phone"]), "3.6.0 M4 pieces: stacked short labels stay separate");
        // Blocks in reading order; marks with no letters or digits are not pieces; IDs are safe to send.
        var ordered = TextUnits.From(R(new RecognizedBlock(1, 1, default, [L(0, true, W("Second", 10, 100, 50))]), new RecognizedBlock(0, 0, default, [L(0, true, W("First", 10, 10, 40))]),
            new RecognizedBlock(2, 2, default, [L(0, true, W("•", 10, 200, 8), W("—", 400, 200, 10))])));
        check(ordered.Select(u => u.Text).SequenceEqual(["First", "Second"]) && ordered.Select(u => u.Id).SequenceEqual(["u1", "u2"]), "3.6.0 M4 pieces: reading order kept, punctuation-only marks skipped, simple IDs");
        check(TextUnits.JoinWords(["日本", "語"]) == "日本語" && TextUnits.JoinWords(["Hello", "world"]) == "Hello world", "3.6.0 M4 pieces: Chinese and Japanese words join without spaces");
        var centred = TextUnits.From(R(B(0,
            L(0, true, W("A", 100, 10, 200)), L(1, false, W("B", 150, 30, 100)))));
        check(centred.Count == 2 || centred[0].Align == AnnotationAlign.Centre, "3.6.0 M4 pieces: centred lines are recognised as centred when joined");
    }

    // ---- Pictures ------------------------------------------------------------------------------------------------
    // Text drawn as coverage, then laid over a background made in code, so every pixel is known.
    private static (byte[] Pixels, int Width, int Height, Int32Rect Ink) Draw(string text, double size, int width, int height, Func<int, int, (byte B, byte G, byte R)> background, Color ink, Point at)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, Brushes.Black, 1.0), at);
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); rtb.Render(visual);
        var cover = new byte[width * height * 4]; rtb.CopyPixels(cover, width * 4, 0);
        var pixels = new byte[width * height * 4];
        int left = width, top = height, right = -1, bottom = -1;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var i = y * width + x; var a = cover[i * 4 + 3] / 255.0; var (b, g, r) = background(x, y);
                pixels[i * 4] = (byte)Math.Round(b * (1 - a) + ink.B * a); pixels[i * 4 + 1] = (byte)Math.Round(g * (1 - a) + ink.G * a); pixels[i * 4 + 2] = (byte)Math.Round(r * (1 - a) + ink.R * a); pixels[i * 4 + 3] = 255;
                if (a > 0.1) { left = Math.Min(left, x); top = Math.Min(top, y); right = Math.Max(right, x); bottom = Math.Max(bottom, y); }
            }
        return (pixels, width, height, new Int32Rect(left, top, right - left + 1, bottom - top + 1));
    }
    private static TextUnit Unit(string text, Int32Rect ink) => new("u1", text, ink, [ink], [ink], ink.Height, AnnotationAlign.Left);
    private static bool OnlyMaskChanged(byte[] before, ReconstructionResult after, IEnumerable<Int32Rect> boxes)
    {
        var allowed = new bool[after.Width * after.Height];
        foreach (var b in boxes)
            for (var y = Math.Max(0, b.Y - 2); y < Math.Min(after.Height, b.Y + b.Height + 2); y++)
                for (var x = Math.Max(0, b.X - 2); x < Math.Min(after.Width, b.X + b.Width + 2); x++) allowed[y * after.Width + x] = true;
        for (var i = 0; i < allowed.Length; i++)
        {
            var same = before[i * 4] == after.Pixels[i * 4] && before[i * 4 + 1] == after.Pixels[i * 4 + 1] && before[i * 4 + 2] == after.Pixels[i * 4 + 2] && before[i * 4 + 3] == after.Pixels[i * 4 + 3];
            if (!same && (!after.Changed[i] || !allowed[i])) return false;
            if (after.Changed[i] && !allowed[i]) return false;
        }
        return true;
    }
    private static int MaxDistance(byte[] pixels, int width, Int32Rect area, Func<int, int, (byte B, byte G, byte R)> background)
    {
        var worst = 0;
        for (var y = area.Y; y < area.Y + area.Height; y++)
            for (var x = area.X; x < area.X + area.Width; x++)
            {
                var i = y * width + x; var (b, g, r) = background(x, y);
                worst = Math.Max(worst, Math.Max(Math.Abs(pixels[i * 4] - b), Math.Max(Math.Abs(pixels[i * 4 + 1] - g), Math.Abs(pixels[i * 4 + 2] - r))));
            }
        return worst;
    }
    private static readonly Dictionary<string, string> Hola = new() { ["u1"] = "Hola mundo" };
    private static readonly HashSet<string> None = [];

    private static void Pictures(Action<bool, string> check)
    {
        // A plain background.
        (byte, byte, byte) Plain(int x, int y) => (240, 230, 220);
        var (pixels, width, height, ink) = Draw("Hello world", 20, 300, 80, Plain, Color.FromRgb(20, 30, 40), new Point(30, 20));
        var unit = Unit("Hello world", ink);
        var result = Reconstruction.Run(pixels, width, height, [unit], Hola, None, null);
        var done = result.Units[0];
        check(done.Status == UnitStatus.Replaced && result.Width == width && result.Height == height && result.Pixels.Length == pixels.Length,
            "3.6.0 M4 picture: text on a plain background is replaced, and the picture keeps its size");
        check(OnlyMaskChanged(pixels, result, unit.Words), "3.6.0 M4 picture: only glyph pixels inside the word boxes change; every other pixel is identical");
        check(MaxDistance(result.Pixels, width, Reconstruction.Inflate(ink, 2), Plain) <= 20, "3.6.0 M4 picture: the old text is painted out with the background colour");
        check(done.Text is { Kind: AnnotationKind.Text, Text: "Hola mundo", FontFamily: "Segoe UI" } a && Near(a.Color, Color.FromRgb(20, 30, 40), 16) && Math.Abs(a.Box.X - ink.X) <= 1 && Math.Abs(a.Box.Y - ink.Y) <= ink.Height
            && a.FontSize >= Annotation.MinFontSize && a.Box.Width <= ink.Width * 1.25 + 1,
            "3.6.0 M4 picture: the translation becomes editable text in the text's colour, where the text was");
        check(pixels.SequenceEqual(Draw("Hello world", 20, 300, 80, Plain, Color.FromRgb(20, 30, 40), new Point(30, 20)).Pixels), "3.6.0 M4 picture: the source pixels are never changed");

        // A smooth gradient.
        (byte, byte, byte) Gradient(int x, int y) { var v = (byte)(150 + x * 90 / 299); return (v, v, (byte)(v - 20)); }
        var g = Draw("Gradient text", 20, 300, 80, Gradient, Colors.Black, new Point(30, 20));
        var gu = Unit("Gradient text", g.Ink);
        var gr = Reconstruction.Run(g.Pixels, g.Width, g.Height, [gu], Hola, None, null);
        check(gr.Units[0].Status == UnitStatus.Replaced && OnlyMaskChanged(g.Pixels, gr, gu.Words) && MaxDistance(gr.Pixels, g.Width, g.Ink, Gradient) <= 24,
            "3.6.0 M4 picture: text on a smooth gradient is replaced with the gradient continued");

        // A busy background (noise): left as it was.
        var random = new Random(7);
        var noise = new (byte, byte, byte)[300 * 80];
        for (var i = 0; i < noise.Length; i++) noise[i] = ((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
        var n = Draw("Busy text", 20, 300, 80, (x, y) => noise[y * 300 + x], Colors.Black, new Point(30, 20));
        var nr = Reconstruction.Run(n.Pixels, n.Width, n.Height, [Unit("Busy text", n.Ink)], Hola, None, null);
        check(nr.Units[0] is { Status: UnitStatus.ComplexBackground, Text: null } && nr.Pixels.SequenceEqual(n.Pixels) && !nr.Changed.Any(c => c),
            "3.6.0 M4 picture: text on a busy background keeps its original pixels");

        // A border touching the text (a box drawn round the word box): never painted over.
        var framed = (byte[])pixels.Clone();
        var edge = Reconstruction.Inflate(ink, 2);
        for (var x = edge.X; x < edge.X + edge.Width; x++) foreach (var y in new[] { edge.Y, edge.Y + edge.Height - 1 }) Paint(framed, width, x, y);
        for (var y = edge.Y; y < edge.Y + edge.Height; y++) foreach (var x in new[] { edge.X, edge.X + edge.Width - 1 }) Paint(framed, width, x, y);
        var fr = Reconstruction.Run(framed, width, height, [unit], Hola, None, null);
        check(fr.Units[0].Status == UnitStatus.ComplexBackground && fr.Pixels.SequenceEqual(framed), "3.6.0 M4 picture: text whose marks run into a border or graphic is left alone");

        // Redaction coverage next to the text: never repainted, nor the text beside it.
        var protect = new bool[width * height];
        for (var y = ink.Y; y < ink.Y + ink.Height; y++) for (var x = ink.X + ink.Width + 3; x < Math.Min(width, ink.X + ink.Width + 20); x++) protect[y * width + x] = true;
        var pr = Reconstruction.Run(pixels, width, height, [unit], Hola, None, protect);
        check(pr.Units[0] is { Status: UnitStatus.Protected, Text: null } && pr.Pixels.SequenceEqual(pixels), "3.6.0 M4 picture: text at a redaction keeps its pixels and gets no text item");

        // Not translated, left out, and too long to fit: original pixels, no text item.
        var missing = Reconstruction.Run(pixels, width, height, [unit], new Dictionary<string, string>(), None, null);
        var excluded = Reconstruction.Run(pixels, width, height, [unit], Hola, new HashSet<string> { "u1" }, null);
        var longer = Reconstruction.Run(pixels, width, height, [unit], new Dictionary<string, string> { ["u1"] = string.Join(' ', Enumerable.Repeat("Extraordinariamente", 12)) }, None, null);
        check(missing.Units[0].Status == UnitStatus.NotTranslated && missing.Pixels.SequenceEqual(pixels), "3.6.0 M4 picture: a piece that failed to translate keeps its pixels");
        check(excluded.Units[0].Status == UnitStatus.Excluded && excluded.Pixels.SequenceEqual(pixels), "3.6.0 M4 picture: a piece left out at review keeps its pixels");
        check(longer.Units[0] is { Status: UnitStatus.DoesNotFit, Text: null } && longer.Pixels.SequenceEqual(pixels) && longer.Width == width && longer.Height == height,
            "3.6.0 M4 picture: a translation that doesn't fit leaves the text as it was (no automatic layout expansion)");
        var copy = CaptureController.PlainText(longer);
        check(CaptureController.PlainText(missing) == "[Not translated] Hello world" && copy.StartsWith("Extraordinariamente"), "3.6.0 M4 picture: the copied text marks pieces left untranslated");

        // Candidate 6 (owner): Translate Text is laid out as Copy Text: a line keeps its pieces and separators ("|") on one
        // line, a piece over two lines is written once, and a blank line comes only between blocks.
        static RecognizedWord W(string t, int x, int y, int w) => new(t, new Int32Rect(x, y, w, 20), 90f);
        static TextUnit U(string id, string text, params RecognizedWord[] words) =>
            new(id, text, words[0].Bounds, [words[0].Bounds], [.. words.Select(w => w.Bounds)], 20, AnnotationAlign.Left);
        RecognizedWord[] first = [W("203", 0, 0, 40), W("Kópavogi", 50, 0, 100), W("|", 160, 0, 10), W("8", 180, 0, 10), W("klst", 200, 0, 50), W("síðan", 260, 0, 60)];
        RecognizedWord[] second = [W("Til", 0, 30, 40), W("sölu", 50, 30, 50)], third = [W("bíll", 0, 60, 60)], fourth = [W("Verð", 0, 200, 80)];
        var laid = new RecognitionResult(400, 240, new Point(0, 0), "isl", "", 90f,
            [new RecognizedBlock(1, 0, new Int32Rect(0, 0, 400, 80), [new RecognizedLine(1, "203 Kópavogi | 8 klst síðan", new Int32Rect(0, 0, 320, 20), first),
                new RecognizedLine(2, "Til sölu", new Int32Rect(0, 30, 100, 20), second), new RecognizedLine(3, "bíll", new Int32Rect(0, 60, 60, 20), third)]),
             new RecognizedBlock(2, 1, new Int32Rect(0, 200, 80, 20), [new RecognizedLine(4, "Verð", new Int32Rect(0, 200, 80, 20), fourth)])],
            [], TimeSpan.Zero, TimeSpan.Zero);
        TextUnit[] laidUnits = [U("a", "203 Kópavogi", first[0], first[1]), U("b", "8 klst síðan", first[3], first[4], first[5]), U("c", "Til sölu bíll", second[0], second[1], third[0]), U("d", "Verð", fourth[0])];
        var laidTranslations = new Dictionary<string, string> { ["a"] = "203 Kopavogur", ["b"] = "8 hours ago", ["c"] = "Car for sale" };
        var laidText = CaptureController.TranslatedText(laid, laidUnits, laidTranslations, new HashSet<string>(), new HashSet<string>());
        var laidLeftOut = CaptureController.TranslatedText(laid, laidUnits, laidTranslations, new HashSet<string> { "b" }, new HashSet<string> { "a" });
        check(laidText == "203 Kopavogur | 8 hours ago\nCar for sale\n\n[Not translated] Verð" && laidLeftOut == "203 Kópavogi |\nCar for sale\n\n[Not translated] Verð",
            $"3.6.0 c6 text: Translate Text keeps Copy Text's lines, separators and blank lines between blocks ({laidText.Replace("\n", "⏎")} / {laidLeftOut.Replace("\n", "⏎")})");

        // A slightly longer translation fits: it runs on into the empty space beside it (candidate 3) or is made smaller
        // (within 70 %), and stays inside the picture.
        var shrink = Reconstruction.Run(pixels, width, height, [unit], new Dictionary<string, string> { ["u1"] = "Hallo Welt, schön" }, None, null);
        check(shrink.Units[0] is { Status: UnitStatus.Replaced, Text: { } s } && s.FontSize <= 20 * 1.05 && s.FontSize >= Math.Max(8, 20 * 0.7 * 0.95) /* drawn at 20 px; 3.6.0 quality F measures that size */
            && s.Box.X >= 0 && s.Box.X + s.Box.Width <= width,
            "3.6.0 M4 picture: a longer translation runs on into the space beside it or is made smaller (within 70 %) to fit");
    }
    private static bool Near(string? hex, Color want, int tolerance)
    {
        if (hex is not { Length: 7 } || hex[0] != '#') return false;
        var c = (Color)ColorConverter.ConvertFromString(hex);
        return Math.Abs(c.R - want.R) <= tolerance && Math.Abs(c.G - want.G) <= tolerance && Math.Abs(c.B - want.B) <= tolerance;
    }
    private static void Paint(byte[] pixels, int width, int x, int y) { var i = (y * width + x) * 4; pixels[i] = 0; pixels[i + 1] = 0; pixels[i + 2] = 0; pixels[i + 3] = 255; }

    // ---- The editor and capture bar --------------------------------------------------------------------------------
    internal sealed class StandIn(bool online, bool fail = false) : ITranslationProvider
    {
        public int Calls;
        public string Id => online ? ProviderIds.LibreTranslate : ProviderIds.Offline;
        public string Name => online ? "Stand-In Online Service" : "Stand-In Offline";
        public bool UsesNetwork => online;
        public Uri? Endpoint => online ? new Uri("https://translate.example.invalid/translate") : null;
        public Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(new TranslationResult([.. request.Blocks.Select(b => fail
                ? new TranslatedBlock(b.Id, b.Text, null, BlockStatus.Failed, "The stand-in failed.")
                : new TranslatedBlock(b.Id, b.Text, "FR " + b.Text, BlockStatus.Translated))], null, Id));
        }
        public void Dispose() { }
    }

    private static void Ui(string output, Action<bool, string> check)
    {
        var savedPath = AppSettings.Path;
        AppSettings.Path = Path.Combine(output, "translate-settings.json"); if (File.Exists(AppSettings.Path)) File.Delete(AppSettings.Path);
        var temp = Path.Combine(output, "translate-temp"); if (Directory.Exists(temp)) Directory.Delete(temp, true); Directory.CreateDirectory(temp);
        var previousClipboard = ClipboardRetry.Text();
        var controller = new CaptureController(new ManagedPolicy(), false, temp);
        controller.EditorFactory = () => new MainWindow(controller.Policy) { WindowState = WindowState.Normal, Width = 1240, Height = 800, Left = -20000, Top = 0, ShowInTaskbar = false, ConfirmKeepQuestion = (_, _, _) => true };
        controller.Ask = (_, _, _) => true;
        var errors = new List<string>(); controller.ErrorShown = (_, text) => errors.Add(text);
        var service = new StandIn(false);
        controller.TranslationProviderOverride = () => service;
        TranslationReview? reviewed = null;
        try
        {
            controller.Start();
            controller.Settings.OcrAction = OcrAction.CopyText; // 3.6.0 release: Translate Text is the default now; these checks start from Copy Text.
            controller.Settings.TranslationReviewBeforeSend = true; // Candidate 5: off by default; these checks look at the review.
            var bar = controller.Bar!; bar.Left = -20000; bar.UpdateLayout();
            var ocrButton = (Button)bar.FindName("OcrButton");
            check(ocrButton.IsVisible && (string)ocrButton.Content == "OCR" && (string)ocrButton.ToolTip == "OCR: Capture Text from a Selection" && bar.FindName("TranslateButton") == null,
                "3.6.0 c5 bar: one OCR button (Grab and Translate is one of its choices), with its name and tooltip");

            // Cancelling the capture screen: nothing read, no tab, nothing sent.
            Clipboard.SetText("before translate");
            CaptureOverlay? seen = null;
            controller.AnswerOcrOverlay = o => { seen = o; return false; };
            Wait(controller.CaptureOcrAsync);
            check(seen is { OffersTranslation: true, Action: OcrAction.CopyText }, "3.6.0 c5 bar: the capture screen offers the three choices, starting from Copy Text");
            controller.Settings.OcrAction = OcrAction.TranslateText; seen = null;
            Wait(controller.CaptureOcrAsync);
            check(seen is { Action: OcrAction.TranslateText }, "3.6.0 c5 bar: the capture screen starts from the last choice (Enter repeats it)");
            Wait(controller.CaptureTranslateAsync);
            check(seen is { Action: OcrAction.TranslatePicture }, "3.6.0 c5 bar: Translate Picture can be chosen to start with");
            check(controller.Tabs.Count == 0 && service.Calls == 0 && errors.Count == 0 && ClipboardRetry.Text() == "before translate", "3.6.0 M4 bar: cancelling Translate changes nothing");

            controller.SetOutput(CaptureOutput.Editor);
            var sample = OcrSelfTest.Sample();
            Wait(() => controller.DeliverAsync(sample));
            Clipboard.SetText("before translate");
            var editor = controller.Editor!;
            T E<T>(string name) => (T)editor.FindName(name);
            var preview = E<PreviewSurface>("Preview"); var tool = E<Button>("OcrTool"); var popup = E<Border>("OcrPopup");
            var tools = ((Panel)tool.Parent).Children.OfType<Button>().ToList();
            check(tool.IsEnabled && tool.IsVisible && editor.FindName("TranslateTool") == null && tools.IndexOf(tool) + 1 == tools.IndexOf(E<Button>("CompareButton")) && tools.IndexOf(tool) == 0 && editor.OnRightSide("OcrTool"),
                "3.6.0 release editor: one OCR tool, first on the right-hand side, just before Compare; Translate is one of its choices");
            controller.Settings.OcrAction = OcrAction.TranslatePicture; // The last choice: the tool starts from it.
            controller.Settings.OcrLanguage = "eng"; controller.Settings.TranslationSource = "en"; controller.Settings.TranslationTarget = "fr"; controller.Settings.TranslationProvider = ProviderIds.Offline; // the stand-in is offline
            tool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            check(preview.Tool == "Ocr" && editor.TranslateMode && popup.Visibility != Visibility.Visible, "3.6.0 M4 editor: Translate starts with no selection");
            var whole = new MediaRect(0, 0, sample.PixelWidth, sample.PixelHeight);
            void Choose() => Wait(() => { preview.ChooseOcrArea(whole); return Task.CompletedTask; });
            Choose(); Until(() => editor.OcrSnapshotPixels != null); Pump();
            check(E<FrameworkElement>("OcrActionPanel").IsVisible && E<System.Windows.Controls.Primitives.ToggleButton>("TranslatePictureChoice").IsChecked == true
                && E<System.Windows.Controls.Primitives.ToggleButton>("CopyTextChoice").IsChecked == false && editor.OcrAction == OcrAction.TranslatePicture,
                "3.6.0 c5 editor: the popup offers Copy Text, Translate Text and Translate Picture, starting from the last choice");
            check(popup.Visibility == Visibility.Visible && (string)E<Button>("ConfirmOcrButton").Content == "Confirm Translation" && (string)E<Button>("CancelOcrButton").Content == "Cancel Translation"
                && E<FrameworkElement>("TranslateTargetPanel").IsVisible && editor.TranslateTarget == "fr" && ((string)E<TextBlock>("TranslateProviderText").Text).Contains("nothing is sent"),
                "3.6.0 M4 editor: the popup offers Confirm Translation, Cancel Translation, the target language and the service");
            check(editor.OcrSnapshotProtected == null, "3.6.0 M4 editor: with no redactions nothing is marked protected");

            // Cancel Translation: nothing read, sent or opened.
            var tabs = controller.Tabs.Count;
            editor.CancelOcrDraft(); Pump();
            check(preview.Tool != "Ocr" && !editor.TranslateMode && controller.Tabs.Count == tabs && service.Calls == 0 && ClipboardRetry.Text() == "before translate"
                && editor.Status.Text.StartsWith("Translation cancelled", StringComparison.Ordinal), "3.6.0 M4 editor: Cancel Translation stops; nothing is read, sent or opened");

            // Cancelling at review: OCR ran, nothing sent, no tab.
            controller.AnswerTranslationReview = r => { reviewed = r; return false; };
            tool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Choose(); Until(() => editor.OcrSnapshotPixels != null); Pump();
            var confirmed = true;
            Wait(async () => confirmed = await editor.ConfirmOcrAsync());
            check(!confirmed && reviewed is { Sends: false, Source: "en", Target: "fr" } && reviewed.Items.Any(i => i.Text.Contains("Settings")) && service.Calls == 0 && controller.Tabs.Count == tabs,
                "3.6.0 M4 editor: the review shows the exact text; cancelling it sends nothing and opens no tab");

            // Confirm: a new tab with the repainted picture and editable translations; the source is unchanged.
            controller.AnswerTranslationReview = r => { reviewed = r; r.Items[0].Include = false; return true; };
            tool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Choose(); Until(() => editor.OcrSnapshotPixels != null); Pump();
            var before = new byte[sample.PixelWidth * sample.PixelHeight * 4]; preview.Image!.CopyPixels(before, sample.PixelWidth * 4, 0);
            Wait(async () => confirmed = await editor.ConfirmOcrAsync());
            var rebuilt = controller.LastReconstruction;
            Console.WriteLine("3.6.0 M4 translate: " + string.Join(" | ", rebuilt?.Units.Select(u => $"{u.Unit.Text} -> {u.Status}") ?? []));
            check(confirmed && service.Calls == 1 && controller.Tabs.Count == tabs + 1 && controller.Editor != editor && rebuilt != null, "3.6.0 M4 editor: Confirm Translation opens the result in a new tab");
            var shown = controller.Editor!; var result = (PreviewSurface)shown.FindName("Preview");
            check(rebuilt!.Replaced > 0 && result.Project.Annotations.Count == rebuilt.Replaced && result.Project.Annotations.All(a => a.Kind == AnnotationKind.Text && a.Text!.StartsWith("FR ", StringComparison.Ordinal)),
                "3.6.0 M4 editor: each replaced piece is an editable text item holding its translation");
            check(rebuilt.Units[0].Status == UnitStatus.Excluded && result.TranslationWarnings.Count == rebuilt.Units.Count(u => u.Status is not (UnitStatus.Replaced or UnitStatus.Excluded or UnitStatus.Kept)),
                "3.6.0 M4 editor: a piece left out stays as it was; pieces left alone are outlined (on screen only)");
            check(result.Image!.PixelWidth == sample.PixelWidth && result.Image.PixelHeight == sample.PixelHeight, "3.6.0 M4 editor: the result is the selection's size (no automatic layout expansion)");
            var after = new byte[before.Length]; preview.Image!.CopyPixels(after, sample.PixelWidth * 4, 0);
            check(after.SequenceEqual(before) && preview.Project.Annotations.Count == 0 && preview.Project.Regions.Count == 0, "3.6.0 M4 editor: the picture translated from is not changed");
            check(ClipboardRetry.Text() == controller.LastTranslationText!.ReplaceLineEndings("\r\n") && !controller.LastTranslationText.Contains(reviewed!.Items[0].Original + "\n"),
                "3.6.0 M4 editor: the translation is copied as plain text");
            check(((MenuItem)shown.FindName("FlattenTranslationMenuItem")).Visibility == Visibility.Visible && ((MenuItem)E<MenuItem>("FlattenTranslationMenuItem")).Visibility != Visibility.Visible,
                "3.6.0 M4 editor: Flatten Translation is offered in the result tab only");
            Wait(async () => confirmed = await shown.FlattenImageAsync());
            check(confirmed && result.Project.Annotations.Count == 0, "3.6.0 M4 editor: Flatten Translation makes the translated text part of the picture");

            // Candidate 5: Compare. The result tab keeps the untouched original (in TRT's temporary folder) and shows it on the
            // left, with the same zoom and pan; the tab translated from offers no Compare.
            var keptOriginal = result.Project.TranslationOriginal;
            var compareButton = (Button)shown.FindName("CompareButton"); var compareItem = (MenuItem)shown.FindName("CompareMenuItem");
            var pane = (CompareSurface)shown.FindName("ComparePane"); var compareColumn = (ColumnDefinition)shown.FindName("CompareColumn");
            check(keptOriginal is { IsVideo: false } && keptOriginal.Width == sample.PixelWidth && keptOriginal.Height == sample.PixelHeight && controller.Store.Owns(keptOriginal.Path)
                && File.Exists(keptOriginal.Path) && keptOriginal.Sha256.Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(keptOriginal.Path))), StringComparison.OrdinalIgnoreCase),
                "3.6.0 c5 compare: the translation tab keeps the original it was made from (checked by size and SHA-256)");
            check(shown.CompareAvailable && compareButton.Visibility == Visibility.Visible && compareItem.Visibility == Visibility.Visible
                && !editor.CompareAvailable && E<Button>("CompareButton").Visibility != Visibility.Visible && E<MenuItem>("CompareMenuItem").Visibility != Visibility.Visible,
                "3.6.0 c5 compare: the Compare button and View menu item show on the translation tab only");
            check(!shown.CompareShown && pane.Visibility != Visibility.Visible && compareColumn.Width.Value == 0, "3.6.0 c5 compare: Compare starts off (the translation alone)");
            shown.SetCompare(true); shown.UpdateLayout(); Pump();
            check(shown.CompareShown && pane.Visibility == Visibility.Visible && compareColumn.Width.IsStar && pane.Original != null && compareItem.IsChecked
                && pane.Original.PixelWidth == sample.PixelWidth && pane.Placement is { } placed && placed == result.ScreenRect(new MediaRect(0, 0, result.Project.Media!.Width, result.Project.Media.Height)),
                $"3.6.0 c5 compare: on, the original is shown at the left, placed exactly as the translation is ({pane.Placement})");
            var wasPlaced = pane.Placement!.Value;
            result.PanBy(new Vector(10, 5)); Pump();
            check(pane.Placement is { } panned && Math.Abs(panned.X - wasPlaced.X - 10) < 0.01 && Math.Abs(panned.Y - wasPlaced.Y - 5) < 0.01 && panned.Width == wasPlaced.Width,
                "3.6.0 c5 compare: panning moves both sides together");
            result.Fit(); Pump();
            var zoomed = 0; var rect = result.ScreenRect(new MediaRect(0, 0, result.Project.Media!.Width, result.Project.Media.Height));
            var fitted = rect;
            result.Wheel(-120, System.Windows.Input.ModifierKeys.None, new Point(result.ActualWidth / 2, result.ActualHeight / 2));
            result.Wheel(-120, System.Windows.Input.ModifierKeys.Shift, new Point(result.ActualWidth / 2, result.ActualHeight / 2));
            check(result.ScreenRect(new MediaRect(0, 0, result.Project.Media.Width, result.Project.Media.Height)) == fitted, "3.6.0 c5 wheel: a picture that fits is not scrolled by the wheel or Shift+wheel");
            while (zoomed < 40 && (rect.Width < result.ActualWidth + 400 || rect.Height < result.ActualHeight + 400))
            {
                result.Wheel(120, System.Windows.Input.ModifierKeys.Control, new Point(result.ActualWidth / 2, result.ActualHeight / 2)); zoomed++;
                rect = result.ScreenRect(new MediaRect(0, 0, result.Project.Media.Width, result.Project.Media.Height));
            }
            check(rect.Width > fitted.Width * 1.5 && rect.Width / fitted.Width > rect.Height / fitted.Height - 0.01, $"3.6.0 c5 wheel: Ctrl+wheel zooms ({zoomed} notches, {rect.Width:0} wide)");
            result.Wheel(-120, System.Windows.Input.ModifierKeys.None, new Point(10, 10));
            var down = result.ScreenRect(new MediaRect(0, 0, result.Project.Media.Width, result.Project.Media.Height));
            result.Wheel(-120, System.Windows.Input.ModifierKeys.Shift, new Point(10, 10));
            var side = result.ScreenRect(new MediaRect(0, 0, result.Project.Media.Width, result.Project.Media.Height));
            check(Math.Abs(down.Y - (rect.Y - 120)) < 0.01 && down.X == rect.X && down.Width == rect.Width && Math.Abs(side.X - (down.X - 120)) < 0.01 && side.Y == down.Y && side.Width == rect.Width,
                $"3.6.0 c5 wheel: the wheel scrolls down and Shift+wheel scrolls sideways, without zooming ({rect} → {down} → {side})");
            check(pane.Placement == side, "3.6.0 c5 compare: the original follows the wheel's zoom and scrolling");

            // Save Project keeps a checked copy of the original beside the project, and the project opens with Compare again.
            var compareProject = Path.Combine(temp, "compare" + SaveNaming.ProjectExtension);
            Wait(async () => confirmed = await shown.SaveProjectAsync(compareProject));
            var besideOriginal = Path.Combine(temp, "compare_ORIGINAL.png");
            var savedCompare = File.Exists(compareProject) ? ProjectStore.Deserialize(File.ReadAllText(compareProject)) : null;
            check(confirmed && File.Exists(besideOriginal) && savedCompare?.TranslationOriginal is { } savedOriginal && ProjectStore.SamePath(savedOriginal.Path, besideOriginal)
                && savedOriginal.Sha256 == keptOriginal!.Sha256 && result.Project.TranslationOriginal == keptOriginal,
                "3.6.0 c5 compare: Save Project copies the original beside the project (_ORIGINAL) and points the project at the copy");
            // Candidate 6 (owner): each click goes on: side by side, the original above the translation, then the translation alone.
            var compareRow = (RowDefinition)shown.FindName("CompareRow");
            void ClickCompare() { compareButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); shown.UpdateLayout(); Pump(); }
            ClickCompare();
            var full = result.ScreenRect(new MediaRect(0, 0, result.Project.Media!.Width, result.Project.Media.Height));
            check(shown.CompareView == CompareMode.Stacked && shown.CompareShown && pane.Visibility == Visibility.Visible && compareRow.Height.IsStar && compareColumn.Width.Value == 0
                && Grid.GetRow(pane) == 0 && Grid.GetColumn(pane) == 1 && pane.ActualWidth > 0 && Math.Abs(pane.ActualWidth - result.ActualWidth) < 1
                && pane.TranslatePoint(new Point(0, 0), shown).Y + pane.ActualHeight <= result.TranslatePoint(new Point(0, 0), shown).Y + 0.5 && pane.Placement == full,
                $"3.6.0 c6 compare: a second click shows the original above the translation, as wide and placed the same ({pane.Placement} / {full})");
            ClickCompare();
            check(shown.CompareView == CompareMode.Off && !shown.CompareShown && pane.Visibility != Visibility.Visible && compareRow.Height.Value == 0 && compareColumn.Width.Value == 0,
                "3.6.0 c6 compare: a third click shows the translation alone");
            ClickCompare();
            check(shown.CompareView == CompareMode.SideBySide && compareColumn.Width.IsStar && compareRow.Height.Value == 0 && Grid.GetRow(pane) == 1 && Grid.GetColumn(pane) == 0,
                "3.6.0 c6 compare: a fourth click starts again with side by side");
            shown.SetCompare(false); Pump();
            check(!shown.CompareShown && pane.Visibility != Visibility.Visible && compareColumn.Width.Value == 0 && !compareItem.IsChecked, "3.6.0 c5 compare: off shows the translation alone");
            Wait(async () => confirmed = await shown.OpenProjectAsync(compareProject)); Pump();
            var reopened = shown;
            reopened.SetCompare(true); Pump();
            check(confirmed && reopened.CompareAvailable && reopened.CompareShown, "3.6.0 c5 compare: the saved project opens with its original, so Compare works again");
            reopened.SetCompare(false);
            var tampered = ProjectStore.Deserialize(File.ReadAllText(compareProject));
            tampered.TranslationOriginal = tampered.TranslationOriginal! with { Sha256 = new string('0', 64) };
            var bad = false; try { ProjectStore.Validate(tampered); } catch (InvalidDataException) { bad = true; }
            var invalid = false; try { tampered.TranslationOriginal = tampered.TranslationOriginal with { Width = 0 }; ProjectStore.Validate(tampered); } catch (InvalidDataException) { invalid = true; }
            check(!bad && invalid, "3.6.0 c5 compare: a project's original reference is validated (a wrong hash only turns Compare off)");

            // Candidate 5: Translate Text reads and reviews the same way, and opens the translation as text in a new tab.
            controller.AnswerTranslationReview = r => { reviewed = r; return true; };
            tool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Choose(); Until(() => editor.OcrSnapshotPixels != null); Pump();
            E<System.Windows.Controls.Primitives.ToggleButton>("TranslateTextChoice").IsChecked = true; Pump();
            check(editor.OcrAction == OcrAction.TranslateText && E<FrameworkElement>("TranslateTargetPanel").Visibility == Visibility.Visible && (string)E<Button>("ConfirmOcrButton").Content == "Confirm Translation",
                "3.6.0 c5 editor: choosing Translate Text keeps the language to translate to");
            var textTabs = controller.Tabs.Count; var calls = service.Calls;
            Wait(async () => confirmed = await editor.ConfirmOcrAsync());
            var textTab = controller.Editor!; var textPreview = (PreviewSurface)textTab.FindName("Preview");
            check(confirmed && controller.Tabs.Count == textTabs + 1 && service.Calls == calls + 1 && controller.LastReconstruction == null
                && textPreview.Project.Annotations.Count > 0 && textPreview.Project.Annotations.All(a => a.Kind == AnnotationKind.Text)
                && controller.LastTranslationText!.Contains("FR ", StringComparison.Ordinal) && ClipboardRetry.Text() == controller.LastTranslationText.ReplaceLineEndings("\r\n"),
                "3.6.0 c5 editor: Translate Text opens the translation as editable text in a new tab and copies it; the picture is not rebuilt");
            check(controller.Settings.OcrAction == OcrAction.TranslateText, "3.6.0 c5 editor: the choice is remembered");
            // Candidate 6 (owner): a screenshot taken while an OCR or translation tab is open opens in a tab of its own.
            var textMedia = textPreview.Project.Media!.Path; var beforeShot = controller.Tabs.Count;
            Wait(() => controller.DeliverAsync(OcrSelfTest.Sample())); Pump();
            check(controller.Tabs.Count == beforeShot + 1 && textPreview.Project.Media!.Path == textMedia && controller.Editor != textTab,
                "3.6.0 c6 capture: a screenshot taken while a Translate Text tab is open opens in a new tab, not onto the text tab");
            controller.Settings.OcrAction = OcrAction.TranslatePicture;

            // A redaction in the selection (blurred, so its pixels don't show it): its coverage is frozen with the
            // selection and the text under or beside it is never repainted.
            var beside = rebuilt.Units.Last(u => u.Status == UnitStatus.Replaced).Unit.Bounds;
            var guard = new MediaRect(beside.X + beside.Width + 4, beside.Y, Math.Min(24, sample.PixelWidth - beside.X - beside.Width - 4), beside.Height);
            var box = new Region { Shape = RegionShape.Rectangle, Effect = RedactionEffect.Blur, Start = 0, End = 0 }; box.PutManual(0, guard);
            preview.Project.Regions.Add(box);
            controller.AnswerTranslationReview = r => true;
            tool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Choose(); Until(() => editor.OcrSnapshotPixels != null); Pump();
            var covered = editor.OcrSnapshotProtected;
            int At(double x, double y) => (int)y * sample.PixelWidth + (int)x;
            check(covered != null && covered[At(guard.X + 2, guard.Y + 2)] && !covered[At(2, sample.PixelHeight - 2)], "3.6.0 M4 editor: the redactions' coverage is frozen with the selection, whatever their effect");
            Wait(async () => confirmed = await editor.ConfirmOcrAsync());
            var guarded = controller.LastReconstruction;
            var near = guarded?.Units.FirstOrDefault(u => u.Unit.Bounds.Y == beside.Y && u.Unit.Bounds.X == beside.X);
            check(confirmed && near is { Status: UnitStatus.Protected, Text: null } && guarded!.Units.Any(u => u.Status == UnitStatus.Replaced)
                && Enumerable.Range(0, guarded.Changed.Length).All(i => !guarded.Changed[i] || !covered![i]),
                "3.6.0 M4 editor: text at a redaction is never repainted; text away from it still is");
            preview.Project.Regions.Remove(box);

            // A service that fails every piece: said so, no tab, no clipboard change.
            service = new StandIn(false, fail: true); tabs = controller.Tabs.Count; errors.Clear(); Clipboard.SetText("kept");
            Wait(async () => confirmed = await controller.TranslateTextAsync(editor, sample, null, "eng", "fr"));
            check(!confirmed && controller.Tabs.Count == tabs && errors.Count == 1 && errors[0].StartsWith("Nothing was translated", StringComparison.Ordinal) && ClipboardRetry.Text() == "kept",
                "3.6.0 M4 editor: when nothing is translated it says so; no tab and no clipboard change");

            // An online service: refused while the network is off (before anything is read); once allowed, the review
            // names it and its address, and cancelling there sends nothing.
            var online = new StandIn(true); service = online; errors.Clear();
            controller.Settings.TranslationNetworkEnabled = false;
            Wait(async () => confirmed = await controller.TranslateTextAsync(editor, sample, null, "eng", "fr"));
            check(!confirmed && errors.SequenceEqual([TranslationAuthorization.NetworkOff]) && online.Calls == 0 && controller.Tabs.Count == tabs, "3.6.0 M4 online: refused, and says why, while online translation is off");
            controller.Settings.TranslationNetworkEnabled = true; reviewed = null;
            controller.AnswerTranslationReview = r => { reviewed = r; return false; };
            Wait(async () => confirmed = await controller.TranslateTextAsync(editor, sample, null, "eng", "fr"));
            check(!confirmed && reviewed is { Sends: true, Provider: "Stand-In Online Service", Where: "https://translate.example.invalid/translate" } && online.Calls == 0 && controller.Tabs.Count == tabs,
                "3.6.0 M4 online: the review shows the service and its address; cancel sends nothing");
            controller.Settings.TranslationNetworkEnabled = false;

            // Policy: DisableTranslation removes Translate everywhere and refuses every way in; OCR stays.
            using (var strict = new CaptureController(new ManagedPolicy(DisableTranslation: true), false, temp))
            {
                var said = new List<string>(); strict.ErrorShown = (_, text) => said.Add(text);
                strict.EditorFactory = () => new MainWindow(strict.Policy) { WindowState = WindowState.Normal, Width = 1240, Height = 800, Left = -20000, Top = 0, ShowInTaskbar = false, ConfirmKeepQuestion = (_, _, _) => true };
                strict.Start(); strict.Bar!.Left = -20000; strict.Bar.UpdateLayout();
                CaptureOverlay? offered = null; strict.AnswerOcrOverlay = o => { offered = o; return false; }; strict.Settings.OcrAction = OcrAction.TranslatePicture;
                Wait(strict.CaptureOcrAsync);
                check(((Button)strict.Bar.FindName("OcrButton")).IsVisible && offered is { OffersTranslation: false, Action: OcrAction.CopyText } && said.Count == 0,
                    "3.6.0 c5 policy: DisableTranslation keeps OCR but offers only Copy Text, whatever was chosen last");
                Wait(strict.CaptureTranslateAsync);
                check(said.SequenceEqual([TranslationAuthorization.Blocked]) && strict.Tabs.Count == 0, "3.6.0 M4 policy: Translate from the capture bar is refused, and says why");
                Wait(() => strict.DeliverAsync(sample));
                var locked = strict.Editor!;
                check(((FrameworkElement)locked.FindName("OcrActionPanel")).Visibility == Visibility.Collapsed && ((Button)locked.FindName("OcrTool")).IsEnabled,
                    "3.6.0 M4 policy: DisableTranslation removes Translate from the editor");
                said.Clear();
                Wait(async () => confirmed = await strict.TranslateTextAsync(locked, sample, null, "eng", "fr"));
                check(!confirmed && strict.Tabs.Count == 1 && said.SequenceEqual([TranslationAuthorization.Blocked]), "3.6.0 M4 policy: every way into Translate is refused");
                locked.Close(); Pump(); strict.Store.WipeAll();
            }
        }
        finally
        {
            AppSettings.Path = savedPath;
            foreach (var open in controller.Tabs.ToList()) open.ConfirmKeepQuestion = (_, _, _) => true;
            foreach (var open in controller.Tabs.ToList()) open.Close();
            Pump();
            controller.Store.WipeAll(); controller.Dispose();
            try { if (previousClipboard != null) Clipboard.SetText(previousClipboard); else Clipboard.Clear(); } catch (System.Runtime.InteropServices.COMException) { }
        }
    }
}
