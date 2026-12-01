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
using System.Windows.Threading;
using TinyRedaction.Core;
using TinyRedaction.Desktop;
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
}
