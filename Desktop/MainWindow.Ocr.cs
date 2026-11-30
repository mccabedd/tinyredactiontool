using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;
using TinyRedaction.Desktop.Ocr;

namespace TinyRedaction.Desktop;

// 3.6.0 (specs/03 M2): OCR in the editor. Selecting an area freezes, at once, the pixels the picture shows there as
// Copy would make them (redactions, annotations and crop composited; for a video the exact paused frame), with the
// frame's time. Confirm OCR reads those frozen pixels, never the source file and never the screen, and only if the
// tab still shows the same picture at the same time. Esc or Cancel OCR stops; nothing is read, copied or opened.
public partial class MainWindow
{
    // Edits is the project (redactions, annotations, crop) the pixels were composited from; an undo or any other change
    // after the selection makes the snapshot stale.
    // Protected (translate only) is the redaction coverage in the pixels, which Grab & Translate never repaints.
    private sealed record OcrSnapshot(BitmapSource Pixels, string Media, double Time, MediaRect Area, string Edits, bool[]? Protected = null);
    private OcrSnapshot? ocrSnapshot;
    private bool freezingOcr;
    internal BitmapSource? OcrSnapshotPixels => ocrSnapshot?.Pixels; // Checks.
    internal bool[]? OcrSnapshotProtected => ocrSnapshot?.Protected; // Checks.
    internal string OcrSourceLanguage { get => (OcrLanguageBox.SelectedItem as ComboBoxItem)?.Tag as string ?? AppSettings.AutomaticOcrLanguage; set => SelectOcrLanguage(value); }
    private string? OcrRoot => captures?.OcrRootOverride;

