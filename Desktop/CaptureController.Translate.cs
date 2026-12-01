using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;
using TinyRedaction.Desktop.Ocr;
using TinyRedaction.Desktop.Translation;

namespace TinyRedaction.Desktop;

/// <summary>One piece of text as the review shows it: what was read, and what will be sent (the user may correct it or leave it out).</summary>
internal sealed class TranslationReviewItem(string id, string original)
{
    public string Id { get; } = id;
    public string Original { get; } = original;
    public string Text { get; set; } = original;
    public bool Include { get; set; } = true;
    /// <summary>Why the text would be kept as it was (numbers, a price, a name), or null (Stage D).</summary>
    public string? KeepReason { get; set; }
}
/// <summary>What the review before translating shows: the exact text, the service and where it goes.</summary>
internal sealed record TranslationReview(string Provider, string Where, bool Sends, string Source, string Target, IReadOnlyList<TranslationReviewItem> Items)
{
    /// <summary>"Keep Numbers, Prices and Names Unchanged": pieces with a KeepReason are kept as they were and not sent.</summary>
    public bool Keep { get; set; }
    /// <summary>3.6.1 DEF-05: the language to translate from; the review lets the user change it.</summary>
    public string Source { get; set; } = Source;
    /// <summary>3.6.1 DEF-05: TRT is not sure of Source (the review then says so, and is shown even when turned off).</summary>
    public bool SourceUncertain { get; init; }
    /// <summary>The languages the review offers as the language of the text ("auto" only when a service can tell).</summary>
    public IReadOnlyList<string> Sources => [.. (Sends ? [TranslationLanguages.Automatic] : Array.Empty<string>()), .. TranslationLanguages.All.Select(l => l.Code)];
    public bool Kept(TranslationReviewItem item) => Keep && item.Include && TranslationKeep.Reason(item.Text, Source, Target) != null;
}

// 3.6.0 (specs/03 M4): Grab & Translate. The frozen pixels are read (as OCR), grouped into pieces, shown for review
// (exact text, service and address; correct, leave out or cancel), translated, and put back in a NEW tab: each piece's
// old text painted out only where that is safe, and the translation added as an editable text item. The picture the
// text came from is never changed. Cancel or failure at any point opens no tab and changes no clipboard.
internal sealed partial class CaptureController
{
    // Checks answer the review (and may edit its items) without showing it.
    internal Func<TranslationReview, bool>? AnswerTranslationReview { get; set; }
    // Checks use a provider of their own (never the network).
    internal Func<ITranslationProvider>? TranslationProviderOverride { get; set; }
    internal string? LastTranslationText { get; private set; }
    internal ReconstructionResult? LastReconstruction { get; private set; }

    internal bool TranslationAllowed()
    {
        if (TranslationAuthorization.Allowed(policy)) return true;
        Report("Translate", TranslationAuthorization.Blocked);
        return false;
    }
    // OCR with Translate Picture chosen to start with (checks, and the way Grab & Translate began).
    internal Task CaptureTranslateAsync() => CaptureTextAsync(OcrAction.TranslatePicture);

