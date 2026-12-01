// 3.6.0 candidate 2: the owner's hand test of candidate 1 found Translate said Icelandic web pages were "already in
// English": with the OCR language on Automatic and Windows in English, OCR read with the English pack only and the
// translation took its source language from that pack. These checks hold the fix: the language comes from the words.
// `--ocr-probe <picture>` prints what each reading makes of a picture.
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TinyRedaction.Core;
using TinyRedaction.Desktop;
using TinyRedaction.Desktop.Ocr;
using TinyRedaction.Desktop.Translation;

internal static class Release360Rc2Checks
{
    // What candidate 1 read from the owner's einkamal.is search box with the English pack (no ð or þ left).
    private const string IcelandicReadAsEnglish = "Eg vil finna... Konur ~ dGaldrinum 1g ~ til 40 ~ 4 A llulandinu ~ var tengd/ur_ Si asta manud ~ og villeiga | | Stefnum t | | Vindtta/Spjall {| | Skyndikynni LEITA @Hxeds @pbyngd @Har @Myndir @ BDSM O@Notandanafn ~ Kynhneigd";
    // ... and with Icelandic + English.
    private const string IcelandicRead = "Ég vil finna... Konur v á aldrinum 18 v til 40 v á Á öllu landinu ~ var tengd/ur Síðasta mánuð ~ og vill eiga | | Stefnumót | | Vinátta / Spjall | | Skyndikynni LEITA Hæð Þyngd Hár Myndir BDSM Notandanafn Kynhneigð";