    private void InitializeOcr()
    {
        Preview.OcrAreaChanged += OcrAreaChanged;
        Preview.OcrConfirmRequested += () => _ = ConfirmOcrAsync();
        Preview.OcrCancelRequested += CancelOcrDraft;
        OcrTool.Visibility = policy.DisableOcr ? Visibility.Collapsed : Visibility.Visible;
        OcrActionPanel.Visibility = policy.DisableTranslation ? Visibility.Collapsed : Visibility.Visible;
    }
    private void UpdateOcrControls()
    {
        OcrTool.IsEnabled = !busy && !policy.DisableOcr && Project.Media != null;
        if (Preview.Tool == "Ocr" && !busy && !OcrTool.IsEnabled) LeaveOcr();
        var on = Preview.Tool == "Ocr";
        OcrTool.SetResourceReference(BackgroundProperty, on ? "ToolSelected" : "Surface");
        OcrTool.SetResourceReference(ForegroundProperty, on ? "ToolSelectedText" : "Foreground");
        UpdateTranslateControls();
        PositionOcrPopup();
    }
    private void LeaveOcr()
    {
        ocrSnapshot = null; Preview.ResetOcr();
        if (Preview.Tool == "Ocr") { Preview.Tool = "Rectangle"; Preview.Cursor = null; }
        OcrPopup.Visibility = Visibility.Collapsed;
    }
    private async void OcrAreaChanged()
    {
        ocrSnapshot = null;
        if (!Preview.OcrAreaChosen || Preview.OcrArea is not { } area || freezingOcr) { PositionOcrPopup(); return; }
        freezingOcr = true;
        try { ocrSnapshot = await FreezeOcrAsync(area); }
        finally { freezingOcr = false; }
        if (ocrSnapshot == null) { Preview.ResetOcr(); }
        else { FillOcrLanguages(); ConfirmOcrButton.Focus(); }
        PositionOcrPopup();
    }
    // The selected area of the composited picture, frozen (immutable) with what it came from.
    private async Task<OcrSnapshot?> FreezeOcrAsync(MediaRect area)
    {
        if (busy || Project.Media is not { } media) return null;
        if (!Authorized()) return null;
        if (media.IsVideo && (Preview.UsePlayer || seekWork != null || playing)) { Pause(); if (!await SeekExact(Time)) return null; }
        if (Preview.Image is not { } frame || Preview.UsePlayer) { Status.Text = "Pause on a frame, then select the text."; return null; }
        var edits = ProjectStore.Serialize(Project);
        var project = ProjectStore.Deserialize(edits);
        project.Export.KeepAudio = false;
        var time = Time; var map = Preview.Timeline;
        var translate = ocrTranslate;
        // Candidate 5: the choice can change after the selection, so the redactions' coverage is frozen whenever
        // translation is allowed (Translate Picture never repaints there).
        var protecting = !policy.DisableTranslation;
        BitmapSource? picture = null, coverage = null;
        await RunWork(async token =>
        {
            // Fail closed: the same checks as Copy and Export; if they refuse, nothing is read.
            if (project.Regions.Count > 0 || project.Annotations.Count > 0 || project.Crop != null) ExportGate.Check(project, policy);
            picture = await Task.Run(() => RenderForCopy(frame, project, media.IsVideo ? time : 0, media.IsVideo ? map : null, token), token);
            if (protecting && project.Regions.Count > 0)
                coverage = await Task.Run(() => RenderForCopy(CoverageBase(frame), CoverageProject(project), media.IsVideo ? time : 0, media.IsVideo ? map : null, token), token);
        }, translate ? "Translation cancelled. Nothing was read or sent." : "OCR cancelled. Nothing was read.", translate ? "Preparing to Translate" : "Preparing OCR");
        if (picture == null || AreaInCopy(area, project.Crop, picture.PixelWidth, picture.PixelHeight) is not { } part) return null;
        var cut = new CroppedBitmap(picture, part);
        var pixels = new byte[checked(part.Width * part.Height * 4)];
        cut.CopyPixels(pixels, part.Width * 4, 0);
        var frozen = BitmapSource.Create(part.Width, part.Height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, part.Width * 4);
        frozen.Freeze();
        bool[]? protect = null;
        if (protecting && project.Regions.Count > 0)
        {
            if (coverage == null || coverage.PixelWidth != picture.PixelWidth || coverage.PixelHeight != picture.PixelHeight) return null; // Fail closed.
            protect = CoverageMask(coverage, part);
        }
        return new(frozen, media.Path, time, area, edits, protect);
    }
    private bool Authorized()
    {
        try { OcrAuthorization.Demand(policy); return true; }
        catch (UnauthorizedAccessException ex) { Status.Text = ex.Message; LeaveOcr(); return false; }
    }
    private bool OcrSnapshotCurrent => ocrSnapshot is { } s && Project.Media?.Path == s.Media && Math.Abs(Time - s.Time) < 1e-9 && Preview.OcrArea == s.Area && !Preview.UsePlayer
        && ProjectStore.Serialize(Project) == s.Edits;
    private void PositionOcrPopup()
    {
        if (OcrPopup == null) return;
        if (Preview.Tool != "Ocr" || busy || freezingOcr || !OcrSnapshotCurrent || Preview.OcrArea is not { } area)
        {
            OcrPopup.Visibility = Visibility.Collapsed;
            // The picture or frame changed under a made selection: it no longer shows what was frozen.
            if (ocrSnapshot != null && !busy && !freezingOcr && !OcrSnapshotCurrent) { ocrSnapshot = null; Preview.ResetOcr(); }
            return;
        }
        OcrPopup.Visibility = Visibility.Visible;
        OcrPopup.UpdateLayout();
        var width = OcrPopup.ActualWidth; var height = OcrPopup.ActualHeight;
        var bounds = Preview.ScreenRect(area);
        var x = bounds.X + bounds.Width / 2 - width / 2; var y = bounds.Bottom + 12;
        if (y + height > TextEditorLayer.ActualHeight - 4) y = bounds.Top - 12 - height;
        if (y < 4) y = Math.Max(4, TextEditorLayer.ActualHeight - height - 4);
        Canvas.SetLeft(OcrPopup, Math.Clamp(x, 4, Math.Max(4, TextEditorLayer.ActualWidth - width - 4))); Canvas.SetTop(OcrPopup, y);
    }
    private void FillOcrLanguages()
    {
        var wanted = captures?.Settings.OcrLanguage ?? AppSettings.AutomaticOcrLanguage;
        OcrLanguageBox.Items.Clear();
        SelectOcrLanguage(wanted);
        FillTranslateTargets();
    }
    private void SelectOcrLanguage(string setting)
    {
        if (OcrLanguageBox.Items.Count == 0)
            foreach (var (code, name) in OcrLanguages.Choices(OcrRoot)) OcrLanguageBox.Items.Add(new ComboBoxItem { Content = name, Tag = code });
        OcrLanguageBox.SelectedItem = OcrLanguageBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == setting) ?? OcrLanguageBox.Items.Cast<ComboBoxItem>().FirstOrDefault();
    }
    private void ConfirmOcr(object sender, RoutedEventArgs e) => _ = ConfirmOcrAsync();
    private void CancelOcr(object sender, RoutedEventArgs e) => CancelOcrDraft();
    internal void CancelOcrDraft()
    {
        if (busy || Preview.Tool != "Ocr") return;
        var translate = ocrTranslate;
        LeaveOcr(); UpdateToolButtons(); UpdateOcrControls(); Preview.Focus();
        Status.Text = translate ? "Translation cancelled. Nothing was read or sent." : "OCR cancelled. Nothing was read or copied.";
    }
    internal async Task<bool> ConfirmOcrAsync()
    {
        if (busy || freezingOcr || Preview.Tool != "Ocr") return false;
        if (!OcrSnapshotCurrent || ocrSnapshot is not { } snapshot)
        {
            if (ocrSnapshot != null) { ocrSnapshot = null; Preview.ResetOcr(); Status.Text = "The picture changed after you selected the text. Select it again."; }
            return false;
        }
        if (captures == null) { Status.Text = "OCR needs the capture part of TRT, which is not running."; return false; }
        var language = OcrSourceLanguage;
        var action = policy.DisableTranslation ? OcrAction.CopyText : ocrAction; var target = TranslateTarget;
        LeaveOcr(); UpdateToolButtons(); UpdateOcrControls();
        if (action != captures.Settings.OcrAction) { captures.Settings.OcrAction = action; captures.Settings.Save(); }
        if (action == OcrAction.CopyText) return await captures.ReadTextAsync(this, snapshot.Pixels, language);
        if (target != captures.Settings.TranslationTarget) { captures.Settings.TranslationTarget = target; captures.Settings.Save(); }
        return await captures.TranslateTextAsync(this, snapshot.Pixels, snapshot.Protected, language, target, action == OcrAction.TranslateText);
    }
    // Runs OCR work with the editor's progress window and its Cancel button; the text shown follows the progress.
    internal async Task RunOcrWorkAsync(Func<IProgress<string>, CancellationToken, Task> work)
    {
        var progress = new Progress<string>(text => WorkTitle.Text = text);
        await RunWork(token => work(progress, token), "OCR cancelled. Nothing was copied and no tab was opened.", "Reading the Text");
    }
    // The result: one or more black 16-pixel (12 pt) text items on the new white picture, editable like any text.
    internal void ShowOcrText(OcrDocument doc)
    {
        foreach (var a in doc.Annotations)
        {
            a.Order = AnnotationRules.NextOrder(Project);
            Project.Annotations.Add(a);
            if (doc.Uncertain.TryGetValue(a.Id, out var ranges)) Preview.OcrUncertain[a.Id] = (a.Text, ranges);
        }
        newPicture = true; textResult = true; UpdateCaptureUi();
        UpdateLayout(); Preview.Fit(); ZoomText.Text = Preview.ZoomLabel;
        RefreshAnnotations(); Refresh(); UpdateEditingState();
    }
}
