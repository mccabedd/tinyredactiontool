using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;
using TinyRedaction.Desktop.Ocr;
using TinyRedaction.Desktop.Translation;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace TinyRedaction.Desktop;

// 3.6.0 (specs/03 M2): OCR from the capture bar (a frozen screen) and from the editor (a frozen, composited picture).
// Both read with one engine, shown in a new tab as editable text on white, and copied as plain text unless the user
// or policy turns that off. Cancel and failure change nothing: no tab and no clipboard change. Nothing read is
// written to a log, a cache or a temporary file; the blank picture under the text is a new capture like New makes.
internal sealed partial class CaptureController
{
    private OcrService? ocr;
    internal string? OcrRootOverride { get; set; } // Checks: another engine folder.
    // Checks answer the capture screen (choose the area and language, or cancel) without showing it.
    internal Func<CaptureOverlay, bool>? AnswerOcrOverlay { get; set; }
    // Checks see messages instead of a dialog.
    internal Action<string, string>? ErrorShown { get; set; }
    internal string? LastOcrText { get; private set; } // Checks: what the last success produced (never logged).
    private OcrService Ocr => ocr ??= new OcrService(policy, OcrRootOverride);

    internal bool OcrAllowed()
    {
        if (OcrAuthorization.Allowed(policy)) return true;
        Report("OCR", OcrAuthorization.Blocked);
        return false;
    }
    private void Report(string title, string text) { if (ErrorShown != null) ErrorShown(title, text); else ShowError(title, text); }

