// 3.6.0 checks. M5 (acceptance, specs/05): P03, a redacted canary never reaches OCR, translation, the clipboard or a
// result tab, whatever the redaction's effect. `--translate-reference <picture>` runs Grab & Translate on a real picture
// (T06: the owner's Icelandic reference) with the real offline model from .models-dev and writes the results to the
// output folder; the reference lives in the uncommitted spec package, so that run is evidence, not part of the suite.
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

internal static class Release360M5Checks
{
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
    private static void Wait(Func<Task> operation)
    {
        Task? task = null; var frame = new DispatcherFrame(); var deadline = DateTime.UtcNow.AddMinutes(5);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        timer.Tick += (_, _) => { if (task?.IsCompleted == true || DateTime.UtcNow >= deadline) frame.Continue = false; };
        Dispatcher.CurrentDispatcher.BeginInvoke(() => { task = operation(); }); timer.Start(); Dispatcher.PushFrame(frame); timer.Stop();
        if (task?.IsCompleted != true) throw new TimeoutException("M5 check timed out.");
        task.GetAwaiter().GetResult();
    }
    private static void Until(Func<bool> done) => Wait(async () => { while (!done()) await Task.Delay(25); });

    private static CaptureController Controller(string temp, List<string> errors)
    {
        var controller = new CaptureController(new ManagedPolicy(), false, temp);
        controller.EditorFactory = () => new MainWindow(controller.Policy) { WindowState = WindowState.Normal, Width = 1400, Height = 900, Left = -20000, Top = 0, ShowInTaskbar = false, ConfirmKeepQuestion = (_, _, _) => true };
        controller.Ask = (_, _, _) => true;
        controller.ErrorShown = (_, text) => errors.Add(text);
        return controller;
    }
    private static void Close(CaptureController controller)
    {
        foreach (var open in controller.Tabs.ToList()) open.ConfirmKeepQuestion = (_, _, _) => true;
        foreach (var open in controller.Tabs.ToList()) open.Close();
        Pump(); controller.Store.WipeAll(); controller.Dispose();
    }
    // Select the whole picture with a tool and confirm; true when a new tab opened.
    private static bool Read(CaptureController controller, MainWindow editor, string toolName, BitmapSource picture)
    {
        var preview = (PreviewSurface)editor.FindName("Preview");
        // Candidate 5: one OCR tool; Translate Picture is one of its choices.
        ((Button)editor.FindName("OcrTool")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
        editor.OcrAction = toolName == "TranslateTool" ? OcrAction.TranslatePicture : OcrAction.CopyText;
        Wait(() => { preview.ChooseOcrArea(new MediaRect(0, 0, picture.PixelWidth, picture.PixelHeight)); return Task.CompletedTask; });
        Until(() => editor.OcrSnapshotPixels != null); Pump();
        var tabs = controller.Tabs.Count; var ok = false;
        Wait(async () => ok = await editor.ConfirmOcrAsync());
        return ok && controller.Tabs.Count == tabs + 1;
    }
    private static string TabText(MainWindow tab) => string.Join("\n", ((PreviewSurface)tab.FindName("Preview")).Project.Annotations.Select(a => a.Text));

    // ---- P03: the redaction canary ----------------------------------------------------------------------------------
    private static readonly (string Token, RedactionEffect Effect)[] Canaries = [("QZXCANARYOPAQUE", RedactionEffect.Opaque), ("QZXCANARYBLUR", RedactionEffect.Blur), ("QZXCANARYPIXEL", RedactionEffect.Pixelate)];

    public static void Run(string output, Action<bool, string> check)
    {
        var watch = Stopwatch.StartNew();
        var failures = new List<string>();
        void Soft(bool ok, string name) { if (ok) check(true, name); else { failures.Add(name); Console.WriteLine($"FAILED (3.6.0 M5): {name}"); } }
        Canary(output, Soft);
        Soft(TextUnits.ControlGlyph("~") && TextUnits.ControlGlyph("{|") && TextUnits.ControlGlyph(" @ ") && !TextUnits.ControlGlyph("Konur") && !TextUnits.ControlGlyph("[1]") && !TextUnits.ControlGlyph("&"),
            "T06 follow-up: what OCR makes of drop-down arrows, tick boxes and bullets separates pieces; words and numbers do not");
        if (failures.Count > 0) check(false, $"{failures.Count} of the 3.6.0 M5 checks; first: {failures[0]}");
        Console.WriteLine($"3.6.0 M5 acceptance checks took {watch.ElapsedMilliseconds} ms");
    }

    private static void Canary(string output, Action<bool, string> check)
    {
        const int width = 760, height = 260;
        var visual = new DrawingVisual();
        var lines = new List<(string Text, double Y)> { ("Visible words stay readable", 20) };
        lines.AddRange(Canaries.Select((c, i) => ($"Secret {c.Token} here", 80.0 + i * 60)));
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            foreach (var (text, y) in lines)
                dc.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 28, Brushes.Black, 1.0), new Point(20, y));
        }
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); rtb.Render(visual);
        var picture = new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0); picture.Freeze();

        var savedPath = AppSettings.Path;
        AppSettings.Path = Path.Combine(output, "p03-settings.json"); if (File.Exists(AppSettings.Path)) File.Delete(AppSettings.Path);
        var temp = Path.Combine(output, "p03-temp"); if (Directory.Exists(temp)) Directory.Delete(temp, true); Directory.CreateDirectory(temp);
        var previousClipboard = ClipboardRetry.Text();
        var errors = new List<string>();
        var controller = Controller(temp, errors);
        var service = new Release360M4Checks.StandIn(false);
        controller.TranslationProviderOverride = () => service;
        var reviewed = new List<string>();
        controller.AnswerTranslationReview = r => { reviewed.AddRange(r.Items.Select(i => i.Text)); return true; };
        try
        {
            controller.Start(); controller.Bar!.Left = -20000;
            controller.Settings.OcrAction = OcrAction.CopyText; // 3.6.0 release: Translate Text is the default now; these checks start from Copy Text.
            controller.Settings.TranslationReviewBeforeSend = true; // Candidate 5: off by default; these checks look at the review.
            controller.SetOutput(CaptureOutput.Editor);
            Wait(() => controller.DeliverAsync(picture));
            var editor = controller.Editor!;
            var preview = (PreviewSurface)editor.FindName("Preview");
            // Each canary word covered by its own redaction (the word "Secret" and "here" stay visible beside it).
            for (var i = 0; i < Canaries.Length; i++)
            {
                var left = new FormattedText("Secret ", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 28, Brushes.Black, 1.0).WidthIncludingTrailingWhitespace;
                var word = new FormattedText(Canaries[i].Token, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 28, Brushes.Black, 1.0).Width;
                var region = new Region { Shape = RegionShape.Rectangle, Effect = Canaries[i].Effect, Start = 0, End = 0 };
                region.PutManual(0, new MediaRect(20 + left - 4, 80 + i * 60 - 4, word + 8, 46));
                preview.Project.Regions.Add(region);
            }
            preview.InvalidateVisual(); Pump();
            controller.Settings.OcrLanguage = "eng"; controller.Settings.TranslationSource = "en"; controller.Settings.TranslationTarget = "fr";

            Clipboard.SetText("before canary");
            var ocrOpened = Read(controller, editor, "OcrTool", picture);
            var ocrText = ocrOpened ? TabText(controller.Editor!) : "";
            var ocrClip = ClipboardRetry.Text() ?? "";
            Console.WriteLine($"P03 OCR read: {ocrText.Replace("\n", " / ")}");
            check(ocrOpened && ocrText.Contains("Visible", StringComparison.OrdinalIgnoreCase) && ocrText.Contains("Secret", StringComparison.OrdinalIgnoreCase),
                "P03: OCR reads the visible words round the redactions");
            foreach (var (token, effect) in Canaries)
                check(!Leaks(ocrText, token) && !Leaks(ocrClip, token), $"P03: OCR never reveals text under a {effect} redaction (tab and clipboard)");

            var translated = Read(controller, editor, "TranslateTool", picture);
            var result = controller.Editor!;
            var everything = string.Join("\n", reviewed) + "\n" + controller.LastTranslationText + "\n" + TabText(result) + "\n" + (ClipboardRetry.Text() ?? "")
                + "\n" + ProjectStore.Serialize(((PreviewSurface)result.FindName("Preview")).Project);
            Console.WriteLine($"P03 translate review: {string.Join(" / ", reviewed)}");
            check(translated && service.Calls == 1 && reviewed.Any(t => t.Contains("Visible", StringComparison.OrdinalIgnoreCase)), "P03: Grab & Translate reads and sends the visible words");
            foreach (var (token, effect) in Canaries)
                check(!Leaks(everything, token), $"P03: text under a {effect} redaction never reaches the review, the service, the clipboard or the result project");
            var rebuilt = controller.LastReconstruction!;
            check(rebuilt.Units.Where(u => u.Unit.Text.Contains("Secret", StringComparison.OrdinalIgnoreCase)).All(u => u.Status == UnitStatus.Protected),
                "P03: text beside a redaction is never repainted (so the redaction is never disturbed)");
        }
        finally
        {
            AppSettings.Path = savedPath;
            Close(controller);
            try { if (previousClipboard != null) Clipboard.SetText(previousClipboard); else Clipboard.Clear(); } catch (System.Runtime.InteropServices.COMException) { }
        }
    }
    // The canary or any 6-letter piece of its secret part counts as a leak.
    private static bool Leaks(string text, string token)
    {
        var secret = token[3..];
        var upper = text.ToUpperInvariant().Replace(" ", "");
        for (var i = 0; i + 6 <= secret.Length; i++) if (upper.Contains(secret.Substring(i, 6), StringComparison.Ordinal)) return true;
        return false;
    }

    // ---- T06: the owner's reference picture, with the real offline model --------------------------------------------
    public static void Reference(string output, Action<bool, string> check, string path, bool automatic = false)
    {
        var root = Release360M3Checks.DevModels();
        if (root == null || !ComponentStore.IsInstalled(root, TranslationCatalog.Find("is", "en")!)) { Console.WriteLine("NOT RUN (T06): the Icelandic to English model isn't in .models-dev."); return; }
        var decoder = BitmapDecoder.Create(new Uri(Path.GetFullPath(path)), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var picture = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0); picture.Freeze();
        var source = new byte[picture.PixelWidth * picture.PixelHeight * 4]; picture.CopyPixels(source, picture.PixelWidth * 4, 0);
        var savedPath = AppSettings.Path;
        AppSettings.Path = Path.Combine(output, "reference-settings.json"); if (File.Exists(AppSettings.Path)) File.Delete(AppSettings.Path);
        var temp = Path.Combine(output, "reference-temp"); if (Directory.Exists(temp)) Directory.Delete(temp, true); Directory.CreateDirectory(temp);
        var previousClipboard = ClipboardRetry.Text();
        var errors = new List<string>();
        var controller = Controller(temp, errors);
        var provider = new OfflineProvider(root);
        controller.TranslationProviderOverride = () => provider;
        TranslationReview? review = null;
        controller.AnswerTranslationReview = r => { review = r; return true; };
        try
        {
            controller.Start(); controller.Bar!.Left = -20000;
            controller.Settings.OcrAction = OcrAction.CopyText; // 3.6.0 release: Translate Text is the default now; these checks start from Copy Text.
            controller.Settings.TranslationReviewBeforeSend = true; // Candidate 5: off by default; these checks look at the review.
            controller.SetOutput(CaptureOutput.Editor);
            Wait(() => controller.DeliverAsync(picture));
            var editor = controller.Editor!;
            // Candidate 2: `--automatic` leaves OCR and the source language on Automatic, as the owner had them.
            controller.Settings.OcrLanguage = automatic ? AppSettings.AutomaticOcrLanguage : "isl+eng"; controller.Settings.TranslationSource = automatic ? TranslationLanguages.Automatic : "is"; controller.Settings.TranslationTarget = "en";
            var watch = Stopwatch.StartNew();
            var opened = Read(controller, editor, "TranslateTool", picture);
            Console.WriteLine($"T06: {picture.PixelWidth} x {picture.PixelHeight}, OCR + translation + reconstruction {watch.ElapsedMilliseconds} ms; errors: {string.Join(" | ", errors)}");
            var rebuilt = controller.LastReconstruction;
            check(opened && rebuilt != null, "T06: Grab & Translate on the reference opens a result tab");
            if (automatic) check(review?.Source == "is", $"T06 Automatic: the text is translated from Icelandic ({review?.Source})");
            if (!opened || rebuilt == null) return;
            foreach (var u in rebuilt.Units)
                Console.WriteLine($"T06 piece {u.Unit.Id} [{u.Unit.Bounds.X},{u.Unit.Bounds.Y} {u.Unit.Bounds.Width}x{u.Unit.Bounds.Height}] {u.Status}: “{u.Unit.Text}” → “{u.Translation}”" + (u.Text is { } a ? $" ({a.FontSize:0.#} px{(a.Bold ? ", bold" : "")}, {a.Color})" : ""));
            var counts = rebuilt.Units.GroupBy(u => u.Status).Select(g => $"{g.Key} {g.Count()}");
            Console.WriteLine($"T06 summary: {rebuilt.Units.Count} pieces: {string.Join(", ", counts)}; {rebuilt.Changed.Count(c => c)} pixels repainted");
            var outside = 0;
            for (var i = 0; i < rebuilt.Changed.Length; i++)
                if (!rebuilt.Changed[i] && (source[i * 4] != rebuilt.Pixels[i * 4] || source[i * 4 + 1] != rebuilt.Pixels[i * 4 + 1] || source[i * 4 + 2] != rebuilt.Pixels[i * 4 + 2] || source[i * 4 + 3] != rebuilt.Pixels[i * 4 + 3])) outside++;
            var allowed = new bool[rebuilt.Changed.Length];
            foreach (var u in rebuilt.Units) foreach (var w in u.Unit.Words)
                for (var y = Math.Max(0, w.Y - 2 - (int)Math.Ceiling(0.45 * u.Unit.LineHeight)); y < Math.Min(rebuilt.Height, w.Y + w.Height + 2); y++) // Candidate 3: and accents just above
                    for (var x = Math.Max(0, w.X - 2); x < Math.Min(rebuilt.Width, w.X + w.Width + 2); x++) allowed[y * rebuilt.Width + x] = true;
            var stray = Enumerable.Range(0, allowed.Length).Count(i => rebuilt.Changed[i] && !allowed[i]);
            check(rebuilt.Width == picture.PixelWidth && rebuilt.Height == picture.PixelHeight && outside == 0 && stray == 0,
                $"T06: same size; no pixel changed outside the glyph masks ({outside}), none outside the word boxes and the accents above them ({stray})");
            check(rebuilt.Replaced > 0 && review != null, $"T06: pieces replaced ({rebuilt.Replaced} of {rebuilt.Units.Count}); the rest kept their pixels and are outlined");
            Save(Path.Combine(output, "T06-background.png"), rebuilt.Pixels, rebuilt.Width, rebuilt.Height);
            var result = controller.Editor!;
            var ok = false;
            Wait(async () => ok = await result.FlattenImageAsync());
            var shown = ((PreviewSurface)result.FindName("Preview")).Image!;
            using (var file = File.Create(Path.Combine(output, "T06-translated.png"))) { var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(shown)); e.Save(file); }
            check(ok && shown.PixelWidth == picture.PixelWidth && shown.PixelHeight == picture.PixelHeight, "T06: the flattened result keeps the reference's size; written to T06-translated.png");
            File.WriteAllText(Path.Combine(output, "T06-text.txt"), controller.LastTranslationText ?? "");
        }
        finally
        {
            AppSettings.Path = savedPath;
            Close(controller); provider.Dispose(); OfflineEngine.Sweep(all: true);
            try { if (previousClipboard != null) Clipboard.SetText(previousClipboard); else Clipboard.Clear(); } catch (System.Runtime.InteropServices.COMException) { }
        }
    }
    private static void Save(string path, byte[] pixels, int width, int height)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        using var file = File.Create(path); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(bitmap)); e.Save(file);
    }
}