    /// <param name="protect">Redaction coverage in the pixels (one flag each), or null: never repainted, nor beside it.</param>
    /// <param name="asText">Candidate 5's Translate Text: the translation opens as text in a new tab, like OCR's, and the
    /// picture is not rebuilt.</param>
    // Candidate 5 (Compare): the untouched selection, beside the translation in TRT's temporary folder (wiped with the tab).
    // If it can't be written the translation still opens, without Compare.
    private async Task KeepOriginalAsync(MainWindow tab, BitmapSource pixels)
    {
        string? kept = null;
        try
        {
            kept = store.NewFile("CAPTURE", ".png", new MediaOrigin(MediaOriginKind.NewImage, DateTime.Now));
            WritePng(pixels, kept);
            var sha = await ProjectStore.HashAsync(kept);
            tab.KeepTranslationOriginal(new MediaReference(kept, new FileInfo(kept).Length, sha, pixels.PixelWidth, pixels.PixelHeight, 0, false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { if (kept != null) try { store.Wipe(kept); } catch (IOException) { } }
    }
    internal async Task<bool> TranslateTextAsync(MainWindow host, BitmapSource pixels, bool[]? protect, string language, string target, bool asText = false)
    {
        LastTranslationText = null; LastReconstruction = null;
        if (!OcrAllowed() || !TranslationAllowed()) return false;
        if (!pixels.IsFrozen) { pixels = pixels.Clone(); pixels.Freeze(); }
        ITranslationProvider provider;
        try
        {
            provider = TranslationProviderOverride?.Invoke() ?? TranslationService.Create(Settings);
            // Refused before anything is read, so a blocked service costs nothing and sends nothing.
            try { TranslationAuthorization.Demand(policy, Settings, provider); } catch { provider.Dispose(); throw; }
        }
        catch (Exception ex) when (ex is TranslationException or UnauthorizedAccessException) { Report("Translate", ex.Message); return false; }
        using (provider)
        {
            OcrOutcome? outcome = null;
            var enlarge = Settings.OcrEnlargeSmallText;
            await host.RunOcrWorkAsync(async (progress, token) => outcome = await Ocr.ReadAsync(pixels, language, enlarge, progress, token, OcrRefinement.GrabTranslate).WaitAsync(token));
            if (outcome == null) return false;
            var width = pixels.PixelWidth; var height = pixels.PixelHeight;
            var bytes = new byte[checked(width * height * 4)];
            new FormatConvertedBitmap(pixels, PixelFormats.Bgra32, null, 0).CopyPixels(bytes, width * 4, 0);
            // Candidate 3: the pixels let pieces end at a box's edge, and leave out icons read as letters.
            var units = outcome.IsEmpty ? [] : TextUnits.From(outcome.Result, new Picture(bytes, width, height));
            if (units.Count == 0) { Report("Translate", "No text was found in the selection, so nothing was translated and no tab was opened. Try a larger selection, or choose the language of the text and try again."); return false; }
            // Candidate 2: the language comes from the words read, not from the packs that read them (an Icelandic page
            // read with the English pack is still Icelandic). When the words don't say, an online service is left to
            // tell for itself; offline needs a language, so the packs that read the text best decide.
            // 3.6.1 DEF-05: Resolve says whether TRT is sure. Only a sure language that is the one to translate into stops
            // here; an unsure one (often the English reading Automatic starts from) is put to the user in the review,
            // which is then shown even when turned off. The provider is never changed.
            var (source, unsure) = TranslationLanguages.Resolve(Settings.TranslationSource, string.Join(' ', units.Select(u => u.Text)), outcome, provider.UsesNetwork);
            if (source == target && !unsure)
            {
                Report("Translate", $"The text is already in {TranslationLanguages.Name(target)}. Choose another language to translate to.");
                return false;
            }

            var review = new TranslationReview(provider.Name, provider.Endpoint?.AbsoluteUri ?? "", provider.UsesNetwork, source, target,
                [.. units.Select(u => new TranslationReviewItem(u.Id, TranslationRules.Clean(u.Text)) { KeepReason = TranslationKeep.Reason(TranslationRules.Clean(u.Text), source, target) })])
                { Keep = Settings.TranslationKeepUnchanged, SourceUncertain = unsure };
            // Online text is always shown before it is sent unless the user turned the review off; offline, the review
            // is where OCR mistakes are corrected, so it follows the same setting.
            if (Settings.TranslationReviewBeforeSend || unsure)
            {
                var go = AnswerTranslationReview != null ? AnswerTranslationReview(review) : ShowReview(host, review);
                if (!go) { host.Status.Text = "Translation cancelled. Nothing was sent and no tab was opened."; return false; }
            }
            source = review.Source;
            if (source == target)
            {
                Report("Translate", $"The language of the text and the language to translate to are both {TranslationLanguages.Name(target)}, so nothing was translated. Choose the language of the text, or another language to translate to.");
                return false;
            }
            // Stage D: what is kept as it was is not sent (it needs no translation, and stays on this PC).
            var kept = review.Items.Where(review.Kept).Select(i => i.Id).ToHashSet();
            var included = review.Items.Where(i => i.Include && !kept.Contains(i.Id) && !string.IsNullOrWhiteSpace(i.Text)).ToList();
            if (included.Count == 0)
            {
                host.Status.Text = kept.Count > 0 ? "Nothing needed translating (the text is numbers, prices or names, kept as they were), so nothing was sent and no tab was opened."
                    : "Every piece of text was left out, so nothing was sent and no tab was opened.";
                return false;
            }
            var excluded = review.Items.Where(i => !included.Contains(i) && !kept.Contains(i.Id)).Select(i => i.Id).ToHashSet();
            var request = new TranslationRequest([.. included.Select(i => new TranslationBlock(i.Id, TranslationRules.Clean(i.Text).Trim()))], source, target);

            TranslationResult? result = null; string? failure = null;
            await host.RunTranslationWorkAsync(provider, async token =>
            {
                try { result = await TranslationService.TranslateAsync(policy, Settings, provider, request, token); }
                catch (Exception ex) when (ex is TranslationException or UnauthorizedAccessException) { failure = ex.Message; }
            });
            if (failure != null) { Report("Translate", failure); return false; }
            if (result == null) return false; // Cancelled.
            if (result.TranslatedCount == 0)
            {
                var why = result.Blocks.Select(b => b.Error).FirstOrDefault(e => e != null);
                Report("Translate", "Nothing was translated, so no tab was opened." + (why != null ? "\n\n" + why : ""));
                return false;
            }
            var translations = result.Blocks.Where(b => b.Status == BlockStatus.Translated && b.Text != null).ToDictionary(b => b.Id, b => b.Text!);
            // What the service gave back unchanged is kept as it was: repainting it would change nothing but the pixels.
            if (review.Keep)
                foreach (var block in request.Blocks)
                    if (translations.TryGetValue(block.Id, out var back) && TranslationKeep.Unchanged(block.Text, back)) { kept.Add(block.Id); translations.Remove(block.Id); }

            if (asText) return await ShowTranslatedTextAsync(host, outcome.Result, units, translations, excluded, kept, provider.Name, source, target);
            var valuesChanged = result.Blocks.Where(b => b.Status == BlockStatus.Failed && b.Error == Invariants.Error).Select(b => b.Id).ToHashSet();
            var rebuilt = Reconstruction.Run(bytes, width, height, units, translations, excluded, protect, kept, valuesChanged);
            var picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, rebuilt.Pixels, width * 4);
            picture.Freeze();

            var path = store.NewFile("CAPTURE", ".png", new MediaOrigin(MediaOriginKind.NewImage, DateTime.Now));
            MainWindow? shown = null;
            try
            {
                WritePng(picture, path);
                async Task<bool> Open(MainWindow tab) { if (!await tab.OpenCaptureAsync(path, false, "Translation")) return false; shown = tab; return true; }
                if (host.IsEmptyTab) await Open(host); else await OpenInNewTabAsync(host, Open);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Report("Translate", "The text was translated but its tab couldn't be made: " + ex.Message); }
            if (shown == null) { try { store.Wipe(path); } catch (IOException) { } return false; }
            await KeepOriginalAsync(shown, pixels);
            shown.ShowTranslation(rebuilt);
            LastReconstruction = rebuilt;
            var text = PlainText(rebuilt);
            LastTranslationText = text;
            var copied = TranslationAuthorization.CopiesText(policy, Settings) ? CopyText(text) : (bool?)null;
            shown.Status.Text = Summary(rebuilt, provider.Name, source, target, copied);
            return true;
        }
    }

    // Translate Text: kept pieces as they were, and pieces not translated marked, never silently dropped. Pieces left
    // out at the review are left out. Candidate 6 (owner, 30 Nov 2026): laid out as Copy Text lays out what it read.
    internal static string TranslatedText(RecognitionResult read, IReadOnlyList<TextUnit> units, IReadOnlyDictionary<string, string> translations, ISet<string> excluded, ISet<string> kept) =>
        LaidOutText(read, units, u => excluded.Contains(u.Id) ? null : kept.Contains(u.Id) ? TranslationRules.Clean(u.Text)
            : translations.TryGetValue(u.Id, out var t) ? t : "[Not translated] " + TranslationRules.Clean(u.Text));
    // The lines and paragraphs Copy Text gives (OcrDocument.TextOf): each piece's text where the piece begins, and what is
    // not part of any piece (a separator such as "|") as it was read. A line whose pieces all began on an earlier line
    // is left out. textOf returns null for a piece to leave out.
    internal static string LaidOutText(RecognitionResult read, IReadOnlyList<TextUnit> units, Func<TextUnit, string?> textOf)
    {
        static bool Over(Int32Rect a, Int32Rect b)
        {
            int x = Math.Max(a.X, b.X), y = Math.Max(a.Y, b.Y), r = Math.Min(a.X + a.Width, b.X + b.Width), d = Math.Min(a.Y + a.Height, b.Y + b.Height);
            return r > x && d > y && 2L * (r - x) * (d - y) >= Math.Min((long)a.Width * a.Height, (long)b.Width * b.Height);
        }
        TextUnit? Owner(Int32Rect box) => units.FirstOrDefault(u => u.Words.Any(w => Over(w, box)));
        var placed = new HashSet<string>();
        var text = new System.Text.StringBuilder();
        foreach (var block in read.Blocks.OrderBy(b => b.ReadingOrder))
        {
            var firstLine = true;
            foreach (var line in block.Lines)
            {
                var parts = new List<string>();
                void Put(TextUnit? unit, string asRead)
                {
                    if (unit == null) { if (asRead.Trim().Length > 0) parts.Add(asRead.Trim()); }
                    else if (placed.Add(unit.Id) && textOf(unit) is { Length: > 0 } t) parts.Add(t);
                }
                if (line.Words.Count == 0) Put(Owner(line.Bounds), line.Text);
                else foreach (var w in line.Words) Put(Owner(w.Bounds), w.Text);
                if (parts.Count == 0) continue;
                if (text.Length > 0) text.Append(firstLine || line.StartsParagraph ? "\n\n" : "\n");
                firstLine = false;
                text.Append(string.Join(' ', parts));
            }
        }
        // A piece found on no line (not expected) is still never dropped.
        foreach (var u in units)
            if (placed.Add(u.Id) && textOf(u) is { Length: > 0 } t) text.Append(text.Length > 0 ? "\n\n" : "").Append(t);
        return text.ToString();
    }
    private async Task<bool> ShowTranslatedTextAsync(MainWindow host, RecognitionResult read, IReadOnlyList<TextUnit> units, IReadOnlyDictionary<string, string> translations, ISet<string> excluded, ISet<string> kept, string provider, string source, string target)
    {
        var text = TranslatedText(read, units, translations, excluded, kept);
        var doc = OcrDocument.Build(text, [], VisualTreeHelper.GetDpi(host).PixelsPerDip);
        if (doc == null)
        {
            Report("Translate", $"The translation is too long to lay out on one picture (at most {NewPictureWindow.MaxSide:N0} pixels tall), so nothing was copied and no tab was opened. Select a smaller part and translate it in pieces.");
            return false;
        }
        if (await OpenTextTabAsync(host, doc, "Translation text", "Translate", "The text was translated") is not { } shown) return false;
        LastTranslationText = doc.Text;
        var copied = TranslationAuthorization.CopiesText(policy, Settings) ? CopyText(doc.Text) : (bool?)null;
        var all = units.Count(u => !excluded.Contains(u.Id) && !kept.Contains(u.Id));
        var said = $"Translated {units.Count(u => translations.ContainsKey(u.Id))} of {TranslationText.Plural(all, "piece")} of text into {TranslationLanguages.Name(target)}"
            + (source == TranslationLanguages.Automatic ? "" : $" from {TranslationLanguages.Name(source)}") + $" with {provider}.";
        if (kept.Count > 0) said += $" {TranslationText.Plural(kept.Count, "piece")} (numbers, prices or names) {(kept.Count == 1 ? "was" : "were")} kept as {(kept.Count == 1 ? "it was" : "they were")}.";
        said += copied switch { true => " The translation is on the clipboard.", false => " " + ClipboardBusy, null => "" };
        shown.Status.Text = said;
        return true;
    }

    /// <summary>The translation as plain text in reading order; pieces left untranslated are marked, never silently dropped.</summary>
    internal static string PlainText(ReconstructionResult result) => string.Join("\n\n", result.Units
        .Where(u => u.Status != UnitStatus.Excluded)
        .Select(u => u.Status == UnitStatus.Kept ? u.Unit.Text : u.Translation ?? "[Not translated] " + u.Unit.Text));
    private static string Summary(ReconstructionResult result, string provider, string source, string target, bool? copied)
    {
        var all = result.Units.Count(u => u.Status is not (UnitStatus.Excluded or UnitStatus.Kept));
        var translated = result.Units.Count(u => u.Translation != null);
        var said = $"Translated {translated} of {TranslationText.Plural(all, "piece")} of text into {TranslationLanguages.Name(target)}"
            + (source == TranslationLanguages.Automatic ? "" : $" from {TranslationLanguages.Name(source)}") + $" with {provider}.";
        if (result.Replaced > 0) said += $" {result.Replaced} {(result.Replaced == 1 ? "is" : "are")} in the picture as editable text.";
        var kept = result.Units.Count(u => u.Status == UnitStatus.Kept);
        if (kept > 0) said += $" {TranslationText.Plural(kept, "piece")} (numbers, prices, names or text already in {TranslationLanguages.Name(target)}) {(kept == 1 ? "was" : "were")} kept as {(kept == 1 ? "it was" : "they were")}.";
        var left = result.Units.Where(u => u.Status is not (UnitStatus.Replaced or UnitStatus.Excluded or UnitStatus.Kept)).GroupBy(u => u.Status).ToList();
        if (left.Count > 0)
            said += " Left as they were (outlined in orange): " + string.Join("; ", left.Select(g => $"{g.Count()} {g.First().Reason}")) + ".";
        said += copied switch { true => " The translation is on the clipboard.", false => " " + ClipboardBusy, null => "" };
        return said;
    }

    // The review: every piece of text exactly as it will be sent, editable, each with a tick to leave it out; the
    // service and its address (or that nothing leaves this PC). Translate sends; Cancel sends nothing.
    private static bool ShowReview(Window owner, TranslationReview review)
    {
        var layout = new DockPanel { Margin = new Thickness(12) };
        var heading = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        heading.Inlines.Add(new System.Windows.Documents.Run(review.Sends
            ? $"This text will be sent to {review.Provider} to be translated into {TranslationLanguages.Name(review.Target)}:"
            : $"This text will be translated into {TranslationLanguages.Name(review.Target)} on this PC ({review.Provider}). Nothing is sent anywhere."));
        if (review.Sends)
        {
            heading.Inlines.Add(new System.Windows.Documents.LineBreak());
            heading.Inlines.Add(new System.Windows.Documents.Run("Address: " + review.Where) { FontWeight = FontWeights.SemiBold });
        }
        heading.Inlines.Add(new System.Windows.Documents.LineBreak());
        heading.Inlines.Add(new System.Windows.Documents.Run("Correct anything read wrongly, or untick a piece to leave it out. Only the text is sent, never the picture.") { FontStyle = FontStyles.Italic });
        DockPanel.SetDock(heading, Dock.Top);
        layout.Children.Add(heading);
        var go = new Button { Content = "Translate", IsDefault = true, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 8, 8, 0), ToolTip = review.Sends ? "Send This Text and Translate It" : "Translate This Text" };
        var cancel = new Button { Content = "Cancel Translation", IsCancel = true, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 8, 0, 0), ToolTip = "Send Nothing (Esc)" };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(go); buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);
        var keep = new CheckBox { Content = "Keep Numbers, Prices and Names Unchanged", IsChecked = review.Keep, Margin = new Thickness(0, 0, 0, 8),
            ToolTip = "Pieces Marked “Kept as It Was” Are Not Sent and Stay as They Are in the Picture" };
        DockPanel.SetDock(keep, Dock.Top);
        layout.Children.Add(keep);
        // 3.6.1 DEF-05: the language of the text, as TRT found it, and the user's way to correct it.
        var from = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var fromLabel = new TextBlock { Text = "Language of the Text:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var fromBox = new ComboBox { MinWidth = 200, HorizontalAlignment = HorizontalAlignment.Left, ToolTip = "The Language the Text Is Translated From" };
        foreach (var code in review.Sources) fromBox.Items.Add(new ComboBoxItem { Content = code == TranslationLanguages.Automatic ? "Automatic (the Service Decides)" : TranslationLanguages.Name(code), Tag = code });
        fromBox.SelectedItem = fromBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == review.Source);
        DockPanel.SetDock(fromLabel, Dock.Left);
        from.Children.Add(fromLabel); from.Children.Add(fromBox);
        DockPanel.SetDock(from, Dock.Top);
        layout.Children.Add(from);
        if (review.SourceUncertain)
        {
            var unsure = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8),
                Text = review.Source == TranslationLanguages.Automatic
                    ? "TRT could not tell which language this text is in. Choose it above before translating."
                    : $"TRT is not sure this text is in {TranslationLanguages.Name(review.Source)}. Check the language above before translating." };
            DockPanel.SetDock(unsure, Dock.Top);
            layout.Children.Add(unsure);
        }
        var list = new StackPanel();
        var refresh = new List<Action>();
        foreach (var item in review.Items)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var include = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 8, 0), ToolTip = "Include This Text" };
            var box = new TextBox { Text = item.Text, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MaxLength = TranslationRules.MaxBlockChars, Padding = new Thickness(3) };
            var tag = new TextBlock { Text = "Kept as It Was", FontStyle = FontStyles.Italic, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            void Update() { tag.Visibility = review.Kept(item) ? Visibility.Visible : Visibility.Collapsed; tag.ToolTip = TranslationKeep.Reason(item.Text, review.Source, review.Target) is { } why ? "Not Sent: " + why : null; }
            include.Checked += (_, _) => { item.Include = true; box.IsEnabled = true; Update(); };
            include.Unchecked += (_, _) => { item.Include = false; box.IsEnabled = false; Update(); };
            box.TextChanged += (_, _) => { item.Text = box.Text; Update(); };
            DockPanel.SetDock(include, Dock.Left); DockPanel.SetDock(tag, Dock.Right);
            row.Children.Add(include); row.Children.Add(tag); row.Children.Add(box);
            list.Children.Add(row);
            Update(); refresh.Add(Update);
        }
        keep.Checked += (_, _) => { review.Keep = true; refresh.ForEach(a => a()); };
        keep.Unchecked += (_, _) => { review.Keep = false; refresh.ForEach(a => a()); };
        fromBox.SelectionChanged += (_, _) => { if (fromBox.SelectedItem is ComboBoxItem { Tag: string code }) { review.Source = code; refresh.ForEach(a => a()); } };
        layout.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var area = SystemParameters.WorkArea;
        var window = new Window
        {
            Title = "Review Text to Translate", Owner = owner, Content = layout, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Width = Math.Min(640, area.Width * .9), Height = Math.Min(560, area.Height * .85), Background = owner.Background, Foreground = owner.Foreground,
        };
        go.Click += (_, _) => window.DialogResult = true;
        return window.ShowDialog() == true;
    }
}