    // The capture bar's OCR: the screen is frozen first, an area chosen and confirmed on it, and only those frozen
    // pixels are read; TRT's own windows are hidden and the selection screen itself is never in them.
    // Candidate 5 (owner, 30 Nov 2026): one OCR button; under the selection the user chooses Copy Text, Translate Text or
    // Translate Picture (Grab & Translate), and the choice is remembered.
    internal Task CaptureOcrAsync() => CaptureTextAsync(null);
    // 3.6.0 (specs/03 M4): Grab & Translate starts the same way; only what happens to the frozen pixels differs.
    private async Task CaptureTextAsync(OcrAction? start)
    {
        if (busy || quitting || disposed) return;
        if (!OcrAllowed() || start is OcrAction.TranslateText or OcrAction.TranslatePicture && !TranslationAllowed()) return;
        var offers = TranslationAuthorization.Allowed(policy);
        var action = offers ? start ?? Settings.OcrAction : OcrAction.CopyText;
        if (recorder != null) { Notify("Stop recording first."); return; }
        if (editor is { CanTakeCapture: false }) { Notify("The editor is busy. Try again in a moment."); return; }
        busy = true; bar?.SetBusy(true);
        var hidden = HideOwnWindows();
        BitmapSource? pixels = null; var language = Settings.OcrLanguage;
        try
        {
            await Task.Delay(hidden.Count > 0 ? 250 : 40);
            var (picture, chosen, did) = TakeOcrPicture(action, offers);
            using (picture) if (picture != null) { pixels = ScreenCapture.ToBitmapSource(picture); language = chosen; action = did; }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { RestoreOwnWindows(hidden); hidden = []; Report("OCR", ex.Message); }
        finally { RestoreOwnWindows(hidden); }
        try
        {
            if (pixels == null) return;
            var translate = action != OcrAction.CopyText;
            if (translate && !TranslationAllowed()) return;
            if (language != Settings.OcrLanguage || action != Settings.OcrAction) { Settings.OcrLanguage = language; Settings.OcrAction = action; Settings.Save(); }
            var host = OpenEditor();
            if (host.IsBusy) { Report(translate ? "Translate" : "OCR", "The editor is busy, so the text was not read. Try again in a moment."); return; }
            if (translate) await TranslateTextAsync(host, pixels, null, language, Settings.TranslationTarget, action == OcrAction.TranslateText);
            else await ReadTextAsync(host, pixels, language);
        }
        finally { busy = false; bar?.SetBusy(false); }
    }
    private (Drawing.Bitmap? Picture, string Language, OcrAction Action) TakeOcrPicture(OcrAction action, bool offers)
    {
        var translate = action == OcrAction.TranslatePicture && offers;
        using var dpi = new ScreenCapture.DpiScope();
        var screen = ScreenCapture.VirtualScreen;
        using var desktop = ScreenCapture.Grab(screen, false);
        using var overlay = new CaptureOverlay(desktop, screen, SelectionKind.Rectangle, null,
            translate ? "Translate: drag round the text to translate. Esc or right-click cancels." : "OCR: drag round the text. Esc or right-click cancels.")
        { OcrLanguages = OcrLanguages.Choices(OcrRootOverride), OcrLanguage = Settings.OcrLanguage, OffersTranslation = offers, Action = offers ? action : OcrAction.CopyText };
        var answered = AnswerOcrOverlay != null ? AnswerOcrOverlay(overlay) : overlay.ShowDialog() == Forms.DialogResult.OK;
        var did = offers ? overlay.Action : OcrAction.CopyText;
        if (!answered || overlay.SelectedRegion.Width < 2 || overlay.SelectedRegion.Height < 2) return (null, overlay.OcrLanguage, did);
        var area = overlay.SelectedRegion; area.Offset(-screen.X, -screen.Y);
        return (ScreenCapture.Crop(desktop, area), overlay.OcrLanguage, did);
    }

    // Reads frozen pixels in the given tab's progress window (Cancel stops waiting at once), then shows the result.
    internal async Task<bool> ReadTextAsync(MainWindow host, BitmapSource pixels, string language)
    {
        if (!OcrAllowed()) return false;
        if (!pixels.IsFrozen) { pixels = pixels.Clone(); pixels.Freeze(); }
        OcrOutcome? outcome = null;
        var enlarge = Settings.OcrEnlargeSmallText;
        await host.RunOcrWorkAsync(async (progress, token) => outcome = await Ocr.ReadAsync(pixels, language, enlarge, progress, token).WaitAsync(token));
        return outcome != null && await ShowOcrResultAsync(host, outcome);
    }

    internal const string NoTextFound = "No text was found in the selection, so nothing was copied and no tab was opened. Try a larger selection, or choose the language of the text and read it again.";
    internal async Task<bool> ShowOcrResultAsync(MainWindow from, OcrOutcome outcome)
    {
        LastOcrText = null;
        if (outcome.IsEmpty) { Report("OCR", NoTextFound + (outcome.Note is { } n ? "\n\n" + n : "")); return false; }
        var doc = OcrDocument.Build(outcome.Result, VisualTreeHelper.GetDpi(from).PixelsPerDip);
        if (doc == null)
        {
            Report("OCR", $"The text read is too long to lay out on one picture (at most {NewPictureWindow.MaxSide:N0} pixels tall), so nothing was copied and no tab was opened. Select a smaller part and read it in pieces.");
            return false;
        }
        if (await OpenTextTabAsync(from, doc, "OCR text", "OCR", "The text was read") is not { } shown) return false;
        LastOcrText = doc.Text;
        var copied = OcrAuthorization.CopiesText(policy, Settings) ? CopyText(doc.Text) : (bool?)null;
        var said = $"Read {doc.Text.Length:N0} characters ({OcrLanguages.DisplayName(outcome.Languages)})";
        said += copied switch { true => " and copied them to the clipboard.", false => ". " + ClipboardBusy, null => "." };
        if (doc.Annotations.Count > 1) said += $" The text is in {doc.Annotations.Count} parts (each text item holds up to {Annotation.MaxTextLength:N0} characters).";
        if (doc.UncertainWords > 0) said += $" {doc.UncertainWords} word{(doc.UncertainWords == 1 ? " the engine was" : "s the engine was")} unsure of {(doc.UncertainWords == 1 ? "is" : "are")} shaded; double-click the text to correct it.";
        if (outcome.Note != null) said += " " + outcome.Note;
        shown.Status.Text = said;
        return true;
    }
    // A new tab holding the text on white, editable (OCR, and candidate 5's Translate Text); null if it couldn't be made.
    internal async Task<MainWindow?> OpenTextTabAsync(MainWindow from, OcrDocument doc, string name, string title, string what)
    {
        var path = store.NewFile("CAPTURE", ".png", new MediaOrigin(MediaOriginKind.NewImage, DateTime.Now));
        MainWindow? shown = null;
        try
        {
            WritePng(NewPictureWindow.Blank(doc.Width, doc.Height, Colors.White), path);
            async Task<bool> Open(MainWindow tab) { if (!await tab.OpenCaptureAsync(path, false, name)) return false; shown = tab; return true; }
            if (from.IsEmptyTab) await Open(from); else await OpenInNewTabAsync(from, Open);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Report(title, what + " but its tab couldn't be made: " + ex.Message); }
        if (shown == null) { try { store.Wipe(path); } catch (IOException) { } return null; }
        shown.ShowOcrText(doc);
        return shown;
    }
    // Plain Unicode text, with Windows line ends; retried while another program holds the clipboard, as for pictures.
    internal static bool CopyText(string text)
    {
        var windows = text.ReplaceLineEndings("\r\n");
        for (var attempt = 0; ; attempt++)
        {
            try { Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, windows), true); return true; }
            catch (COMException) when (attempt < 25) { Thread.Sleep(120); }
            catch (COMException) { return false; }
        }
    }
}