    public static void Run(string output, Action<bool, string> check)
    {
        check(TextLanguage.Identify(IcelandicReadAsEnglish) == "isl", "3.6.0 c2: Icelandic read with the English pack is still found to be Icelandic");
        check(TextLanguage.Identify(IcelandicRead) == "isl", "3.6.0 c2: Icelandic read with the Icelandic pack is Icelandic");
        check(TextLanguage.Identify("Hvernig get ég skráð mig inn? Það er ekki hægt að leita núna.") == "isl", "3.6.0 c2: an Icelandic sentence is Icelandic");
        check(TextLanguage.Identify("Open the file and save it to your folder. Search for more of what you want.") == "eng", "3.6.0 c2: an English sentence is English");
        check(TextLanguage.Identify("Jeg ved ikke hvad der skete efter mødet, men vi kan tale om det af og til.") == "dan", "3.6.0 c2: a Danish sentence is Danish");
        check(TextLanguage.Identify("Jag vill hitta en bok och det är inte svårt att söka efter den.") == "swe", "3.6.0 c2: a Swedish sentence is Swedish");
        check(TextLanguage.Identify("Ich möchte ein Buch finden, und es ist nicht schwer, danach zu suchen.") == "deu", "3.6.0 c2: a German sentence is German");
        check(TextLanguage.Identify("Je voudrais trouver un livre et ce n’est pas difficile de le rechercher dans la liste.") == "fra", "3.6.0 c2: a French sentence is French");
        check(TextLanguage.Identify("Я хочу найти книгу") == "rus" && TextLanguage.Identify("本を探したいです") == "jpn", "3.6.0 c2: Russian and Japanese are told by their letters");
        check(TextLanguage.Identify("Settings") == null && TextLanguage.Identify("18 40 BDSM") == null && TextLanguage.Identify("") == null,
            "3.6.0 c2: a word or two that could be any language says nothing (OCR's own choice stays)");
        check(TranslationLanguages.FromText(IcelandicReadAsEnglish) == "is" && TranslationLanguages.FromText("Open the file and save it to your folder.") == "en",
            "3.6.0 c2: translation takes its source language from the words");
        var installed = OcrLanguages.Installed();
        var guesses = OcrService.Guesses(IcelandicReadAsEnglish, installed, "eng");
        check(guesses.Count is >= 1 and <= OcrService.AutomaticGuesses && guesses[0] == "isl+eng",
            "3.6.0 c2: Automatic OCR reads again with Icelandic + English when the English reading's words are Icelandic (" + string.Join(", ", guesses) + ")");
        check(OcrService.Guesses("Open the file and save it to your folder.", installed, "eng").Count == 0, "3.6.0 c2: English text read in English is not read again");

        // The owner's path: OCR and the source language both on Automatic, translating to English.
        var savedPath = AppSettings.Path;
        AppSettings.Path = Path.Combine(output, "c2-settings.json"); if (File.Exists(AppSettings.Path)) File.Delete(AppSettings.Path);
        var temp = Path.Combine(output, "c2-temp"); if (Directory.Exists(temp)) Directory.Delete(temp, true); Directory.CreateDirectory(temp);
        var previousClipboard = ClipboardRetry.Text();
        var controller = new CaptureController(new ManagedPolicy(), false, temp);
        controller.EditorFactory = () => new MainWindow(controller.Policy) { WindowState = WindowState.Normal, Width = 1240, Height = 800, Left = -20000, Top = 0, ShowInTaskbar = false, ConfirmKeepQuestion = (_, _, _) => true };
        controller.Ask = (_, _, _) => true;
        var errors = new List<string>(); controller.ErrorShown = (_, text) => errors.Add(text);
        var service = new Release360M4Checks.StandIn(false);
        controller.TranslationProviderOverride = () => service;
        TranslationReview? reviewed = null;
        controller.AnswerTranslationReview = r => { reviewed = r; return true; };
        try
        {
            controller.Start();
            controller.Settings.OcrAction = OcrAction.CopyText; // 3.6.0 release: Translate Text is the default now; these checks start from Copy Text.
            controller.Bar!.Left = -20000;
            controller.Settings.TranslationReviewBeforeSend = true; // Candidate 5: off by default; these checks look at the review.
            controller.SetOutput(CaptureOutput.Editor);
            var icelandic = Picture(["Ég vil finna konur á aldrinum 18 til 40", "Síðasta mánuð og vill eiga stefnumót", "Hæð Þyngd Hár Myndir Notandanafn"]);
            Wait(() => controller.DeliverAsync(icelandic));
            var editor = controller.Editor!;
            controller.Settings.OcrLanguage = AppSettings.AutomaticOcrLanguage; controller.Settings.TranslationSource = TranslationLanguages.Automatic; controller.Settings.TranslationTarget = "en";
            var tabs = controller.Tabs.Count; var ok = false;
            Wait(async () => ok = await controller.TranslateTextAsync(editor, icelandic, null, AppSettings.AutomaticOcrLanguage, "en"));
            check(ok && errors.Count == 0 && reviewed?.Source == "is" && controller.Tabs.Count == tabs + 1 && service.Calls == 1,
                "3.6.0 c2: Translate with OCR on Automatic translates an Icelandic picture from Icelandic, not \"already in English\" (" + (reviewed?.Source ?? string.Join(" | ", errors)) + ")");

            // English text with English as the target is still refused, and says why.
            errors.Clear(); reviewed = null; tabs = controller.Tabs.Count;
            var english = Picture(["Open the file and save it to your folder.", "Search for more of what you want here."]);
            Wait(async () => ok = await controller.TranslateTextAsync(editor, english, null, AppSettings.AutomaticOcrLanguage, "en"));
            check(!ok && reviewed == null && controller.Tabs.Count == tabs && errors.Count == 1 && errors[0].Contains("already in English"),
                "3.6.0 c2: English text with English as the target is refused as already in English (" + string.Join(" | ", errors) + ")");

            // 3.6.1 DEF-05: a word too short to tell, read in English by Automatic, is not "already in English": the review
            // is shown (even turned off), says TRT is not sure, and the language the user chooses there is used. Left as
            // English, nothing is translated and the message says how to correct it. The provider is never changed.
            controller.Settings.TranslationReviewBeforeSend = false;
            var shortWord = Picture(["Annuler"]);
            errors.Clear(); reviewed = null; tabs = controller.Tabs.Count; var calls = service.Calls;
            controller.AnswerTranslationReview = r => { reviewed = r; r.Source = "fr"; return true; };
            Wait(async () => ok = await controller.TranslateTextAsync(editor, shortWord, null, AppSettings.AutomaticOcrLanguage, "en"));
            check(reviewed is { SourceUncertain: true } && ok && errors.Count == 0 && service.Calls == calls + 1 && controller.Tabs.Count == tabs + 1,
                $"3.6.1 DEF-05: an unsure source equal to the target opens the review (turned off) and the language chosen there is used (review {(reviewed == null ? "not shown" : "shown, unsure " + reviewed.SourceUncertain)}; {string.Join(" | ", errors)})");
            errors.Clear(); reviewed = null; tabs = controller.Tabs.Count; calls = service.Calls;
            controller.AnswerTranslationReview = r => { reviewed = r; return true; };
            Wait(async () => ok = await controller.TranslateTextAsync(editor, shortWord, null, AppSettings.AutomaticOcrLanguage, "en"));
            check(reviewed != null && !ok && service.Calls == calls && controller.Tabs.Count == tabs && errors.Count == 1 && errors[0].Contains("Choose the language of the text"),
                "3.6.1 DEF-05: an unsure source left as the target in the review sends nothing and says how to correct it (" + string.Join(" | ", errors) + ")");
            controller.Settings.TranslationReviewBeforeSend = true;
            controller.AnswerTranslationReview = r => { reviewed = r; return true; };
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

    private static BitmapSource Picture(string[] lines)
    {
        const double size = 22; const int width = 640;
        var height = (int)(40 + lines.Length * size * 1.8);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            for (var i = 0; i < lines.Length; i++)
                dc.DrawText(new FormattedText(lines[i], CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, Brushes.Black, 1), new Point(10, 10 + i * size * 1.8));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual); bitmap.Freeze();
        return bitmap;
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
    private static void Wait(Func<Task> operation)
    {
        Task? task = null; var frame = new DispatcherFrame(); var deadline = DateTime.UtcNow.AddMinutes(2);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        timer.Tick += (_, _) => { if (task?.IsCompleted == true || DateTime.UtcNow >= deadline) frame.Continue = false; };
        Dispatcher.CurrentDispatcher.BeginInvoke(() => { task = operation(); }); timer.Start(); Dispatcher.PushFrame(frame); timer.Stop();
        if (task?.IsCompleted != true) throw new TimeoutException("Candidate 2 check timed out.");
        task.GetAwaiter().GetResult();
    }

    public static void Probe(string picture)
    {
        var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.UriSource = new Uri(Path.GetFullPath(picture)); image.EndInit(); image.Freeze();
        using var service = new OcrService(new ManagedPolicy());
        foreach (var setting in new[] { "auto", "eng", "isl+eng", "isl" })
        {
            var o = service.ReadAsync(image, setting, true, null, CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine($"== {setting}: read as {o.Languages}, score {OcrService.Score(o.Result):0.#}, note: {o.Note}");
            Console.WriteLine(OcrDocument.TextOf(o.Result));
        }
    }
}
