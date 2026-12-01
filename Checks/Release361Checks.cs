// 3.6.1 checks. DEF-14 (P0): numbers, dates, times, prices, IDs, codes, web and email addresses come back from every
// translation exactly as they were read, or the piece is left as it was and outlined with the reason. Driven by
// adversarial mock answers (a changed letter in an ID, a dropped or invented number, reordering, reformatting, a changed
// address) through the shared rule, every online provider (against a fake server) and an in-process provider, and
// reconstruction. Nothing here is taken from a fixture picture.
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TinyRedaction.Core;
using TinyRedaction.Desktop;
using TinyRedaction.Desktop.Ocr;
using TinyRedaction.Desktop.Translation;

internal static class Release361Checks
{
    public static void Run(string output, Action<bool, string> check)
    {
        try
        {
            Values(check);
            Rules(check);
            RunAsync(() => Providers(check));
            Rebuild(check);
            Graphics(check);
            Detection(check);
        }
        finally { TranslationService.TestHandler = null; TranslationService.TestDelay = null; }
    }

    private static void RunAsync(Func<Task> operation)
    {
        Task? task = null; var frame = new DispatcherFrame(); var deadline = DateTime.UtcNow.AddMinutes(2);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) => { if (task!.IsCompleted || DateTime.UtcNow > deadline) frame.Continue = false; };
        Dispatcher.CurrentDispatcher.BeginInvoke(() => { task = operation(); timer.Start(); });
        Dispatcher.PushFrame(frame); timer.Stop();
        if (task?.IsCompleted != true) throw new TimeoutException("3.6.1 check timed out.");
        task.GetAwaiter().GetResult();
    }

    private static void Values(Action<bool, string> check)
    {
        static string Show(string? s) => s ?? "(left as it was)";
        void Case(string original, string translated, string? expected, string name)
        {
            var got = Invariants.Keep(original, translated);
            check(got == expected, $"3.6.1 DEF-14: {name} (got {Show(got)})");
        }
        Case("Invoice INV-2024-0871", "Rechnung INF-2024-0871", "Rechnung INV-2024-0871", "an ID with one letter changed is put back exactly");
        Case("Total 3 items, 12.50 EUR", "Gesamt Artikel, 12.50 EUR", null, "a dropped number leaves the piece as it was");
        Case("Hello world", "Hallo Welt 2", null, "a number the original didn't have leaves the piece as it was");
        Case("Date 12.03.2024 Time 10:30", "Zeit 10:30 Datum 12.03.2024", "Zeit 10:30 Datum 12.03.2024", "values in another order are accepted as they came back");
        Case("Price 1.234,56 €", "Preis 1,234.56 €", "Preis 1.234,56 €", "a reformatted amount (same digits) is put back as written");
        Case("Due 12.03.2024", "Fällig 03/12/2024", null, "a date with its day and month swapped leaves the piece as it was");
        Case("Order 4711", "Bestellung 4712", null, "a changed digit leaves the piece as it was");
        Case("3 apples", "three apples", null, "a number written out as a word leaves the piece as it was");
        Case("See https://example.org/a-1 now", "Siehe https://beispiel.org/a-1 jetzt", null, "a changed web address leaves the piece as it was");
        Case("See https://example.org/a-1 now", "Siehe https://example.org/a-1 jetzt", "Siehe https://example.org/a-1 jetzt", "an unchanged web address is accepted");
        Case("Mail anna.k@firma.de", "Mail anna.k@company.de", null, "a changed email address leaves the piece as it was");
        Case("Write to anna.k@firma.de", "Schreiben Sie an anna.k@firma.de", "Schreiben Sie an anna.k@firma.de", "an unchanged email address is accepted");
        Case("10:30発の電車", "The 10:30 train", "The 10:30 train", "a time joined to Japanese text is read as the time");
        Case("10:30発", "Departs 10:45", null, "a changed time after Japanese text leaves the piece as it was");
        Case("2-Zimmer-Wohnung", "2-room apartment", "2-room apartment", "a word joined to a number is translated; the number is kept");
        Case("Model A4 size", "Modell A5 Größe", null, "a code with a changed digit leaves the piece as it was");
        Case("Good morning", "Guten Morgen", "Guten Morgen", "text with no values is untouched");
        Case("Room 12 and room 12", "Raum 12 und Raum 12", "Raum 12 und Raum 12", "a value that appears twice is matched twice");
        Case("Room 12 and room 12", "Raum 12 und Raum", null, "one of two equal values dropped leaves the piece as it was");
        // Adversarial (review of DEF-14): several identifiers with the same digits and the same length.
        Case("Ref AB-12 and CD-12", "Ref XY-12 und ZW-12", null, "two changed IDs with the same digits and length are not guessed back");
        Case("AB-12 and AC-12", "AC-12 und AC-12", null, "a spare copy of one ID standing in for a changed one is not repaired");
        Case("AB-12 and AC-12", "AB-12 und AB-12", null, "the other way round: a spare copy is not repaired either");
        Case("Ship AB-12 to Anna, CD-12 to Bo", "Schicke CD-12 an Anna, AB-12 an Bo", null, "two IDs with the same digits that changed places are not accepted");
        Case("Ship AB-12 to Anna, CD-12 to Bo", "Schicke AB-12 an Anna, CD-12 an Bo", "Schicke AB-12 an Anna, CD-12 an Bo", "two such IDs in their own places are accepted");
        Case("AB-12, CD-12, EF-12", "AB-12, XY-12, ZW-12", null, "one of three alike IDs kept, two changed: not guessed");
        Case("AB-12 and CD-34", "XB-12 und CD-34", "AB-12 und CD-34", "one changed ID with nothing else it could be is still put back");
        Case("AB-12 and CD-12", "AB-12 und XD-12", "AB-12 und CD-12", "one of two alike IDs changed, the other kept: only one place, put back");
        Case("Date 12.03.2024 Time 10:30", "Time 10:30 date 12.03.2024", "Time 10:30 date 12.03.2024", "values with different digits may still change places");
        var values = Invariants.Of("Ref. AB-12/7, 1.234,56 kr, +46 8 123 45 67, www.example.se, a@b.se");
        check(values.Select(v => v.Text).SequenceEqual(["AB-12/7", "1.234,56", "46", "8", "123", "45", "67", "www.example.se", "a@b.se"]),
            "3.6.1 DEF-14: codes, amounts, phone numbers and addresses in one line are all found (" + string.Join(" | ", values.Select(v => v.Text)) + ")");
    }

    private static TranslationRequest Request(params string[] texts) => new([.. texts.Select((t, i) => new TranslationBlock("b" + i, t))], "de", "en");

    private static void Rules(Action<bool, string> check)
    {
        var request = Request("Rechnung INV-2024-0871", "Summe 98,00 €", "Guten Morgen");
        var answer = new TranslationResult([new("b0", "", "Invoice INF-2024-0871", BlockStatus.Translated), new("b1", "", "Total 99,00 €", BlockStatus.Translated), new("b2", "", "Good morning", BlockStatus.Translated)], "de", "mock");
        var r = TranslationRules.Check(request, answer);
        check(r.Blocks[0] is { Status: BlockStatus.Translated, Text: "Invoice INV-2024-0871" } && r.Blocks[1] is { Status: BlockStatus.Failed, Text: null, Error: Invariants.Error, Original: "Summe 98,00 €" } && r.Blocks[2].Text == "Good morning",
            "3.6.1 DEF-14: the shared rule repairs an ID, refuses a changed amount (original kept, reason given) and passes plain text");
    }

    private sealed class Server(Func<string, string> reply) : HttpMessageHandler
    {
        public int Count;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Count++; var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(token);
            return new(HttpStatusCode.OK) { Content = new StringContent(reply(body), Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Mock(Func<TranslationRequest, TranslationResult> answer) : ITranslationProvider
    {
        public string Id => ProviderIds.Offline; public string Name => "Mock"; public bool UsesNetwork => false; public Uri? Endpoint => null;
        public Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken token) => Task.FromResult(answer(request));
        public void Dispose() { }
    }

    private static async Task Providers(Action<bool, string> check)
    {
        TranslationService.TestDelay = (_, _) => Task.CompletedTask;
        var request = Request("Rechnung INV-2024-0871", "Summe 98,00 €");
        bool Good(TranslationResult r) => r.Blocks[0] is { Status: BlockStatus.Translated, Text: "Invoice INV-2024-0871" } && r.Blocks[1] is { Status: BlockStatus.Failed, Text: null, Error: Invariants.Error };
        async Task<TranslationResult> Through(AppSettings settings, Server server)
        {
            TranslationService.TestHandler = server;
            using var provider = TranslationService.Create(settings);
            return await TranslationService.TranslateAsync(new ManagedPolicy(), settings, provider, request, default);
        }

        var libre = new Server(_ => """{"translatedText":["Invoice INF-2024-0871","Total 99,00 €"]}""");
        var lr = await Through(new AppSettings { TranslationProvider = ProviderIds.LibreTranslate, LibreTranslateEndpoint = "https://libre.example.org", TranslationNetworkEnabled = true }, libre);
        check(libre.Count == 1 && Good(lr), "3.6.1 DEF-14: LibreTranslate's changed ID is repaired and its changed amount is not used");

        string Reply(string content) => new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = content } }) }.ToJsonString();
        var openai = new Server(_ => Reply("{\"translations\":[{\"id\":\"b0\",\"text\":\"Invoice INF-2024-0871\"},{\"id\":\"b1\",\"text\":\"Total 99,00 €\"}]}"));
        var or = await Through(new AppSettings { TranslationProvider = ProviderIds.OpenAi, OpenAiEndpoint = "http://127.0.0.1:1234/v1", OpenAiModel = "m", TranslationAllowLoopbackHttp = true, TranslationNetworkEnabled = true }, openai);
        check(openai.Count == 1 && Good(or), "3.6.1 DEF-14: an OpenAI-compatible model's changed ID is repaired and its changed amount is not used");

        var google = new Server(_ => """[[["Invoice INF-2024-0871\n","Rechnung INV-2024-0871\n",null],["Total 99,00 €","Summe 98,00 €",null]],null,"de"]""");
        var gr = await Through(new AppSettings { TranslationProvider = ProviderIds.GoogleFree, TranslationNetworkEnabled = true }, google);
        check(google.Count == 1 && Good(gr), "3.6.1 DEF-14: Google Translate's changed ID is repaired and its changed amount is not used");

        var credentials = CredentialStore.Folder;
        CredentialStore.Folder = Path.Combine(Path.GetTempPath(), "trt-361-keys-" + Guid.NewGuid().ToString("N"));
        try
        {
            CredentialStore.Save(ProviderIds.GoogleCloud, "test-key-361");
            var cloud = new Server(_ => """{"data":{"translations":[{"translatedText":"Invoice INF-2024-0871"},{"translatedText":"Total 99,00 €"}]}}""");
            var cr = await Through(new AppSettings { TranslationProvider = ProviderIds.GoogleCloud, TranslationNetworkEnabled = true }, cloud);
            check(cloud.Count == 1 && Good(cr), "3.6.1 DEF-14: Google Cloud's changed ID is repaired and its changed amount is not used");
        }
        finally { try { Directory.Delete(CredentialStore.Folder, true); } catch (IOException) { } CredentialStore.Folder = credentials; }

        var offline = new AppSettings { TranslationProvider = ProviderIds.Offline };
        using (var mock = new Mock(q => new([new("b0", "", "Invoice INF-2024-0871", BlockStatus.Translated), new("b1", "", "Total 99,00 €", BlockStatus.Translated)], null, ProviderIds.Offline)))
            check(Good(await TranslationService.TranslateAsync(new ManagedPolicy(), offline, mock, request, default)), "3.6.1 DEF-14: an offline (in-process) provider's answer goes through the same rule");
    }

    private static void Rebuild(Action<bool, string> check)
    {
        const int width = 120, height = 40;
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = pixels[i + 1] = pixels[i + 2] = 255; pixels[i + 3] = 255; }
        for (var y = 14; y < 26; y++) for (var x = 10; x < 90; x += 3) { var o = (y * width + x) * 4; pixels[o] = pixels[o + 1] = pixels[o + 2] = 0; }
        var box = new Int32Rect(10, 14, 80, 12);
        var unit = new TextUnit("u1", "Summe 98,00 €", box, [box], [box], 12, AnnotationAlign.Left);
        var result = Reconstruction.Run(pixels, width, height, [unit], new Dictionary<string, string>(), new HashSet<string>(), null, null, new HashSet<string> { "u1" });
        check(result.Units[0].Status == UnitStatus.ValuesChanged && result.Units[0].Text == null && result.Pixels.SequenceEqual(pixels) && result.Units[0].Reason.Contains("number, date, code or address"),
            "3.6.1 DEF-14: a piece whose values would have changed keeps every pixel and is reported with that reason");
    }

    // ---- DEF-02 / DEF-01: chart bars, swatches, icons and tick boxes read as letters ----------------------------------
    // Drawn here, in colour, with WPF; nothing is taken from a fixture picture.
    private sealed class Paint(int width, int height, Color background)
    {
        public readonly int Width = width, Height = height;
        private readonly List<Action<DrawingContext>> draws = [];
        public void Add(Action<DrawingContext> draw) => draws.Add(draw);
        public byte[] Pixels(Action<DrawingContext>? only = null)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(background), null, new Rect(0, 0, Width, Height));
                if (only != null) only(dc); else foreach (var d in draws) d(dc);
            }
            var rtb = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32); rtb.Render(visual);
            var p = new byte[Width * Height * 4]; rtb.CopyPixels(p, Width * 4, 0);
            for (var i = 3; i < p.Length; i += 4) p[i] = 255;
            return p;
        }
        /// <summary>The box round the ink of one drawing made alone, as OCR would report it.</summary>
        public Int32Rect Ink(Action<DrawingContext> draw)
        {
            var p = Pixels(draw); int left = Width, top = Height, right = -1, bottom = -1;
            for (var y = 0; y < Height; y++) for (var x = 0; x < Width; x++)
                {
                    var i = (y * Width + x) * 4;
                    if (Math.Max(Math.Abs(p[i] - background.B), Math.Max(Math.Abs(p[i + 1] - background.G), Math.Abs(p[i + 2] - background.R))) > 60)
                    { left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
                }
            return new(left, top, right - left + 1, bottom - top + 1);
        }
    }
    private static Action<DrawingContext> Words(string text, double size, Point at, Color colour, bool bold = false) => dc => dc.DrawText(
        new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal), size, new SolidColorBrush(colour), 1.0), at);
    private static RecognitionResult Line(int width, int height, params (string Text, Int32Rect Box)[] words)
    {
        var all = words.Select(w => new RecognizedWord(w.Text, w.Box, 90)).ToList();
        var bounds = TextUnits.Union(words.Select(w => w.Box).ToList());
        var line = new RecognizedLine(1, string.Join(' ', words.Select(w => w.Text)), bounds, all);
        return new(width, height, new Point(), "pol", line.Text, 90, [new RecognizedBlock(1, 0, bounds, [line])], [], TimeSpan.Zero, TimeSpan.Zero);
    }
    private static string Show(IEnumerable<TextUnit> units) => string.Join(" | ", units.Select(u => u.Text));

    private static void Graphics(Action<bool, string> check)
    {
        var ink = Color.FromRgb(40, 40, 40); var white = Colors.White;

        // A chart's bar between its label and its value, read as "a" (its box running on into the gap after it).
        {
            const int width = 400, height = 50; var c = new Paint(width, height, white);
            var label = Words("Teknik", 18, new(10, 12), ink); var value = Words("82", 18, new(312, 12), ink);
            var bar = new Int32Rect(100, 14, 200, 22);
            c.Add(label); c.Add(dc => dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(38, 166, 154)), null, new Rect(bar.X, bar.Y, bar.Width, bar.Height))); c.Add(value);
            var picture = new Picture(c.Pixels(), width, height);
            var labelBox = c.Ink(label); var valueBox = c.Ink(value);
            check(Blocks.Covers(picture, new Int32Rect(bar.X, bar.Y, bar.Width + 6, bar.Height)) && !Blocks.Covers(picture, labelBox) && !Blocks.Covers(picture, valueBox),
                "3.6.1 DEF-02: a solid bar read as a letter is found as a block; the words beside it are not");
            var units = TextUnits.From(Line(width, height, ("Teknik", labelBox), ("a", new Int32Rect(bar.X, bar.Y, bar.Width + 6, bar.Height)), ("82", valueBox)), picture);
            check(units.All(u => u.Text != "a" && !u.Text.Contains(" a") && !(u.Bounds.X < bar.X + bar.Width - 4 && bar.X + 4 < u.Bounds.X + u.Bounds.Width)),
                "3.6.1 DEF-02: no piece holds the bar, so it is never painted out (" + Show(units) + ")");
        }

        // A colour swatch inside the box of the word beside it: the piece is left as it was, not painted out round it.
        {
            const int width = 200, height = 40; var c = new Paint(width, height, white);
            var word = Words("Czerwony", 16, new(34, 10), ink); c.Add(word);
            c.Add(dc => dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(200, 40, 40)), null, new Rect(12, 13, 14, 14)));
            var pixels = c.Pixels(); var w = c.Ink(word); var box = new Int32Rect(12, Math.Min(13, w.Y), w.X + w.Width - 12, Math.Max(27, w.Y + w.Height) - Math.Min(13, w.Y));
            var unit = new TextUnit("u1", "Czerwony", box, [box], [box], box.Height, AnnotationAlign.Left);
            var result = Reconstruction.Run(pixels, width, height, [unit], new Dictionary<string, string> { ["u1"] = "Red" }, new HashSet<string>(), null);
            check(result.Units[0].Text == null && result.Pixels.SequenceEqual(pixels),
                $"3.6.1 DEF-02: a piece whose box holds a solid swatch keeps every pixel (status {result.Units[0].Status})");
        }

        // A grey magnifier before a white word on a dark bar, read as "Q,"; and a light tick box read as "L]".
        var dark = Color.FromRgb(32, 38, 45);
        {
            const int width = 220, height = 44; var c = new Paint(width, height, dark);
            var grey = new Pen(new SolidColorBrush(Color.FromRgb(139, 154, 169)), 2.2);
            Action<DrawingContext> glass = dc => { dc.DrawEllipse(null, grey, new Point(21, 20), 7, 7); dc.DrawLine(grey, new Point(26, 25), new Point(32, 31)); };
            var word = Words("Search", 18, new(50, 9), white); c.Add(glass); c.Add(word);
            var picture = new Picture(c.Pixels(), width, height);
            var units = TextUnits.From(Line(width, height, ("Q,", c.Ink(glass)), ("Search", c.Ink(word))), picture);
            check(units.Select(u => u.Text).SequenceEqual(["Search"]), "3.6.1 DEF-01: an icon in another colour read as \"Q,\" is not part of the word after it (" + Show(units) + ")");
            var dotted = TextUnits.From(Line(width, height, ("Ql.", c.Ink(glass)), ("Search", c.Ink(word))), picture);
            check(dotted.Select(u => u.Text).SequenceEqual(["Search"]), "3.6.1 DEF-01: the same icon read as \"Ql.\" (a full stop after it) is not part of it either (" + Show(dotted) + ")");
        }
        {
            const int width = 220, height = 44; var c = new Paint(width, height, dark);
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(230, 235, 240)), 1.5);
            Action<DrawingContext> tick = dc => dc.DrawRectangle(null, pen, new Rect(10.75, 12.75, 17, 17));
            var word = Words("Ask first", 18, new(38, 9), Color.FromRgb(231, 237, 241)); c.Add(tick); c.Add(word);
            var picture = new Picture(c.Pixels(), width, height);
            var units = TextUnits.From(Line(width, height, ("L]", c.Ink(tick)), ("Ask first", c.Ink(word))), picture);
            check(units.Select(u => u.Text).SequenceEqual(["Ask first"]), "3.6.1 DEF-01: an empty tick box (same colour as the text) read as \"L]\" is not part of its label (" + Show(units) + ")");
        }

        // Letters are not graphics: a round "O" before a word in the same colour, and the stem of a large bold "I".
        {
            const int width = 220, height = 60; var c = new Paint(width, height, dark);
            var o = Words("O", 18, new(10, 9), white); var open = Words("Open", 18, new(40, 9), white); var i = Words("I", 40, new(150, 2), white, bold: true);
            c.Add(o); c.Add(open); c.Add(i);
            var picture = new Picture(c.Pixels(), width, height);
            var oBox = c.Ink(o); var openBox = c.Ink(open);
            check(!Blocks.Graphic(picture, new RecognizedWord("O", oBox, 90), new RecognizedWord("Open", openBox, 90)) && !Blocks.Covers(picture, c.Ink(i)),
                "3.6.1 DEF-01/02: a letter \"O\" in the text's colour is not an icon, and a bold \"I\" is not a block");
        }

        // A drop-down's small flat arrow read as "x"; a letter "x" is as tall as the small letters beside it.
        check(Blocks.Mark(new RecognizedWord("x", new Int32Rect(870, 100, 10, 5), 33), new RecognizedWord("landinu", new Int32Rect(732, 93, 124, 17), 83))
            && !Blocks.Mark(new RecognizedWord("x", new Int32Rect(870, 97, 9, 9), 90), new RecognizedWord("landinu", new Int32Rect(732, 93, 124, 17), 83))
            && !Blocks.Mark(new RecognizedWord("-", new Int32Rect(870, 100, 10, 3), 90), new RecognizedWord("landinu", new Int32Rect(732, 93, 124, 17), 83)),
            "3.6.1 DEF-01: a small flat arrow read as \"x\" is a mark; a letter \"x\" and a dash are not");
    }

    // 3.6.1 DEF-04: Automatic decides the script before the language and never ranks readings in different scripts by
    // the engine's confidence. Pictures are drawn here, with text that is in no fixture.
    private static void Detection(Action<bool, string> check)
    {
        check(OcrService.ScriptOf(["Откройте", "настройки"]) == OcrService.Script.Cyrillic
            && OcrService.ScriptOf(["今天", "天气", "非常好"]) == OcrService.Script.Chinese
            && OcrService.ScriptOf(["今日", "は", "とても", "良い"]) == OcrService.Script.Japanese
            && OcrService.ScriptOf(["Open", "the", "settings"]) == OcrService.Script.Latin
            && OcrService.ScriptOf(["Hello", "мир"]) == OcrService.Script.Latin
            && OcrService.ScriptOf(["abc", "абв"]) == OcrService.Script.Latin
            && OcrService.ScriptOf(["12", "--"]) is null && OcrService.ScriptOf([]) is null,
            "3.6.1 DEF-04: the script is decided from the letters read (Cyrillic, Chinese, Japanese by its Kana, Latin on a tie; none without letters)");
        check(OcrService.ScriptPacks.Length == 3 && !OcrService.ScriptPacks.Contains("chi_tra") && OcrService.ProbeLines <= 4,
            "3.6.1 DEF-04: the script probe reads at most four lines with English and one pack per other script, never every language");
        var installed = OcrLanguages.Installed().Select(l => l.Code).ToHashSet();
        using var service = new OcrService(new ManagedPolicy());
        (string Languages, string Note) Read(string[] lines)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 720, 60 + 48 * lines.Length));
                for (var i = 0; i < lines.Length; i++)
                    dc.DrawText(new FormattedText(lines[i], System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 26, Brushes.Black, 1.0), new Point(24, 24 + 48 * i));
            }
            var rtb = new RenderTargetBitmap(720, 60 + 48 * lines.Length, 96, 96, PixelFormats.Pbgra32); rtb.Render(visual);
            var bgr = new FormatConvertedBitmap(rtb, PixelFormats.Bgr32, null, 0); bgr.Freeze();
            var outcome = service.ReadAsync(bgr, AppSettings.AutomaticOcrLanguage, true, null, CancellationToken.None).GetAwaiter().GetResult();
            return (outcome.Languages, outcome.Note ?? "");
        }
        if (installed.Contains("rus"))
        {
            var r = Read(["Откройте настройки перед началом работы", "Добро пожаловать в нашу библиотеку"]);
            check(r.Languages == "rus" && r.Note.Contains("Cyrillic"), $"3.6.1 DEF-04: Russian text is found to be Cyrillic and read with the Russian pack only (read as {r.Languages})");
        }
        if (installed.Contains("jpn"))
        {
            var r = Read(["ここに名前を入力してください", "今日はとても良い天気です"]);
            check(r.Languages == "jpn", $"3.6.1 DEF-04: Japanese text is read with the Japanese pack (read as {r.Languages})");
        }
        if (installed.Contains("chi_sim") && installed.Contains("chi_tra"))
        {
            var r = Read(["请在这里输入您的名字", "今天的天气非常好"]);
            check(r.Languages is "chi_sim" or "chi_tra" && r.Note.Contains("Chinese"), $"3.6.1 DEF-04: Chinese text is read with a Chinese pack, chosen between the two Chinese packs only (read as {r.Languages})");
        }
        var english = Read(["Please read the notes before you start", "Your settings were saved"]);
        check(english.Languages.Split('+').Contains("eng") && !english.Note.Contains("found"), $"3.6.1 DEF-04: clear English text is read in one pass, with no script probe (read as {english.Languages})");
    }
}
