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
}
/// <summary>What the review before translating shows: the exact text, the service and where it goes.</summary>
internal sealed record TranslationReview(string Provider, string Where, bool Sends, string Source, string Target, IReadOnlyList<TranslationReviewItem> Items);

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
    internal Task CaptureTranslateAsync() => CaptureTextAsync(true);

    /// <param name="protect">Redaction coverage in the pixels (one flag each), or null: never repainted, nor beside it.</param>
    internal async Task<bool> TranslateTextAsync(MainWindow host, BitmapSource pixels, bool[]? protect, string language, string target)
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
            var source = Settings.TranslationSource;
            var identified = TranslationLanguages.FromText(string.Join(' ', units.Select(u => u.Text)));
            if (source == TranslationLanguages.Automatic) source = identified ?? (provider.UsesNetwork ? TranslationLanguages.Automatic : TranslationLanguages.FromOcr(outcome.Languages) ?? TranslationLanguages.Automatic);
            if (source == target)
            {
                Report("Translate", Settings.TranslationSource != TranslationLanguages.Automatic || identified != null
                    ? $"The text is already in {TranslationLanguages.Name(target)}. Choose another language to translate to."
                    : $"TRT could not tell which language the text is in, and read it as {TranslationLanguages.Name(target)}, the language to translate to. Choose the language of the text in Settings › Translation, or another language to translate to.");
                return false;
            }

            var review = new TranslationReview(provider.Name, provider.Endpoint?.AbsoluteUri ?? "", provider.UsesNetwork, source, target,
                [.. units.Select(u => new TranslationReviewItem(u.Id, TranslationRules.Clean(u.Text)))]);
            // Online text is always shown before it is sent unless the user turned the review off; offline, the review
            // is where OCR mistakes are corrected, so it follows the same setting.
            if (Settings.TranslationReviewBeforeSend)
            {
                var go = AnswerTranslationReview != null ? AnswerTranslationReview(review) : ShowReview(host, review);
                if (!go) { host.Status.Text = "Translation cancelled. Nothing was sent and no tab was opened."; return false; }
            }
            var included = review.Items.Where(i => i.Include && !string.IsNullOrWhiteSpace(i.Text)).ToList();
            if (included.Count == 0) { host.Status.Text = "Every piece of text was left out, so nothing was sent and no tab was opened."; return false; }
            var excluded = review.Items.Where(i => !included.Contains(i)).Select(i => i.Id).ToHashSet();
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

            var rebuilt = Reconstruction.Run(bytes, width, height, units, translations, excluded, protect);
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
            shown.ShowTranslation(rebuilt);
            LastReconstruction = rebuilt;
            var text = PlainText(rebuilt);
            LastTranslationText = text;
            var copied = TranslationAuthorization.CopiesText(policy, Settings) ? CopyText(text) : (bool?)null;
            shown.Status.Text = Summary(rebuilt, provider.Name, source, target, copied);
            return true;
        }
    }

    /// <summary>The translation as plain text in reading order; pieces left untranslated are marked, never silently dropped.</summary>
    internal static string PlainText(ReconstructionResult result) => string.Join("\n\n", result.Units
        .Where(u => u.Status != UnitStatus.Excluded)
        .Select(u => u.Translation ?? "[Not translated] " + u.Unit.Text));
    private static string Summary(ReconstructionResult result, string provider, string source, string target, bool? copied)
    {
        var all = result.Units.Count(u => u.Status != UnitStatus.Excluded);
        var translated = result.Units.Count(u => u.Translation != null);
        var said = $"Translated {translated} of {TranslationText.Plural(all, "piece")} of text into {TranslationLanguages.Name(target)}"
            + (source == TranslationLanguages.Automatic ? "" : $" from {TranslationLanguages.Name(source)}") + $" with {provider}.";
        if (result.Replaced > 0) said += $" {result.Replaced} {(result.Replaced == 1 ? "is" : "are")} in the picture as editable text.";
        var kept = result.Units.Where(u => u.Status is not (UnitStatus.Replaced or UnitStatus.Excluded)).GroupBy(u => u.Status).ToList();
        if (kept.Count > 0)
            said += " Left as they were (outlined in orange): " + string.Join("; ", kept.Select(g => $"{g.Count()} {g.First().Reason}")) + ".";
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
        var list = new StackPanel();
        foreach (var item in review.Items)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var include = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 8, 0), ToolTip = "Include This Text" };
            var box = new TextBox { Text = item.Text, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MaxLength = TranslationRules.MaxBlockChars, Padding = new Thickness(3) };
            include.Checked += (_, _) => { item.Include = true; box.IsEnabled = true; };
            include.Unchecked += (_, _) => { item.Include = false; box.IsEnabled = false; };
            box.TextChanged += (_, _) => item.Text = box.Text;
            DockPanel.SetDock(include, Dock.Left);
            row.Children.Add(include); row.Children.Add(box);
            list.Children.Add(row);
        }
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
