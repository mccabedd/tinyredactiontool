using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;
using TinyRedaction.Desktop.Translation;

namespace TinyRedaction.Desktop;

// 3.6.0 (specs/03 M4): Grab & Translate in the editor. The Translate tool selects with the OCR tool (the same frozen,
// composited pixels); its popup adds the language to translate to and the service. Before anything is read, the
// redactions' coverage in the selection is frozen too (every redaction drawn solid on white, as Copy would place it),
// and the reconstruction never repaints there or beside it. The result opens in a new tab; this tab is never changed.
public partial class MainWindow
{
    // Candidate 5: what OCR does with the selection (chosen in its popup, remembered in settings).
    private OcrAction ocrAction;
    private bool ocrTranslate => ocrAction != OcrAction.CopyText && !policy.DisableTranslation;
    // The tab shows a Grab & Translate result: Edit › Layers › Flatten Translation is offered.
    private bool translationResult;
    internal bool TranslateMode => Preview.Tool == "Ocr" && ocrTranslate; // Checks.
    internal OcrAction OcrAction { get => ocrAction; set { ocrAction = value; ShowOcrAction(); } } // Checks, and the popup.
    private void ShowOcrAction()
    {
        if (CopyTextChoice == null) return;
        foreach (var (choice, action) in new[] { (CopyTextChoice, OcrAction.CopyText), (TranslateTextChoice, OcrAction.TranslateText), (TranslatePictureChoice, OcrAction.TranslatePicture) })
            choice.IsChecked = action == ocrAction;
        UpdateTranslateControls();
        PositionOcrPopup();
    }
    private void OcrActionChosen(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } || !Enum.TryParse<OcrAction>(tag, out var action) || action == ocrAction) return;
        ocrAction = action;
        if (TranslateTargetBox.Items.Count == 0 && ocrTranslate) FillTranslateTargets();
        UpdateTranslateControls(); PositionOcrPopup(); ConfirmOcrButton.Focus();
    }
    internal string TranslateTarget
    {
        get => (TranslateTargetBox.SelectedItem as ComboBoxItem)?.Tag as string ?? captures?.Settings.TranslationTarget ?? "en";
        set { FillTranslateTargets(); TranslateTargetBox.SelectedItem = TranslateTargetBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == value) ?? TranslateTargetBox.SelectedItem; }
    }

    private void UpdateTranslateControls()
    {
        ConfirmOcrButton.Content = ocrTranslate ? "Confirm Translation" : "Confirm OCR";
        ConfirmOcrButton.ToolTip = ocrTranslate ? "Read the Text in the Selection and Translate It (Enter)" : "Read the Text in the Selection (Enter)";
        CancelOcrButton.Content = ocrTranslate ? "Cancel Translation" : "Cancel OCR";
        TranslateTargetPanel.Visibility = ocrTranslate ? Visibility.Visible : Visibility.Collapsed;
        FlattenTranslationMenuItem.Visibility = translationResult ? Visibility.Visible : Visibility.Collapsed;
    }
    private void FillTranslateTargets()
    {
        var wanted = captures?.Settings.TranslationTarget ?? "en";
        if (TranslateTargetBox.Items.Count == 0)
            foreach (var (code, name) in TranslationLanguages.All) TranslateTargetBox.Items.Add(new ComboBoxItem { Content = name, Tag = code });
        if (TranslateTargetBox.SelectedItem == null)
            TranslateTargetBox.SelectedItem = TranslateTargetBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == wanted) ?? TranslateTargetBox.Items[0];
        TranslateProviderText.Text = ProviderLabel();
    }
    // Which service the text goes to, and whether it leaves this PC: shown before anything is confirmed.
    private string ProviderLabel()
    {
        if (captures == null) return "";
        var id = captures.Settings.TranslationProvider;
        var name = ProviderIds.Name(id);
        return id == ProviderIds.Offline ? $"With: {name} (nothing is sent)" : $"With: {name} (online; you see the text first)";
    }

    // A white picture the size of the frame: drawn over with every redaction solid black, it shows exactly where the
    // redactions cover, whatever their effect (blur and pixelate included).
    private static BitmapSource CoverageBase(BitmapSource frame)
    {
        var w = frame.PixelWidth; var h = frame.PixelHeight;
        var white = new byte[checked(w * h * 4)];
        Array.Fill(white, (byte)255);
        var picture = BitmapSource.Create(w, h, frame.DpiX > 0 ? frame.DpiX : 96, frame.DpiY > 0 ? frame.DpiY : 96, PixelFormats.Bgra32, null, white, w * 4);
        picture.Freeze(); return picture;
    }
    private static RedactionProject CoverageProject(RedactionProject project)
    {
        var copy = ProjectStore.Deserialize(ProjectStore.Serialize(project));
        copy.Annotations.Clear();
        foreach (var r in copy.Regions)
        {
            r.Effect = RedactionEffect.Opaque; r.Color = "#000000"; r.AutoColor = false;
            if (r.StrokeColor != null) r.StrokeColor = "#000000";
        }
        return copy;
    }
    /// <summary>The selected part's covered pixels (anything not white), grown by two pixels so anti-aliased edges count.</summary>
    private static bool[] CoverageMask(BitmapSource coverage, Int32Rect part)
    {
        var bytes = new byte[checked(part.Width * part.Height * 4)];
        new CroppedBitmap(coverage, part).CopyPixels(bytes, part.Width * 4, 0);
        var covered = new bool[part.Width * part.Height];
        for (var i = 0; i < covered.Length; i++) covered[i] = bytes[i * 4] < 250 || bytes[i * 4 + 1] < 250 || bytes[i * 4 + 2] < 250;
        var grown = (bool[])covered.Clone();
        for (var y = 0; y < part.Height; y++)
            for (var x = 0; x < part.Width; x++)
            {
                if (!covered[y * part.Width + x]) continue;
                for (var dy = -2; dy <= 2; dy++)
                    for (var dx = -2; dx <= 2; dx++)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx >= 0 && ny >= 0 && nx < part.Width && ny < part.Height) grown[ny * part.Width + nx] = true;
                    }
            }
        return grown;
    }

    // Translating, with the editor's progress window; Cancel stops waiting at once, and nothing that arrives later is used.
    internal async Task RunTranslationWorkAsync(ITranslationProvider provider, Func<CancellationToken, Task> work) =>
        await RunWork(work, "Translation cancelled. Nothing was changed and no tab was opened.",
            provider.UsesNetwork ? $"Translating with {provider.Name}" : "Translating on This PC");

    // The result tab: the repainted picture is already its media; each translation is added as an editable text item,
    // and what was left as it was is outlined on screen only.
    internal void ShowTranslation(ReconstructionResult result)
    {
        foreach (var u in result.Units)
        {
            if (u.Text is not { } a) continue;
            a.Order = AnnotationRules.NextOrder(Project);
            Project.Annotations.Add(a);
        }
        Preview.TranslationWarnings.Clear();
        foreach (var u in result.Units.Where(u => u.Status is not (UnitStatus.Replaced or UnitStatus.Excluded or UnitStatus.Kept)))
            Preview.TranslationWarnings.Add(new MediaRect(u.Unit.Bounds.X - 2, u.Unit.Bounds.Y - 2, u.Unit.Bounds.Width + 4, u.Unit.Bounds.Height + 4));
        translationResult = true;
        newPicture = true; textResult = true; UpdateCaptureUi();
        UpdateLayout(); Preview.Fit(); ZoomText.Text = Preview.ZoomLabel;
        RefreshAnnotations(); Refresh(); UpdateEditingState(); UpdateTranslateControls();
    }
    private async void FlattenTranslation(object sender, RoutedEventArgs e)
    {
        if (await FlattenImageAsync()) { Preview.TranslationWarnings.Clear(); Preview.InvalidateVisual(); }
    }
}
