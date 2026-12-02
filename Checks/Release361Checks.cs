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
            RunAsync(() => Identifiers(check));
            RunAsync(() => Unexpected(check));
            Rebuild(check);
            Graphics(check);
            Cjk(check);
            Clearance(check);
            OfflineBatch(check);
            Numbers(check);
            Detection(check);
            Source(check);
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

    // 3.6.1 DEF-05: the language to translate from, and whether TRT is sure of it (TranslationLanguages.Resolve). Only a
    // sure language equal to the target is "already in" it; an unsure one is asked in the review. Never another provider.
    private static void Source(Action<bool, string> check)
    {
        static OcrOutcome Read(string languages, bool automatic, bool uncertain) => new(new RecognitionResult(0, 0, default, languages, "", null, [], [], TimeSpan.Zero, TimeSpan.Zero), languages, automatic, uncertain, null);
        var auto = TranslationLanguages.Automatic;
        check(TranslationLanguages.Resolve("de", "Please save the file", Read("eng", true, false), false) == ("de", false),
            "3.6.1 DEF-05: a source language the user chose is used as it is");
        check(TranslationLanguages.Resolve(auto, "Please remember to save your changes before you close the window", Read("eng", true, false), false) == ("en", false),
            "3.6.1 DEF-05: clearly English text is sure to be English (so \"already in English\" is right)");
        check(TranslationLanguages.Resolve(auto, "Bitte speichern Sie Ihre Änderungen, bevor Sie das Fenster schließen", Read("eng", true, false), false) == ("de", false),
            "3.6.1 DEF-05: German text read with the English pack is German, from its words and letters, not English from the pack");
        check(TranslationLanguages.Resolve(auto, "Annuler", Read("eng", true, true), false) == ("en", true)
            && TranslationLanguages.Resolve(auto, "Annuler", Read("eng", true, false), false) == ("en", true),
            "3.6.1 DEF-05: offline, a word too short to tell read with English is English but unsure, so the user is asked");
        check(TranslationLanguages.Resolve(auto, "Annuler", Read("eng", true, true), true) == (auto, false),
            "3.6.1 DEF-05: online, a word too short to tell is left for the service to tell");
        check(TranslationLanguages.Resolve(auto, "Annuler", Read("fra", false, false), false) == ("fr", false),
            "3.6.1 DEF-05: a word too short to tell, read with an OCR language the user chose, is in that language");
        check(TranslationLanguages.Resolve(auto, "Annuler", Read("fra+eng", true, false), false) == ("fr", false)
            && TranslationLanguages.Resolve(auto, "Annuler", Read("fra+eng", true, true), false) == ("fr", true),
            "3.6.1 DEF-05: Automatic OCR's language is sure only when it named one other than English without doubt");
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
        // Stage 4 review: semantic reassociation. The same values are not proof the meaning is kept.
        Case("Room 12, Device 24", "Raum 24, Gerät 12", null, "numbers that changed places between their words are not accepted");
        Case("Room 12, Device 24", "Raum 12, Gerät 24", "Raum 12, Gerät 24", "the same numbers in their own places are accepted");
        Case("Room 12 and device 24", "Raum 24 und Gerät 12", null, "numbers swapped within one clause are not accepted");
        Case("Room 12 and device 24", "Gerät 24 im Raum 12", null, "a number moved with its words to another place is refused (conservative; can't be checked)");
        Case("Order AB-12 for Anna, CD-34 for Bo", "Bestellung CD-34 für Anna, AB-12 für Bo", null, "two codes swapped between their names are not accepted");
        Case("From 9:00 to 17:00", "Von 17:00 bis 9:00", null, "two times swapped are not accepted");
        Case("Page 3 of 10", "Seite 3 von 10", "Seite 3 von 10", "numbers in the same order are accepted");
        Case("Page 3 of 10", "10ページ中3ページ", "10ページ中3ページ", "a Japanese translation that puts the total first within the same part is accepted");
        Case("Room 12, Device 24", "部屋24、デバイス12", null, "a Japanese translation that moves numbers between parts is not accepted");
        Case("Room 12, Device 24", "部屋12、デバイス24", "部屋12、デバイス24", "a Japanese translation with each number in its own part is accepted");
        Case("Total 12.50 EUR on 12.03.2024", "Am 12.03.2024 insgesamt 12.50 EUR", "Am 12.03.2024 insgesamt 12.50 EUR", "an amount and a date may change places: they can't stand in for each other");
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

    // 3.6.1 DEF-13: a provider that fails with something other than a TranslationException (here a reply it couldn't
    // read, its message quoting the reply, the text sent and a key) gives the controlled "nothing was translated" result,
    // with none of that in it; cancelling still cancels.
    private sealed class Throws(Exception thrown) : ITranslationProvider
    {
        public string Id => ProviderIds.Offline; public string Name => "Mock"; public bool UsesNetwork => false; public Uri? Endpoint => null;
        public Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken token) => Task.FromException<TranslationResult>(thrown);
        public void Dispose() { }
    }
    private static async Task Unexpected(Action<bool, string> check)
    {
        var request = Request("Geheimer Vertrag 4711", "Summe 98,00 €");
        foreach (var thrown in new Exception[]
        {
            new InvalidDataException("Bad reply {\"error\":\"quota\",\"echo\":\"Geheimer Vertrag 4711\"} key sk-live-ABC123"),
            new FormatException("Geheimer Vertrag 4711 sk-live-ABC123"),
            new NullReferenceException(),
        })
        {
            using var provider = new Throws(thrown);
            var r = await TranslationService.TranslateAsync(new ManagedPolicy(), new AppSettings(), provider, request, default);
            var errors = string.Join(" ", r.Blocks.Select(b => b.Error));
            check(r.TranslatedCount == 0 && r.Blocks.All(b => b.Status == BlockStatus.Failed && b.Text == null && b.Error == TranslationService.Unexpected("Mock"))
                && !errors.Contains("Geheimer") && !errors.Contains("sk-live") && !errors.Contains("quota") && !errors.Contains(thrown.GetType().Name),
                $"3.6.1 DEF-13: a provider's {thrown.GetType().Name} gives the controlled nothing-translated result, with no reply, text or key in it");
        }
        var cancelled = false;
        using (var provider = new Throws(new OperationCanceledException()))
            try { await TranslationService.TranslateAsync(new ManagedPolicy(), new AppSettings(), provider, request, default); }
            catch (OperationCanceledException) { cancelled = true; }
        check(cancelled, "3.6.1 DEF-13: cancelling a translation still cancels it (not reported as a failure)");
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

    // Review of the reassociation limits (2 Dec): identifiers with letters and digits fused ("A4", "x2", "H264", "USB3",
    // "X100", "AB12") are values in the whole pipeline: found by Invariants.Of, repaired or refused by Keep, kept in order
    // as codes by Associated, and applied to every provider's answer by TranslationRules.Check. General cases only: the
    // identifiers are the review's examples, not rules for them.
    private static async Task Identifiers(Action<bool, string> check)
    {
        string[] ids = ["A4", "x2", "H264", "USB3", "X100", "AB12"];
        var found = Invariants.Of("Paper A4, speed x2, codec H264, port USB3, model X100, room AB12").Select(v => v.Text).ToList();
        check(found.SequenceEqual(ids), "3.6.1 DEF-14: letter+digit identifiers are each found as one value (" + string.Join(" | ", found) + ")");
        static string Digit(string id) => string.Concat(id.Select(c => char.IsDigit(c) ? (char)('0' + (c - '0' + 1) % 10) : c));
        static string Letters(string id) => string.Concat(id.Select(c => char.IsLetter(c) ? (c == 'Q' ? 'R' : c == 'q' ? 'r' : (char)(c + 1)) : c));
        static string Case(string id) => string.Concat(id.Select(c => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)));
        static string Split(string id) { var i = id.IndexOfAny("0123456789".ToCharArray()); return id[..i] + " " + id[i..]; }
        static string Drop(string id) => new([.. id.Where(char.IsLetter)]);
        // Every kind of change, through the shared rule that every provider's answer goes through.
        foreach (var id in ids)
        {
            var original = $"Use {id} here"; string? Run(string translated)
            {
                var r = TranslationRules.Check(new([new("b0", original)], "en", "de"), new([new("b0", "", translated, BlockStatus.Translated)], "en", "mock"));
                return r.Blocks[0] is { Status: BlockStatus.Translated } b ? b.Text : r.Blocks[0].Error == Invariants.Error ? null : "(other: " + r.Blocks[0].Error + ")";
            }
            var kept = Run($"Verwende {id} hier"); var digit = Run($"Verwende {Digit(id)} hier"); var letters = Run($"Verwende {Letters(id)} hier");
            var cased = Run($"Verwende {Case(id)} hier"); var split = Run($"Verwende {Split(id)} hier"); var dropped = Run($"Verwende {Drop(id)} hier");
            var added = Run($"Verwende {id} und {id}7 hier");
            check(kept == $"Verwende {id} hier" && digit == null && letters == $"Verwende {id} hier" && cased == $"Verwende {id} hier" && split == null && dropped == null && added == null,
                $"3.6.1 DEF-14: {id}: unchanged kept; changed digit refused; changed letters and case put back exactly; split, dropped or extra value refused (got {kept ?? "-"} | {digit ?? "-"} | {letters ?? "-"} | {cased ?? "-"} | {split ?? "-"} | {dropped ?? "-"} | {added ?? "-"})");
        }
        // Order and association: identifiers of the same kind that change places are refused; in their places, accepted.
        check(Invariants.Keep("Codec H264 on port USB3", "Codec USB3 an Port H264") == null && Invariants.Keep("Codec H264 on port USB3", "Codec H264 an Port USB3") == "Codec H264 an Port USB3",
            "3.6.1 DEF-14: two letter+digit identifiers that changed places are refused; in their own places they are accepted");
        check(Invariants.Keep("Model X100, room AB12", "モデルX100、部屋AB12") == "モデルX100、部屋AB12" && Invariants.Keep("Model X100, room AB12", "モデルAB12、部屋X100") == null,
            "3.6.1 DEF-14: identifiers joined to Japanese text are still values; moved between parts they are refused");
        check(Invariants.Keep("Model X100, room AB12", "Modell X100, Raum AB13") == null && Invariants.Keep("A4 and x2", "A4 und x2") == "A4 und x2",
            "3.6.1 DEF-14: one identifier with a changed digit among others refuses the piece; unchanged ones pass");
        // The same through a provider, end to end (the offline in-process path; online providers share the rule above).
        TranslationService.TestDelay = (_, _) => Task.CompletedTask;
        var request = new TranslationRequest([.. ids.Select((id, i) => new TranslationBlock("b" + i, $"Use {id} here"))], "en", "de");
        using var mock = new Mock(q => new([.. q.Blocks.Select((b, i) => new TranslatedBlock(b.Id, "", i % 2 == 0 ? $"Verwende {Digit(ids[i])} hier" : $"Verwende {Letters(ids[i])} hier", BlockStatus.Translated))], null, ProviderIds.Offline));
        var r = await TranslationService.TranslateAsync(new ManagedPolicy(), new AppSettings { TranslationProvider = ProviderIds.Offline }, mock, request, default);
        check(r.Blocks.Select((b, i) => i % 2 == 0 ? b is { Status: BlockStatus.Failed, Text: null } && b.Error == Invariants.Error : b is { Status: BlockStatus.Translated } && b.Text == $"Verwende {ids[i]} hier").All(x => x),
            "3.6.1 DEF-14: through a provider, every identifier with a changed digit is refused and every one with changed letters comes back exactly as read");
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

    // 3.6.1 DEF-06: CJK text. Synthetic pictures only (no fixture text): the rules are general.
    private static void Cjk(Action<bool, string> check)
    {
        check(TextUnits.Cjk("\u5217\u8eca\u6642\u523b\u8868") && TextUnits.Cjk("\u3072\u3089\u304c\u306a") && TextUnits.Cjk("\ud55c\uad6d\uc5b4")
            && !TextUnits.Cjk("Tokyo") && !TextUnits.Cjk("08:10") && !TextUnits.Cjk("\u6771\u4eac Tokyo Station"),
            "3.6.1 DEF-06: text is CJK when most of its letters are ideographs, kana or hangul");

        var ink = Color.FromRgb(40, 40, 40); var white = Colors.White;
        Action<DrawingContext> Cjk(string text, double size, Point at, bool bold = false, bool oblique = false) => dc => dc.DrawText(
            new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Yu Gothic UI"), oblique ? FontStyles.Oblique : FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
                size, new SolidColorBrush(ink), 1.0), at);

        // A full stop after CJK text, a small ring with space before it: punctuation, part of the sentence (painted out
        // with it), not an icon or a tick box. After Latin text, or as tall as the text, the rule does not apply.
        {
            var before = new RecognizedWord("\u5909\u66f4\u3055\u308c\u307e\u3059", new Int32Rect(10, 10, 120, 20), 95);
            var stop = new RecognizedWord("\u3002", new Int32Rect(138, 24, 6, 6), 93);
            check(Blocks.CjkPunctuation(stop, before) && !Blocks.CjkPunctuation(stop, before with { Text = "Search" })
                && !Blocks.CjkPunctuation(stop with { Bounds = new Int32Rect(138, 10, 18, 18) }, before) && !Blocks.CjkPunctuation(stop with { Text = "Q" }, before),
                "3.6.1 DEF-06: a small CJK full stop after CJK text is punctuation; after Latin text, as tall as the text, or a letter, it is not");
            const int width = 220, height = 44; var c = new Paint(width, height, white);
            var sentence = Cjk("\u5909\u66f4\u3055\u308c\u307e\u3059", 20, new(10, 8)); c.Add(sentence);
            var w = c.Ink(sentence); var ring = new Pen(new SolidColorBrush(ink), 1.2);
            Action<DrawingContext> dot = dc => dc.DrawEllipse(null, ring, new Point(w.X + w.Width + 11, w.Y + w.Height - 3), 2.6, 2.6); c.Add(dot);
            var picture = new Picture(c.Pixels(), width, height);
            var units = TextUnits.From(Line(width, height, ("\u5909\u66f4\u3055\u308c\u307e\u3059", w), ("\u3002", c.Ink(dot))), picture);
            check(units.Count == 1 && units[0].Text.EndsWith('\u3002'), "3.6.1 DEF-06: the full stop is part of the CJK sentence before it (" + Show(units) + ")");
        }

        // A stroke of a character standing apart, outside the word box OCR gave (a dot above it): painted out with the
        // piece; a mark further away (another row's) is not touched.
        {
            const int width = 260, height = 120; var c = new Paint(width, height, white);
            var word = Cjk("\u6642\u523b\u8868", 24, new(20, 40)); c.Add(word);
            var w = c.Ink(word); var fill = new SolidColorBrush(ink);
            var near = new Int32Rect(w.X + 10, w.Y - 5, 3, 3); var far = new Int32Rect(w.X + 10, 4, 3, 3);
            c.Add(dc => dc.DrawRectangle(fill, null, new Rect(near.X, near.Y, near.Width, near.Height)));
            c.Add(dc => dc.DrawRectangle(fill, null, new Rect(far.X, far.Y, far.Width, far.Height)));
            var pixels = c.Pixels();
            var unit = new TextUnit("u1", "\u6642\u523b\u8868", w, [w], [w], w.Height, AnnotationAlign.Left);
            var result = Reconstruction.Run(pixels, width, height, [unit], new Dictionary<string, string> { ["u1"] = "Timetable" }, new HashSet<string>(), null);
            bool Clear(Int32Rect r, byte[] p) => Enumerable.Range(r.Y, r.Height).All(y => Enumerable.Range(r.X, r.Width).All(x => p[(y * width + x) * 4 + 1] > 200));
            check(result.Units[0].Status == UnitStatus.Replaced && Clear(near, result.Pixels) && !Clear(far, result.Pixels),
                $"3.6.1 DEF-06: a detached stroke just outside the word box goes with the piece; a mark two rows away stays (status {result.Units[0].Status})");

            // A stroke in the gap between two of the line's word boxes (OCR boxes narrower than their characters) is part
            // of the line, even where it is nearer neither box than a third of the line's height.
            {
                var g = new Paint(width, height, white);
                var left = Cjk("時刻", 24, new(20, 40)); var right = Cjk("表", 24, new(120, 40)); g.Add(left); g.Add(right);
                Int32Rect a = g.Ink(left), b = g.Ink(right);
                var stroke = new Int32Rect((a.X + a.Width + b.X) / 2 - 1, a.Y + 6, 3, 10);
                g.Add(dc => dc.DrawRectangle(fill, null, new Rect(stroke.X, stroke.Y, stroke.Width, stroke.Height)));
                var top = Math.Min(a.Y, b.Y); var line = new Int32Rect(a.X, top, b.X + b.Width - a.X, Math.Max(a.Y + a.Height, b.Y + b.Height) - top);
                var split = new TextUnit("u1", "時刻表", line, [line], [a, b], line.Height, AnnotationAlign.Left);
                var r3 = Reconstruction.Run(g.Pixels(), width, height, [split], new Dictionary<string, string> { ["u1"] = "T" }, new HashSet<string>(), null);
                check(r3.Units[0].Status == UnitStatus.Replaced && Clear(stroke, r3.Pixels),
                    $"3.6.1 DEF-06: a stroke between two word boxes of the line goes with the piece (status {r3.Units[0].Status})");
            }

            // Size and style: never italic (CJK has none; an oblique rendering is not taken for it), and the translation's
            // size is the em the ink fills, never larger.
            var look = result.Units[0].Look; var text = result.Units[0].Text;
            check(look is { Cjk: true, Italic: false } && text is { Italic: false } && text.FontSize <= w.Height / Typography.IdeographHeight + 1,
                $"3.6.1 DEF-06: CJK size from the ink ({text?.FontSize:0.0} px for {w.Height} px of ink), not italic");
            var c2 = new Paint(width, height, white); var leaning = Cjk("\u6642\u523b\u8868", 24, new(20, 40), oblique: true); c2.Add(leaning);
            var l = c2.Ink(leaning); var slanted = new TextUnit("u1", "\u6642\u523b\u8868", l, [l], [l], l.Height, AnnotationAlign.Left);
            var r2 = Reconstruction.Run(c2.Pixels(), width, height, [slanted], new Dictionary<string, string> { ["u1"] = "Timetable" }, new HashSet<string>(), null);
            check(r2.Units[0].Text is { Italic: false }, "3.6.1 DEF-06: CJK text drawn leaning is not set in italic");
        }

        // One weight per row: CJK headings side by side at one size take the weight most of their letters have.
        {
            Look L(double baseline, double plateau, bool cjk = true) => new(Colors.Black, 0.1, 0, 1, baseline, plateau, false) { Cjk = cjk };
            var row = new (Look, int)[] { (L(193, 23), 3), (L(193, 23), 4), (L(194, 22), 4), (L(193, 23), 2), (L(275, 24), 2), (L(193, 23, false), 6) };
            var weights = Typography.OneWeightPerRow(row, [true, true, false, true, false, false]);
            check(weights.SequenceEqual([true, true, true, true, false, false]),
                "3.6.1 DEF-06: a row of CJK headings takes one weight (another row and Latin text are left as measured): " + string.Join(",", weights));
            var tie = Typography.OneWeightPerRow([(L(100, 20), 2), (L(100, 20), 2)], [true, false]);
            check(tie.SequenceEqual([true, false]), "3.6.1 DEF-06: when the row is split evenly, each piece keeps its own weight");
        }
    }

    // 3.6.1 Stage 7 (H02, approved geometry): a translation running on past its old text keeps max(2 px, a quarter of the
    // old line height) from a graphic beside it (a drop-down's arrow), translates when that room exists, and otherwise
    // fits smaller, wraps, or leaves the piece as it was; it never ends up nearer the arrow.
    // 3.6.1 DEF-07: an OCR error must never replace a correct number. A piece with a number OCR was not sure of is left as
    // it was (its pixels untouched, outlined with the reason); numbers read with confidence, and unsure words without a
    // digit, are translated as before.
    private static void Numbers(Action<bool, string> check)
    {
        static RecognizedWord W(string text, int x, float confidence = 92) => new(text, new Int32Rect(x, 12, 8 * text.Length, 16), confidence);
        static RecognitionResult Line(params RecognizedWord[] words) => new(400, 40, default, "swe", "", 90,
            [new RecognizedBlock(0, 0, default, [new RecognizedLine(0, string.Join(" ", words.Select(w => w.Text)),
                new Int32Rect(words.Min(w => w.Bounds.X), 12, words.Max(w => w.Bounds.X + w.Bounds.Width) - words.Min(w => w.Bounds.X), 16), words, true)])], [], default, default);
        var unsure = TextUnits.From(Line(W("Tid", 10), W("52", 46, 29), W("min", 72)));
        var sure = TextUnits.From(Line(W("Tid", 10), W("82", 46, 91), W("min", 72)));
        var letters = TextUnits.From(Line(W("Tid", 10, 31), W("min", 46, 40)));
        check(unsure.Count == 1 && unsure[0].UnsureNumber && sure.Count == 1 && !sure[0].UnsureNumber && letters.Count == 1 && !letters[0].UnsureNumber,
            "3.6.1 DEF-07: a piece is marked when a word with a digit was read with confidence under " + TextUnits.NumberSure + " (not for a sure number, nor for unsure letters)");

        var ink = Color.FromRgb(40, 40, 40); var white = Colors.White;
        const int width = 300, height = 44; var c = new Paint(width, height, white);
        var label = Words("Tid 82 min", 16, new(10, 12), ink); c.Add(label);
        var l = c.Ink(label); var pixels = c.Pixels();
        TextUnit Unit(bool flag) => new("u1", "Tid 52 min", l, [l], [l], l.Height, AnnotationAlign.Left) { UnsureNumber = flag };
        var left = Reconstruction.Run(pixels, width, height, [Unit(true)], new Dictionary<string, string> { ["u1"] = "Time 52 min" }, new HashSet<string>(), null);
        check(left.Units[0] is { Status: UnitStatus.UnsureNumber, Text: null } && left.Pixels.SequenceEqual(pixels) && left.Units[0].Reason.Contains("number OCR could not read"),
            $"3.6.1 DEF-07: a piece with an unsure number keeps its pixels and says why ({left.Units[0].Status})");
        var done = Reconstruction.Run(pixels, width, height, [Unit(false)], new Dictionary<string, string> { ["u1"] = "Time 82 min" }, new HashSet<string>(), null);
        check(done.Units[0].Status == UnitStatus.Replaced, $"3.6.1 DEF-07: the same piece read with a sure number is translated ({done.Units[0].Status})");
    }

    // 3.6.1 DEF-09: the offline model translates all the blocks' sentences side by side; each block comes out exactly as
    // it did block by block, sentence by sentence (a block with a sentence too long for the model fails alone).
    private static void OfflineBatch(Action<bool, string> check)
    {
        var root = Release360M3Checks.DevModels();
        var model = TranslationCatalog.Find("is", "en")!;
        if (root == null || !ComponentStore.IsInstalled(root, model)) { Console.WriteLine("NOT RUN (3.6.1 DEF-09): the Icelandic to English model isn't in .models-dev, so batched offline translation wasn't compared on a real model."); return; }
        var translator = OfflineEngine.Get(root, model);
        string?[] texts =
        [
            "Góðan daginn.", "Ég bý í Reykjavík og vinn á sjúkrahúsi.", "Halló heimur.\nÞetta er próf. Takk fyrir.", "Allar auglýsingar",
            "Selja á Bland", "Íbúð til leigu með", "Góðan daginn.", null, "Mikilvæg tilkynning\n\nLokað verður á morgun vegna viðhalds.",
            "Hafðu samband við þjónustuver ef þú hefur spurningar.", "Verð", "Nýjustu fréttir", string.Join(" ", Enumerable.Repeat("orð", 450)),
            "Skilmálar og persónuvernd", "Leita", "Innskráning",
        ];
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var single = texts.Select(t =>
        {
            if (t == null) return null;
            try { return OfflineProvider.TranslateBlock(translator, t, default); } catch (TranslationException) { return null; }
        }).ToArray();
        var one = watch.ElapsedMilliseconds; watch.Restart();
        var batched = OfflineProvider.TranslateBlocks(translator, texts, default);
        var together = watch.ElapsedMilliseconds;
        Console.WriteLine($"3.6.1 DEF-09: {texts.Length} blocks block by block {one} ms, side by side {together} ms");
        var same = single.Zip(batched).All(p => p.First == p.Second);
        check(same && batched[7] == null && batched[12] == null && batched[2]!.Split('\n').Length == 2 && batched[8]!.Split('\n').Length == 3 && batched[0] == batched[6],
            "3.6.1 DEF-09: offline translation side by side gives exactly the block-by-block result (lines kept; a too-long sentence fails its block only)"
            + (same ? "" : ": " + string.Join(" | ", single.Zip(batched).Where(p => p.First != p.Second).Select(p => $"“{p.First}” ≠ “{p.Second}”"))));
        var ids = translator.Tokenize("Ég bý í Reykjavík og vinn á sjúkrahúsi.");
        var alone = translator.Generate(ids, 40, default);
        var beside = translator.Generate([translator.Tokenize("Góðan daginn."), ids, translator.Tokenize("Halló heimur.")], [30, 40, 30], default);
        check(alone.SequenceEqual(beside[1]), "3.6.1 DEF-09: a sentence decoded beside others gives the same tokens as decoded alone");
    }

    private static void Clearance(Action<bool, string> check)
    {
        check(Reconstruction.Clearance(8) == 2 && Reconstruction.Clearance(12) == 3 && Reconstruction.Clearance(20) == 5 && Reconstruction.Clearance(0) == 2,
            "3.6.1 Stage 7: clearance is max(2 px, a quarter of the old line height)");
        var ink = Color.FromRgb(40, 40, 40); var white = Colors.White;
        foreach (var distance in new[] { 6, 14, 24, 40, 200 })
        {
            const int width = 420, height = 44; var c = new Paint(width, height, white);
            var label = Words("Kraj", 16, new(10, 12), ink); c.Add(label);
            var l = c.Ink(label); var arrowX = l.X + l.Width + distance;
            var pen = new Pen(new SolidColorBrush(ink), 1.6);
            Action<DrawingContext> arrow = dc => { dc.DrawLine(pen, new Point(arrowX, l.Y + 3), new Point(arrowX + 5, l.Y + 8)); dc.DrawLine(pen, new Point(arrowX + 5, l.Y + 8), new Point(arrowX + 10, l.Y + 3)); };
            c.Add(arrow); var a = c.Ink(arrow);
            var unit = new TextUnit("u1", "Kraj", l, [l], [l], l.Height, AnnotationAlign.Left);
            var result = Reconstruction.Run(c.Pixels(), width, height, [unit], new Dictionary<string, string> { ["u1"] = "The whole country" }, new HashSet<string>(), null);
            var r = result.Units[0]; var gap = Reconstruction.Clearance(l.Height);
            var right = r.Text is { } t ? t.Box.X + t.Box.Width : 0;
            var safe = r.Text == null || right <= Math.Max(l.X + l.Width, a.X - gap);
            check(safe && (distance < 200 || r.Status == UnitStatus.Replaced),
                $"3.6.1 Stage 7: arrow {distance} px after the label: {r.Status}, text right edge {right:0} for arrow at {a.X} (gap {gap})");
        }
        // H01's place name under a wider price: the margin round the price's word box reaches the place name's top rows, but
        // nothing is drawn there, so the translation still runs on to the right, left-aligned where the old text was.
        {
            const int width = 300, height = 60; var c = new Paint(width, height, white);
            var price = Words("210.000 kr", 16, new(10, 8), ink); c.Add(price);
            var p = c.Ink(price);
            var place = Words("Tind", 11, new(10, p.Y + p.Height + 3), ink); c.Add(place);
            var l = c.Ink(place);
            var units = new[]
            {
                new TextUnit("u1", "210.000 kr", p, [p], [p], p.Height, AnnotationAlign.Left),
                new TextUnit("u2", "Tind", l, [l], [l], l.Height, AnnotationAlign.Left),
            };
            var result = Reconstruction.Run(c.Pixels(), width, height, units, new Dictionary<string, string> { ["u2"] = "Peaks town" }, new HashSet<string> { "u1" }, null);
            var r = result.Units.First(u => u.Unit.Id == "u2");
            check(r is { Status: UnitStatus.Replaced, Text: { } t } && (int)t.Box.X == l.X && t.Box.X + t.Box.Width > l.X + l.Width,
                $"3.6.1 Stage 7: a piece's margin that touches the next line doesn't stop that line's translation running on to the right ({r.Status} at {r.Text?.Box.X:0}, old text {l.X}..{l.X + l.Width})");
        }
    }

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
        (string Languages, string Note, bool Uncertain) Read(string[] lines)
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
            return (outcome.Languages, outcome.Note ?? "", outcome.Uncertain);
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
        // 3.6.1 DEF-04 (after review): the letter statistics (TextLanguage.Statistics) on plain text, then Automatic on
        // drawn text. None of this text is in a fixture or was used to make the profiles or to set their margins.
        string? Top(string text) => TextLanguage.Statistics(text) is { Enough: true } e ? e.Code : null;
        check(Top("Bitte warten Sie, bis der Vorgang abgeschlossen ist und die Daten gespeichert wurden") == "deu"
            && Top("Hon skickade ett brev till sin vän i staden förra veckan och fick svar idag") == "swe"
            && Top("Hon skickade ett brev till sin van i staden forra veckan och fick svar idag") == "swe"
            && Top("Wyloguj Zaloguj Szukaj Wstecz Dalej Zamknij Pobierz Usuń Edytuj Kopiuj") == "pol"
            && Top("The quick reply was sent to everyone in the project channel this morning") == "eng",
            "3.6.1 DEF-04: the letter statistics name German with ordinary letters, Swedish with and without its own letters, short Polish labels and English");
        check(TextLanguage.Statistics("Откройте настройки перед началом работы") is null && TextLanguage.Statistics("今日はとても良い天気です") is null
            && TextLanguage.Statistics("Save") is not { Enough: true } && TextLanguage.Statistics("Cancel  OK") is not { Enough: true },
            "3.6.1 DEF-04: the letter statistics say nothing about text with no Latin letters, and too little about a word or two");
        check(TextLanguage.Statistics("Ring til kundeservice hvis du har spørsmål om bestillingen din") is { Enough: true, Clear: false } dn
            && dn.Ranked.Take(3).Any(r => r.Code == "dan") && dn.Ranked.Take(3).Any(r => r.Code == "nor"),
            "3.6.1 DEF-04: Danish-or-Norwegian text is not made clear by the statistics: both stay in the running");
        using (var profiles = typeof(TextLanguage).Assembly.GetManifestResourceStream("language-profiles.txt"))
            check(profiles is { Length: > 100_000 and < 400_000 }, $"3.6.1 DEF-04: the language profiles are compact ({profiles?.Length ?? 0} bytes, under 400 KB)");
        void Expect(string what, string[] lines, string languages, bool? uncertain = null, string? said = null)
        {
            var r = Read(lines);
            check(r.Languages == languages && (uncertain is null || r.Uncertain == uncertain) && (said is null || r.Note.Contains(said)),
                $"3.6.1 DEF-04: {what} (read as {r.Languages}, {(r.Uncertain ? "uncertain" : "certain")})");
        }
        bool Has(params string[] codes) => codes.All(installed.Contains);
        Expect("confident English stays English, certain, in one reading", ["Remember to back up your work every evening", "The printer on the second floor is out of paper"], "eng", false);
        if (Has("deu")) Expect("German written mostly in ordinary letters is read with German although English read it confidently", ["Bitte warten Sie einen Moment", "Die Anmeldung war nicht erfolgreich", "Versuchen Sie es mit einem anderen Benutzernamen"], "deu+eng", false);
        if (Has("swe")) Expect("Swedish without its own letters is read with Swedish", ["Skicka ett nytt meddelande till gruppen", "Det gick inte att hitta sidan", "Prova att starta om programmet"], "swe+eng");
        if (Has("pol")) Expect("short Polish interface labels are read with Polish", ["Wyloguj", "Szukaj", "Zamknij okno", "Edytuj profil", "Pobierz"], "pol+eng");
        if (Has("fra")) Expect("a mixed English and French screen is read with French and English together", ["Home   Search   Help", "Recent files", "Impossible de joindre le serveur pour le moment", "Veuillez patienter quelques minutes"], "fra+eng");
        if (Has("fra")) Expect("a single short French word is too little to tell: said, and left for the user to correct", ["Fermer"], "eng", true, "too little text");
        if (Has("dan", "nor") && Read(["Vælg en skabelon for at oprette et nyt dokument", "Dine filer er blevet uploadet til den delte mappe", "Faktureringsadresse og betalingsmetode", "Log ud af alle andre enheder"]) is var dk)
            check(dk.Languages is "dan+eng" or "nor+eng" && dk.Uncertain && dk.Note.Contains("could also be"), $"3.6.1 DEF-04: Danish-or-Norwegian text is read with one of them and says it could be the other (read as {dk.Languages}, {(dk.Uncertain ? "uncertain" : "certain")}: {dk.Note})");
        var english = Read(["Please read the notes before you start", "Your settings were saved"]);
        check(english.Languages.Split('+').Contains("eng") && !english.Note.Contains("found"), $"3.6.1 DEF-04: clear English text is read in one pass, with no script probe (read as {english.Languages})");
    }
}
