// 3.6.0 checks. M2: OCR from the capture bar and the editor (specs/03 M2, specs/04). The model parts (policy, settings,
// languages, text layout, splitting, the confirmation's place) are checked directly; the editor is driven end to end
// with the bundled engine: a selection freezes the composited pixels, a change after it makes them stale, Confirm OCR
// opens a new tab of black 16-pixel text on white and copies the text, and cancel, empty results and policy change nothing.
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TinyRedaction.Core;
using TinyRedaction.Desktop;
using TinyRedaction.Desktop.Ocr;
using Drawing = System.Drawing;

internal static class Release360M2Checks
{
    public static void Run(string output, Action<bool, string> check)
    {
        var watch = Stopwatch.StartNew();
        // Every check runs and each failure is printed, then the first one stops the run as usual.
        var failures = new List<string>();
        void Soft(bool ok, string name) { if (ok) check(true, name); else { failures.Add(name); Console.WriteLine($"FAILED (3.6.0 M2): {name}"); } }
        Policy(Soft);
        Settings(Soft);
        Languages(Soft);
        Layout(Soft);
        Placement(Soft);
        Ui(output, Soft);
        if (failures.Count > 0) check(false, $"{failures.Count} of the 3.6.0 M2 checks; first: {failures[0]}");
        Console.WriteLine($"3.6.0 M2 OCR checks took {watch.ElapsedMilliseconds} ms");
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
    private static void Wait(Func<Task> operation)
    {
        Task? task = null; var frame = new DispatcherFrame(); var deadline = DateTime.UtcNow.AddMinutes(2);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        timer.Tick += (_, _) => { if (task?.IsCompleted == true || DateTime.UtcNow >= deadline) frame.Continue = false; };
        Dispatcher.CurrentDispatcher.BeginInvoke(() => { task = operation(); }); timer.Start(); Dispatcher.PushFrame(frame); timer.Stop();
        if (task?.IsCompleted != true) throw new TimeoutException("OCR check timed out.");
        task.GetAwaiter().GetResult();
    }
    private static void Until(Func<bool> done) => Wait(async () => { while (!done()) await Task.Delay(25); });
    private static bool Throws<T>(Action action) where T : Exception { try { action(); return false; } catch (T) { return true; } }

    // ---- Managed policy (specs/04) -----------------------------------------------------------------------------------
    private static void Policy(Action<bool, string> check)
    {
        static string Json(int schema, string controls) => $"{{\"schemaVersion\":{schema},\"policyId\":\"org\",\"policyVersion\":\"1\",\"controls\":{{{controls}}}}}";
        const string all = "\"disableOcr\":true,\"disableTranslation\":true,\"disableOnlineTranslation\":true,\"disableAutomaticOcrClipboard\":true,\"disableExternalModelDownloads\":true";
        check(Throws<InvalidDataException>(() => ManagedPolicy.Parse(Json(1, "\"disableOcr\":true"))), "3.6.0 policy: schema 1 does not know the OCR controls (refused, fail closed)");
        check(ManagedPolicy.Parse(Json(2, all)) is { DisableOcr: true, DisableTranslation: true, DisableOnlineTranslation: true, DisableAutomaticOcrClipboard: true, DisableExternalModelDownloads: true },
            "3.6.0 policy: schema 2 reads all five new controls");
        check(ManagedPolicy.Parse(Json(2, "")) is { DisableOcr: false, DisableAutomaticOcrClipboard: false } && ManagedPolicy.Parse(Json(1, "\"disableSourceDeletion\":true")).DisableSourceDeletion,
            "3.6.0 policy: controls left out are off, and schema 1 files still load");
        check(Throws<InvalidDataException>(() => ManagedPolicy.Parse(Json(3, ""))) && Throws<InvalidDataException>(() => ManagedPolicy.Parse(Json(2, "\"disableOcr\":\"yes\"")))
            && Throws<InvalidDataException>(() => ManagedPolicy.Parse(Json(2, "\"disableOcr\":true,\"disableOcr\":false"))),
            "3.6.0 policy: an unknown schema, a non-Boolean or a repeated control is refused");

        var off = new ManagedPolicy(DisableOcr: true);
        check(!OcrAuthorization.Allowed(off) && OcrAuthorization.Allowed(new()) && Throws<UnauthorizedAccessException>(() => OcrAuthorization.Demand(off)), "3.6.0 policy: the one OCR authorisation refuses under DisableOCR");
        var refused = false;
        using (var service = new OcrService(off))
            try { Wait(() => service.ReadAsync(OcrSelfTest.Sample(), "eng", false, null, default)); } catch (UnauthorizedAccessException) { refused = true; }
        check(refused, "3.6.0 policy: the OCR service itself refuses under DisableOCR, before reading anything");
        var on = new AppSettings { OcrCopyText = true }; var no = new AppSettings { OcrCopyText = false };
        check(OcrAuthorization.CopiesText(new(), on) && !OcrAuthorization.CopiesText(new(), no) && !OcrAuthorization.CopiesText(new(DisableAutomaticOcrClipboard: true), on) && !OcrAuthorization.CopiesText(new(DisableAutomaticOcrClipboard: true), no),
            "3.6.0 policy: the text is copied only when the setting is on and policy allows it");
    }

    // ---- Settings and their migration ------------------------------------------------------------------------------
    private static void Settings(Action<bool, string> check)
    {
        var bar = AppSettings.DefaultBarButtons.ToList();
        check(bar.IndexOf("Ocr") == bar.IndexOf("Recorder") + 1, "3.6.0 settings: OCR is on the capture bar by default, straight after the Screen Recorder");
        var tools = AppSettings.DefaultEditorToolbar.ToList();
        check(!tools.Contains("TranslateTool") && tools.IndexOf("CompareButton") == tools.IndexOf("OcrTool") + 1 && tools[tools.IndexOf("OcrTool") - 1] == ">" && tools[tools.IndexOf("OcrTool") - 3] == "NavBarButton",
            "3.6.0 release settings: OCR and Compare start the right-hand side of the editor's toolbar, after Nav Bar (owner's exported settings; c5: Translate is one of OCR's choices)");
        var fresh = new AppSettings();
        check(fresh is { OcrLanguage: AppSettings.AutomaticOcrLanguage, OcrCopyText: true, OcrEnlargeSmallText: true }, "3.6.0 settings: OCR starts on Automatic, copying the text, enlarging small text");

        var old = AppSettings.Parse(JsonSerializer.Serialize(new { BarButtons = new[] { "Region", "Recorder", "Editor" } }));
        check(old.BarButtons.SequenceEqual(["Region", "Timer", "Recorder", "Ocr", "Editor"]), "3.6.0 settings: a settings file from before 3.6.0 gets OCR after the Screen Recorder, and (3.6.6) the timer after Region (" + string.Join(",", old.BarButtons) + ")");
        var c4 = AppSettings.Parse(JsonSerializer.Serialize(new { BarButtons = new[] { "Region", "Ocr", "Translate", "Editor" }, KnownBarButtons = AppSettings.BarButtonIds.Append("Translate").ToArray(), EditorToolbar = new[] { "OcrTool", "TranslateTool", "CropTool" } }));
        check(c4.BarButtons.SequenceEqual(["Region", "Ocr", "Editor"]) && !c4.EditorToolbar.Contains("TranslateTool") && c4.EditorToolbar.IndexOf("CompareButton") == c4.EditorToolbar.IndexOf("OcrTool") + 1,
            "3.6.0 c5 settings: a candidate's saved Translate buttons are dropped (Translate is one of OCR's choices)");
        check(new AppSettings().OcrAction == OcrAction.TranslatePicture && AppSettings.Parse("{\"OcrAction\":\"TranslatePicture\"}").OcrAction == OcrAction.TranslatePicture
            && AppSettings.Parse("{\"OcrAction\":\"Bogus\"}").OcrAction == OcrAction.TranslatePicture && AppSettings.Parse("{\"OcrAction\":7}").OcrAction == OcrAction.TranslatePicture
            && AppSettings.Parse("{\"OcrAction\":\"CopyText\"}").OcrAction == OcrAction.CopyText,
            "3.6.2 release settings: OCR starts on Translate Picture (owner's exported settings); the last choice is kept, and an unknown one goes back to Translate Picture");
        var hidden = AppSettings.Parse(JsonSerializer.Serialize(new { BarButtons = new[] { "Region", "Recorder", "Editor" }, KnownBarButtons = AppSettings.BarButtonIds }));
        check(!hidden.BarButtons.Contains("Ocr"), "3.6.0 settings: OCR hidden by the user (a 3.6.0 file) stays hidden");
        check(AppSettings.Parse(JsonSerializer.Serialize(new { OcrLanguage = "klingon" })).OcrLanguage == AppSettings.AutomaticOcrLanguage
            && AppSettings.Parse(JsonSerializer.Serialize(new { OcrLanguage = "eng+eng" })).OcrLanguage == AppSettings.AutomaticOcrLanguage
            && AppSettings.Parse(JsonSerializer.Serialize(new { OcrLanguage = "isl+eng" })).OcrLanguage == "isl+eng",
            "3.6.0 settings: an unknown or repeated OCR language goes back to Automatic; a valid one is kept");
        var cleaned = AppSettings.CleanToolbar(AppSettings.DefaultEditorToolbar.Where(id => id is not "OcrTool"));
        check(cleaned.IndexOf("CompareButton") == cleaned.IndexOf("OcrTool") + 1, "3.6.0 settings: a toolbar saved before 3.6.0 gets OCR beside Compare");
        // Candidate 6: a candidate's toolbar with OCR where candidates 1-5 put it (before Crop) gets it moved beside Compare once;
        // a toolbar saved by candidate 6 or later, or arranged otherwise, is kept.
        string[] c5Toolbar = ["OpenButton", "|", "FreehandTool", "|", "OcrTool", "CropTool", "ResizeButton", "|", "PanTool", "NavBarButton", "CompareButton", "|", ">", "PanelButton"];
        var moved = AppSettings.Parse(JsonSerializer.Serialize(new { EditorToolbar = c5Toolbar })).EditorToolbar;
        var keptC6 = AppSettings.Parse(JsonSerializer.Serialize(new { EditorToolbar = c5Toolbar, TranslationReview = false })).EditorToolbar;
        var arranged = AppSettings.Parse(JsonSerializer.Serialize(new { EditorToolbar = new[] { "OcrTool", "OpenButton", "CropTool", "NavBarButton", "CompareButton" } })).EditorToolbar;
        var movedAt = moved.IndexOf("OcrTool");
        check(movedAt >= 2 && moved[movedAt + 1] == "CompareButton" && moved[movedAt - 1] == "|" && moved[movedAt - 2] == "NavBarButton" && moved.IndexOf("CropTool") == moved.IndexOf("FreehandTool") + 2
            && keptC6.IndexOf("CropTool") == keptC6.IndexOf("OcrTool") + 1 && arranged.IndexOf("OcrTool") == 0,
            $"3.6.0 c6 settings: a candidate's OCR before Crop moves beside Compare once; a newer or rearranged toolbar is kept ({string.Join(",", moved)})");
        // Candidate 6 (owner): Show Me the Text Before It Is Translated off, also for settings an earlier candidate saved with it on.
        var reviewOld = AppSettings.Parse("{\"TranslationReviewBeforeSend\":true}");
        var reviewOn = new AppSettings { TranslationReviewBeforeSend = true }.Copy();
        var reviewJson = JsonSerializer.Serialize(reviewOn);
        check(!new AppSettings().TranslationReviewBeforeSend && !reviewOld.TranslationReviewBeforeSend && AppSettings.Parse(reviewJson).TranslationReviewBeforeSend
            && reviewJson.Contains("\"TranslationReview\":true") && !reviewJson.Contains("TranslationReviewBeforeSend"),
            "3.6.0 c6 settings: review before sending is off by default, an earlier candidate's saved 'on' is not read, and a choice saved now is kept");
        var copy = new AppSettings { OcrLanguage = "deu", OcrCopyText = false }.Copy();
        var round = AppSettings.Parse(JsonSerializer.Serialize(copy));
        check(round is { OcrLanguage: "deu", OcrCopyText: false }, "3.6.0 settings: the OCR choices are saved and read back");
    }

    private static void Languages(Action<bool, string> check)
    {
        check(OcrLanguages.ProviderCode("isl") == "is" && OcrLanguages.ProviderCode("nor") == "no" && OcrLanguages.ProviderCode("chi_sim") != OcrLanguages.ProviderCode("chi_tra"),
            "3.6.0 languages: Tesseract codes map to the right language tags (Icelandic is, Simplified and Traditional Chinese apart)");
        check(OcrLanguages.IsValidSetting("auto") && OcrLanguages.IsValidSetting("isl+eng") && !OcrLanguages.IsValidSetting("isl+eng+deu+fra") && !OcrLanguages.IsValidSetting("xyz") && !OcrLanguages.IsValidSetting(""),
            "3.6.0 languages: a setting is Automatic or one to three known languages");
        check(OcrLanguages.DisplayName("auto") == "Automatic" && OcrLanguages.DisplayName("isl+eng") == "Icelandic + English", "3.6.0 languages: names shown");
        var choices = OcrLanguages.Choices();
        check(choices[0] == ("auto", "Automatic") && OcrLanguages.All.All(l => choices.Any(c => c.Setting == l.Code)), "3.6.0 languages: Automatic, then every bundled language, is offered");
    }

    // ---- The text and its layout -----------------------------------------------------------------------------------
    private static RecognizedWord W(string text, float confidence = 92) => new(text, new Int32Rect(0, 0, 10, 10), confidence);
    private static RecognizedLine L(int id, bool paragraph, params RecognizedWord[] words) => new(id, string.Join(' ', words.Select(w => w.Text)), default, words, paragraph);
    private static RecognitionResult R(params RecognizedBlock[] blocks) => new(100, 100, default, "eng", "", 90, blocks, [], default, default);

    private static void Layout(Action<bool, string> check)
    {
        // Blocks listed out of reading order; a paragraph inside the first.
        var result = R(new RecognizedBlock(0, 1, default, [L(3, true, W("Second"), W("block"))]),
                       new RecognizedBlock(1, 0, default, [L(0, true, W("Hello"), W("world", 40)), L(1, false, W("next"), W("line")), L(2, true, W("New"), W("para"))]));
        var ranges = new List<(int Start, int Length)>();
        var text = OcrDocument.TextOf(result, ranges);
        check(text == "Hello world\nnext line\n\nNew para\n\nSecond block", "3.6.0 text: reading order kept, lines on their own lines, a blank line between paragraphs and blocks");
        check(ranges.SequenceEqual([(6, 5)]), "3.6.0 text: a word the engine was unsure of is marked where it is in the text");

        var doc = OcrDocument.Build(result)!;
        check(doc is { Annotations.Count: 1, UncertainWords: 1 } && doc.Annotations[0] is { Kind: AnnotationKind.Text, FontSize: 16, Color: "#000000", FontFamily: "Segoe UI" } && doc.Annotations[0].Text == text,
            "3.6.0 text: the result is one editable black 16-pixel (12 pt) text item");
        var a = doc.Annotations[0].Box;
        check(a.X == OcrDocument.Margin && a.Y == OcrDocument.Margin && doc.Width >= a.X + a.Width + OcrDocument.Margin - 1 && doc.Height >= a.Y + a.Height + OcrDocument.Margin - 1 && doc.Width <= NewPictureWindow.MaxSide,
            $"3.6.0 text: the white picture fits the text with margins ({doc.Width}×{doc.Height})");
        check(doc.Uncertain.TryGetValue(doc.Annotations[0].Id, out var marked) && marked.SequenceEqual([(6, 5)]), "3.6.0 text: the unsure word is shaded in its text item");

        // The 10,000-character limit: split, never cut.
        var words = string.Join(' ', Enumerable.Range(0, 5000).Select(i => "word" + i));
        var pieces = OcrDocument.Split(words, Annotation.MaxTextLength);
        static bool Whole(string all, List<(string Text, int Start)> parts)
        {
            var at = 0;
            foreach (var (t, start) in parts)
            {
                if (start < at || all.Substring(start, t.Length) != t || !string.IsNullOrWhiteSpace(all[at..start]) && start != at) return false;
                at = start + t.Length;
            }
            return at == all.Length;
        }
        check(pieces.Count > 1 && pieces.All(p => p.Text.Length <= Annotation.MaxTextLength) && Whole(words, pieces) && pieces.Sum(p => p.Text.Length) == words.Length - (pieces.Count - 1),
            "3.6.0 text: a long text is split at spaces into items of at most 10,000 characters; only the breaks are left out");
        var solid = new string('x', 25_000);
        var hard = OcrDocument.Split(solid, Annotation.MaxTextLength);
        check(hard.Select(p => p.Text.Length).SequenceEqual([10_000, 10_000, 5_000]) && string.Concat(hard.Select(p => p.Text)) == solid, "3.6.0 text: text with no break is split exactly, losing nothing");
        var emoji = "a" + string.Concat(Enumerable.Repeat("😀", 6000));
        var pairs = OcrDocument.Split(emoji, Annotation.MaxTextLength);
        check(string.Concat(pairs.Select(p => p.Text)) == emoji && pairs.All(p => !char.IsHighSurrogate(p.Text[^1])), "3.6.0 text: a split never breaks a character in two");
        var paragraphs = string.Join("\n\n", Enumerable.Range(0, 300).Select(i => new string('p', 60) + i));
        var byPara = OcrDocument.Split(paragraphs, Annotation.MaxTextLength);
        check(byPara.Count > 1 && byPara.All(p => !p.Text.StartsWith('\n') && !p.Text.EndsWith('\n')) && Whole(paragraphs, byPara), "3.6.0 text: a split prefers a paragraph break");

        var many = OcrDocument.Build(string.Join("\n\n", Enumerable.Range(0, 150).Select(i => new string('q', 70))), []);
        check(many is { Annotations.Count: > 1 } && many.Height <= NewPictureWindow.MaxSide && string.Join("\n\n", many.Annotations.Select(x => x.Text)) == many.Text,
            $"3.6.0 text: a long result is stacked as several text items on one picture, none lost ({many?.Annotations.Count} items, {many?.Height} px)");
        check(OcrDocument.Build(string.Join("\n", Enumerable.Range(0, 5000).Select(i => "line " + i)), []) == null, "3.6.0 text: text too long for one picture is refused, not cut short");
    }

    private static void Placement(Action<bool, string> check)
    {
        var monitor = new Drawing.Rectangle(0, 0, 1000, 800); var size = new Drawing.Size(200, 40);
        check(CaptureOverlay.PlaceBelow(new(100, 100, 300, 200), size, monitor, 10) == new Drawing.Point(150, 310), "3.6.0 confirmation: centred just below the selection");
        check(CaptureOverlay.PlaceBelow(new(100, 700, 300, 90), size, monitor, 10) == new Drawing.Point(150, 650), "3.6.0 confirmation: above the selection when there is no room below");
        check(CaptureOverlay.PlaceBelow(new(0, 0, 1000, 800), size, monitor, 10) == new Drawing.Point(400, 750), "3.6.0 confirmation: inside the bottom edge when the selection fills the screen");
        check(CaptureOverlay.PlaceBelow(new(950, 100, 40, 40), size, monitor, 10) == new Drawing.Point(790, 150), "3.6.0 confirmation: kept on the screen at its edges");
        var second = new Drawing.Rectangle(1000, 0, 800, 600);
        check(second.Contains(new Drawing.Rectangle(CaptureOverlay.PlaceBelow(new(1700, 550, 90, 40), size, second, 10), size)), "3.6.0 confirmation: kept on the selection's own monitor");
    }

    // ---- The editor, the capture bar and Settings ------------------------------------------------------------------
    private static void Ui(string output, Action<bool, string> check)
    {
        var savedPath = AppSettings.Path;
        AppSettings.Path = Path.Combine(output, "ocr-settings.json"); if (File.Exists(AppSettings.Path)) File.Delete(AppSettings.Path);
        var temp = Path.Combine(output, "ocr-temp"); if (Directory.Exists(temp)) Directory.Delete(temp, true); Directory.CreateDirectory(temp);
        var previousClipboard = ClipboardRetry.Text();
        var controller = new CaptureController(new ManagedPolicy(), false, temp);
        controller.EditorFactory = () => new MainWindow(controller.Policy) { WindowState = WindowState.Normal, Width = 1240, Height = 800, Left = -20000, Top = 0, ShowInTaskbar = false, ConfirmKeepQuestion = (_, _, _) => true };
        controller.Ask = (_, _, _) => true;
        var errors = new List<string>(); controller.ErrorShown = (_, text) => errors.Add(text);
        try
        {
            controller.Start();
            controller.Settings.OcrAction = OcrAction.CopyText; // 3.6.0 release: Translate Text is the default now; these checks start from Copy Text.
            var bar = controller.Bar!; bar.Left = -20000; bar.UpdateLayout();
            var ocrButton = (Button)bar.FindName("OcrButton");
            check(ocrButton.IsVisible && (string)ocrButton.ToolTip == "OCR: Capture Text from a Selection", "3.6.0 bar: the OCR button is shown, with its tooltip");

            // Cancelling the capture screen: nothing read, no tab, the clipboard untouched.
            Clipboard.SetText("before OCR");
            controller.AnswerOcrOverlay = overlay => { check(overlay.OcrLanguages is { Count: > 1 } && overlay.OcrLanguage == "auto", "3.6.0 bar: the capture screen offers the languages, starting from the setting"); return false; };
            Wait(controller.CaptureOcrAsync);
            check(controller.Tabs.Count == 0 && ClipboardRetry.Text() == "before OCR" && errors.Count == 0 && controller.LastOcrText == null, "3.6.0 bar: cancelling OCR changes nothing (no tab, no clipboard change)");

            // The editor.
            controller.SetOutput(CaptureOutput.Editor);
            var sample = OcrSelfTest.Sample();
            Wait(() => controller.DeliverAsync(sample));
            Clipboard.SetText("before OCR"); // Every screenshot is also copied (0.13.0).
            var editor = controller.Editor!;
            T E<T>(string name) => (T)editor.FindName(name);
            var preview = E<PreviewSurface>("Preview"); var tool = E<Button>("OcrTool"); var popup = E<Border>("OcrPopup");
            var tools = ((Panel)tool.Parent).Children.OfType<Button>().ToList();
            check(tool.IsEnabled && tool.IsVisible && (string)tool.ToolTip == "OCR: Capture Text from a Selection" && tools.IndexOf(tool) + 1 == tools.IndexOf(E<Button>("CompareButton")),
                "3.6.0 editor: OCR is on the toolbar before Compare (c6; c5: Translate is one of its choices), with its tooltip");
            controller.Settings.OcrLanguage = "eng";
            tool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            check(preview.Tool == "Ocr" && preview.OcrArea == null && popup.Visibility != Visibility.Visible, "3.6.0 editor: OCR starts with no selection and no confirmation");

            var whole = new MediaRect(0, 0, sample.PixelWidth, sample.PixelHeight);
            // On the UI thread's own context, as a real drag is.
            void Choose() => Wait(() => { preview.ChooseOcrArea(whole); return Task.CompletedTask; });
            Choose();
            Until(() => editor.OcrSnapshotPixels != null); Pump();
            var frozen = editor.OcrSnapshotPixels!;
            check(frozen.IsFrozen && frozen.PixelWidth == sample.PixelWidth && frozen.PixelHeight == sample.PixelHeight, "3.6.0 editor: the selection freezes its composited pixels at once");
            check(popup.Visibility == Visibility.Visible && E<Button>("ConfirmOcrButton").IsVisible && E<ComboBox>("OcrLanguageBox").Items.Count > 1 && editor.OcrSourceLanguage == "eng",
                "3.6.0 editor: Confirm OCR, Cancel OCR and the language appear with the selection");

            // A change after selecting: the frozen pixels no longer show the picture, so nothing is read.
            var box = new Region { Shape = RegionShape.Rectangle, Start = 0, End = 0 }; box.PutManual(0, new(2, 2, 20, 20));
            preview.Project.Regions.Add(box);
            var confirmed = true; var tabs = controller.Tabs.Count;
            Wait(async () => confirmed = await editor.ConfirmOcrAsync());
            check(!confirmed && editor.OcrSnapshotPixels == null && controller.Tabs.Count == tabs && controller.LastOcrText == null, "3.6.0 editor: a change after the selection makes it stale; nothing is read");
            preview.Project.Regions.Remove(box);

            // Escape (Cancel OCR) stops without reading.
            Choose(); Until(() => editor.OcrSnapshotPixels != null);
            editor.CancelOcrDraft(); Pump();
            check(preview.Tool != "Ocr" && editor.OcrSnapshotPixels == null && popup.Visibility != Visibility.Visible && controller.Tabs.Count == tabs && ClipboardRetry.Text() == "before OCR",
                "3.6.0 editor: Cancel OCR stops; nothing is read, copied or opened");

            // Confirm OCR: a new tab, black 16-pixel text on white, copied as plain text.
            tool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Choose(); Until(() => editor.OcrSnapshotPixels != null); Pump();
            Wait(async () => confirmed = await editor.ConfirmOcrAsync());
            var read = controller.LastOcrText ?? "";
            Console.WriteLine("3.6.0 M2 OCR read: " + read.Replace("\n", " | "));
            check(confirmed && controller.Tabs.Count == tabs + 1 && controller.Editor != editor, "3.6.0 editor: Confirm OCR opens the text in a new tab");
            check(read.Contains("Settings") && read.Contains("Save") && read.Contains('\n'), "3.6.0 editor: the text read keeps its lines");
            var shown = controller.Editor!; var result = (PreviewSurface)shown.FindName("Preview");
            check(result.Project.Annotations.Count >= 1 && result.Project.Annotations.All(a => a is { Kind: AnnotationKind.Text, FontSize: 16, Color: "#000000" }) && string.Join("\n\n", result.Project.Annotations.Select(a => a.Text)) == read,
                "3.6.0 editor: the new tab holds the text as editable black 16-pixel text");
            var white = new byte[4]; result.Image!.CopyPixels(new Int32Rect(1, 1, 1, 1), white, 4, 0);
            check(white[0] == 255 && white[1] == 255 && white[2] == 255, "3.6.0 editor: the text is on a white picture");
            check(preview.Project.Annotations.Count == 0 && preview.Project.Regions.Count == 0, "3.6.0 editor: the picture read from is not changed");
            check(ClipboardRetry.Text() == read.ReplaceLineEndings("\r\n"), "3.6.0 editor: the text is copied to the clipboard as plain text");

            // Copying turned off: the tab opens, the clipboard is left alone.
            controller.Settings.OcrCopyText = false; Clipboard.SetText("kept");
            var outcome = new OcrOutcome(R(new RecognizedBlock(0, 0, default, [L(0, true, W("Copy"), W("off"))])), "eng", false, false, null);
            Wait(async () => confirmed = await controller.ShowOcrResultAsync(shown, outcome));
            check(confirmed && controller.LastOcrText == "Copy off" && ClipboardRetry.Text() == "kept", "3.6.0 editor: with copying off the text is not copied");
            controller.Settings.OcrCopyText = true;

            // Nothing found: said so, no tab, no clipboard change.
            tabs = controller.Tabs.Count; errors.Clear();
            var empty = new OcrOutcome(R(), "eng", false, false, null);
            Wait(async () => confirmed = await controller.ShowOcrResultAsync(controller.Editor!, empty));
            check(!confirmed && controller.Tabs.Count == tabs && errors.Count == 1 && errors[0].StartsWith(CaptureController.NoTextFound) && ClipboardRetry.Text() == "kept" && controller.LastOcrText == null,
                "3.6.0 editor: when no text is found it says so; no tab and no clipboard change");

            // Policy.
            using (var strict = new CaptureController(new ManagedPolicy(DisableOcr: true, DisableAutomaticOcrClipboard: true), false, temp))
            {
                var said = new List<string>(); strict.ErrorShown = (_, text) => said.Add(text);
                strict.EditorFactory = () => new MainWindow(strict.Policy) { WindowState = WindowState.Normal, Width = 1240, Height = 800, Left = -20000, Top = 0, ShowInTaskbar = false, ConfirmKeepQuestion = (_, _, _) => true };
                strict.Start(); strict.Bar!.Left = -20000; strict.Bar.UpdateLayout();
                check(!((Button)strict.Bar.FindName("OcrButton")).IsVisible, "3.6.0 policy: DisableOCR removes OCR from the capture bar");
                Wait(strict.CaptureOcrAsync);
                check(said.SequenceEqual([OcrAuthorization.Blocked]) && strict.Tabs.Count == 0, "3.6.0 policy: DisableOCR refuses OCR from the capture bar, and says why");
                Wait(() => strict.DeliverAsync(Picture(40, 30)));
                var locked = strict.Editor!;
                check(((Button)locked.FindName("OcrTool")).Visibility == Visibility.Collapsed && !((Button)locked.FindName("OcrTool")).IsEnabled, "3.6.0 policy: DisableOCR removes OCR from the editor");
                Wait(async () => confirmed = await strict.ReadTextAsync(locked, OcrSelfTest.Sample(), "eng"));
                check(!confirmed && strict.Tabs.Count == 1 && strict.LastOcrText == null, "3.6.0 policy: every way into OCR is refused");
                var settings = new SettingsWindow(new AppSettings { OcrCopyText = true }, strict.Policy);
                var copyBox = (CheckBox)settings.FindName("OcrCopyBox");
                check(!copyBox.IsEnabled && copyBox.IsChecked == false && ((FrameworkElement)settings.FindName("OcrPolicyNote")).Visibility == Visibility.Visible, "3.6.0 policy: Settings shows copying as off and locked under DisableAutomaticOCRClipboard");
                settings.Close();
                locked.Close(); Pump(); strict.Store.WipeAll();
            }
            var free = new SettingsWindow(new AppSettings { OcrLanguage = "deu", OcrCopyText = false });
            var choice = (ComboBox)free.FindName("OcrLanguageChoice");
            ((CheckBox)free.FindName("OcrCopyBox")).IsChecked = true;
            var collected = free.Collect(); free.Close();
            check(choice.Items.Count > 1 && collected is { OcrLanguage: "deu", OcrCopyText: true }, "3.6.0 settings: Settings › OCR shows and returns the OCR choices");
        }
        finally
        {
            AppSettings.Path = savedPath;
            foreach (var open in controller.Tabs.ToList()) open.ConfirmKeepQuestion = (_, _, _) => true;
            controller.Editor?.Close(); Pump();
            controller.Store.WipeAll(); controller.Dispose();
            try { if (previousClipboard != null) Clipboard.SetText(previousClipboard); else Clipboard.Clear(); } catch (System.Runtime.InteropServices.COMException) { }
        }
    }
    private static BitmapSource Picture(int width, int height)
    {
        var pixels = new byte[width * height * 4]; Array.Fill(pixels, (byte)200);
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4); image.Freeze(); return image;
    }
}
