using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TinyRedaction.Core;
using TinyRedaction.Desktop.Translation;

namespace TinyRedaction.Desktop;

public partial class SettingsWindow : Window
{
    // The four shortcuts by what they do (0.18.0 adds the capture bar and editor ones; those may be empty = none).
    private readonly Dictionary<string, string> shortcuts = [];
    private static readonly string[] ShortcutOrder = ["Screenshot", "Recording", "Bar", "Editor"];
    private static string ShortcutName(string what) => what switch { "Screenshot" => "the screenshot", "Recording" => "recording", "Bar" => "showing or hiding the capture bar", _ => "opening the editor" };
    public AppSettings Result { get; private set; }
    // Not settings.json values: the right-click menu entry (0.13.0) and the Windows startup entry (0.18.0)
    // themselves are the settings; the theme lives in theme.preference.
    public bool ExplorerMenuChosen { get; private set; }
    public bool StartupChosen { get; private set; }
    public bool DefaultPictureAppChosen { get; private set; } // 0.25.0: TRT registered as the default app for pictures.
    public string ThemeChosen { get; private set; } = "Light";
    public SettingsWindow(AppSettings current, ManagedPolicy? policy = null)
    {
        InitializeComponent();
        ShowOcrSettings(current, policy ?? new ManagedPolicy());
        ShowTranslationSettings(current, policy ?? new ManagedPolicy());
        // 0.24.1 (David: settings cut off out of reach): a tab taller than the window scrolls instead (the Toolbar tab's
        // list scrolls itself).
        foreach (var tab in Tabs.Items.OfType<TabItem>())
            if (tab.Content is StackPanel page) { tab.Content = null; tab.Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 4, 0) }; }
        Result = current.Copy();
        StartupBox.IsChecked = StartupChosen = StartupEntry.IsInstalled;
        ThemeChosen = MainWindow.SavedTheme();
        (ThemeChosen == "Dark" ? ThemeDarkBox : ThemeChosen == "System" ? ThemeSystemBox : ThemeLightBox).IsChecked = true;
        ExplorerMenuBox.IsChecked = ExplorerMenuChosen = ExplorerMenu.IsInstalled;
        DefaultPictureAppBox.IsChecked = DefaultPictureAppChosen = PictureApp.IsRegistered;
        StripWidthSlider.ValueChanged += (_, _) => ShowStripPreview(); StripPositionSlider.ValueChanged += (_, _) => ShowStripPreview();
        StripUnderBarBox.Checked += (_, _) => ShowStripPreview(); StripSetPlaceBox.Checked += (_, _) => ShowStripPreview();
        DelayChoice.ItemsSource = AppSettings.Delays; FrameRateChoice.ItemsSource = AppSettings.FrameRates; SlideshowTimeChoice.ItemsSource = AppSettings.SlideshowTimes;
        ShowValues(current);
    }
    // Fills the window from settings: on opening, and after Import settings (0.22.0).
    private void ShowValues(AppSettings current)
    {
        SmallIconsBox.IsChecked = current.SmallIcons;
        (current.VerticalToolbar ? VerticalBox : HorizontalBox).IsChecked = true;
        shortcuts["Screenshot"] = current.ScreenshotShortcut; shortcuts["Recording"] = current.RecordingShortcut;
        shortcuts["Bar"] = current.BarShortcut; shortcuts["Editor"] = current.EditorShortcut;
        ShowShortcuts();
        ShowBarBox.IsChecked = current.ShowCaptureBar;
        (current.StripAtSetPlace ? StripSetPlaceBox : StripUnderBarBox).IsChecked = true;
        StripPositionSlider.Value = current.StripPositionPercent;
        HideOptionsBarBox.IsChecked = current.HideOptionsBar;
        LineWidthBox.Value = current.LineWidth; AutoColourSettingBox.IsChecked = current.AutoRedactionColour; // 3.2.0
        (current.TrayClickOpensEditor ? TrayEditorBox : TrayBarBox).IsChecked = true;
        StartInTabBox.IsChecked = current.StartBarInTab;
        DelayChoice.SelectedItem = current.CaptureDelaySeconds;
        CapturePointerBox.IsChecked = current.CaptureMousePointer;
        FullScreenChoice.SelectedIndex = current.FullScreenAllMonitors ? 1 : 0;
        FrameRateChoice.SelectedItem = current.RecordingFramesPerSecond;
        SlideshowTimeChoice.SelectedItem = current.SlideshowSeconds; SlideshowRepeatBox.IsChecked = current.SlideshowRepeat;
        NavBarEditorBox.IsChecked = current.NavBarInEditor; NavBarSlideshowBox.IsChecked = current.NavBarInSlideshow; NavBarPinnedBox.IsChecked = current.NavBarPinnedInSlideshow;
        // 0.28.0 (David): the height in pixels (a dragged height shows here as it is).
        NavBarHeightBox.Value = current.NavBarThumbnailSize;
        RecordPointerBox.IsChecked = current.RecordMousePointer;
        (current.CloseButtonQuits ? CloseQuitsBox : CloseHidesBox).IsChecked = true;
        ShowBarButtons(current.BarButtons);
        ShowToolbar(current.EditorToolbar, current.EditorHiddenButtons);
        previousKey = current.PreviousPictureKey; nextKey = current.NextPictureKey; ShowPictureKeys();
        StripWidthSlider.Value = current.StripWidth;
        UpdateMoveButtons(); ShowStripPreview();
    }
    // The little screen-edge picture: where the tab will be (under the bar = about a third of the way across).
    private void ShowStripPreview()
    {
        if (StripPreview == null || StripPositionSlider == null) return;
        var screen = StripPreviewScreen.Width - 2; var width = Math.Max(4, StripWidthSlider.Value / 1920 * screen);
        StripPreview.Width = width;
        var percent = StripSetPlaceBox.IsChecked == true ? StripPositionSlider.Value : 33;
        Canvas.SetLeft(StripPreview, (screen - width) * percent / 100);
    }

    // ---- Capture bar buttons (0.14.0): shown ones first in their order, then the hidden ones. ----
    internal static string BarButtonLabel(string id) => id switch
    {
        "ActiveWindow" => "Capture Active Window",
        "WindowObject" => "Capture Window or Object",
        "Region" => "Capture Rectangular Region",
        "Freehand" => "Capture Freehand Region",
        "FullScreen" => "Capture Full Screen",
        "Scrolling" => "Capture Scrolling Window",
        "Timer" => "Capture Delay (Timer)",
        "Recorder" => "Screen Recorder",
        "Ocr" => "OCR",
        "Ruler" => "Screen Ruler",
        "Editor" => "Open the Editor",
        "Output" => "Output (Where Screenshots Go)",
        _ => id,
    };
    private void ShowBarButtons(IReadOnlyList<string> shown)
    {
        BarButtonList.Items.Clear();
        foreach (var id in shown.Concat(AppSettings.BarButtonIds.Except(shown)))
            BarButtonList.Items.Add(new CheckBox { Content = BarButtonLabel(id), Tag = id, IsChecked = shown.Contains(id), Margin = new Thickness(2) });
    }
    internal IEnumerable<CheckBox> BarButtonChoices => BarButtonList.Items.Cast<CheckBox>();
    private void BarButtonSelected(object sender, SelectionChangedEventArgs e) => UpdateMoveButtons();
    private void UpdateMoveButtons()
    {
        var index = BarButtonList.SelectedIndex;
        BarButtonUp.IsEnabled = index > 0;
        BarButtonDown.IsEnabled = index >= 0 && index < BarButtonList.Items.Count - 1;
    }
    internal void MoveBarButton(object sender, RoutedEventArgs e)
    {
        var index = BarButtonList.SelectedIndex; var to = index + int.Parse((string)((Button)sender).Tag);
        if (index < 0 || to < 0 || to >= BarButtonList.Items.Count) return;
        var item = BarButtonList.Items[index];
        BarButtonList.Items.RemoveAt(index); BarButtonList.Items.Insert(to, item);
        BarButtonList.SelectedIndex = to; BarButtonList.ScrollIntoView(item);
    }
    private void ResetBarButtons(object sender, RoutedEventArgs e) { ShowBarButtons(AppSettings.BarButtonIds); UpdateMoveButtons(); }

    // ---- Keys for the previous and next picture (0.24.0, David): any key, with or without Ctrl, Shift or Alt ----
    private string previousKey = AppSettings.DefaultPreviousKey, nextKey = AppSettings.DefaultNextKey;
    private void ShowPictureKeys() { PreviousKeyBox.Text = previousKey; NextKeyBox.Text = nextKey; }
    private void PictureKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Tab or Key.Escape) return; // These keep their usual jobs.
        e.Handled = true;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
        SetPictureKey(sender == PreviousKeyBox, AppSettings.KeyText(Keyboard.Modifiers, key));
    }
    internal void SetPictureKey(bool previous, string text)
    {
        if (AppSettings.ParseKey(text) == null) return;
        if (previous) previousKey = text; else nextKey = text;
        ShowPictureKeys();
    }
    internal static string ToolbarLabel(string id) => id switch
    {
        "OpenButton" => "Open", "AddImageButton" => "Add Image", "OpenProjectButton" => "Open Project", "PreviousPictureButton" => "Previous Image", "NextPictureButton" => "Next Image",
        "SaveButton" => "Save", "ExportButton" => "Save As", "SaveProjectButton" => "Save Project", "OriginalButton" => "Original (Captures Only)",
        "CopyButton" => "Copy", "PasteButton" => "Paste", "UndoButton" => "Undo", "RedoButton" => "Redo", "DeleteButton" => "Delete the Selected Shape",
        "SelectToolButton" => "Select", "RectangleTool" => "Rectangle", "OvalTool" => "Oval", "PolygonTool" => "Polygon", "PanTool" => "Pan", "OcrTool" => "OCR", "CropTool" => "Crop", "ResizeButton" => "Resize",
        "RotateClockwiseButton" => "Rotate Right (Clockwise)", "RotateCounterClockwiseButton" => "Rotate Left (Anti-Clockwise)",
        "FlipHorizontalButton" => "Flip Canvas Horizontally", "FlipVerticalButton" => "Flip Canvas Vertically",
        "TrimToolButton" => "Trim (Videos Only)", "AppendToolButton" => "Append (Videos Only)",
        "OpaqueTool" => "Solid Fill", "BlurTool" => "Blur Fill", "PixelateTool" => "Pixelate Fill",
        "TextTool" => "Text", "DrawRectangleTool" => "Outline", "DrawOvalTool" => "Ellipse", "LineTool" => "Line", "PolylineTool" => "Polyline", "FreehandTool" => "Pen",
        "ZoomInButton" => "Zoom In", "ZoomOutButton" => "Zoom Out", "FitButton" => "Fit", "FitWidthButton" => "Fit Width", "ActualSizeButton" => "Actual Size",
        "FullScreenButton" => "Full Screen", "SlideshowButton" => "Slideshow", "NavBarButton" => "Nav Bar", "CompareButton" => "Compare (Grab and Translate Only)", "NewButton" => "New", "FileInfoButton" => "File Info",
        "ToolClearRedactions" => "Clear Redactions", "ToolClearAnnotations" => "Clear Annotations", "ClearScreenButton" => "Clear Editor",
        "SettingsButton" => "Settings", "PanelButton" => "Panel",
        _ => id,
    };
    private const string SeparatorLabel = "──────  Separator  ──────", RightSideLabel = "▶  Right Side Starts Here", SpacerLabel = "(Spacer)";
    private static ListBoxItem SpacerItem() => new() { Content = SpacerLabel, Tag = AppSettings.ToolbarSpacer, Opacity = 0.75, FontStyle = FontStyles.Italic, Padding = new Thickness(6, 1, 2, 1) };
    private void ShowToolbar(IEnumerable<string> layout, ICollection<string> hidden)
    {
        ToolbarList.Items.Clear();
        foreach (var id in AppSettings.CleanToolbar(layout))
            ToolbarList.Items.Add(id switch
            {
                AppSettings.ToolbarSeparator => new ListBoxItem { Content = SeparatorLabel, Tag = id, Opacity = 0.75, Padding = new Thickness(6, 1, 2, 1) },
                AppSettings.ToolbarSpacer => SpacerItem(),
                AppSettings.ToolbarRightSide => new ListBoxItem { Content = RightSideLabel, Tag = id, FontWeight = FontWeights.SemiBold, Padding = new Thickness(4, 3, 2, 3) },
                _ => new CheckBox { Content = ToolbarLabel(id), Tag = id, IsChecked = !hidden.Contains(id), Margin = new Thickness(2) },
            });
        UpdateToolbarButtons();
    }
    internal IEnumerable<FrameworkElement> ToolbarChoices => ToolbarList.Items.Cast<FrameworkElement>();
    private void ToolbarSelected(object sender, SelectionChangedEventArgs e) => UpdateToolbarButtons();
    private void UpdateToolbarButtons()
    {
        var index = ToolbarList.SelectedIndex;
        ToolbarUp.IsEnabled = index > 0; ToolbarDown.IsEnabled = index >= 0 && index < ToolbarList.Items.Count - 1;
        ToolbarRemoveSeparator.IsEnabled = index >= 0 && (string?)((FrameworkElement)ToolbarList.Items[index]).Tag is AppSettings.ToolbarSeparator or AppSettings.ToolbarSpacer;
    }
    internal void MoveToolbarItem(object sender, RoutedEventArgs e) => MoveToolbarItem(int.Parse((string)((Button)sender).Tag));
    internal void MoveToolbarItem(int step)
    {
        var index = ToolbarList.SelectedIndex; var to = index + step;
        if (index < 0 || to < 0 || to >= ToolbarList.Items.Count) return;
        var item = ToolbarList.Items[index];
        ToolbarList.Items.RemoveAt(index); ToolbarList.Items.Insert(to, item);
        ToolbarList.SelectedIndex = to; ToolbarList.ScrollIntoView(item);
    }
    internal void AddToolbarSeparator(object sender, RoutedEventArgs e)
    {
        var at = ToolbarList.SelectedIndex < 0 ? ToolbarList.Items.Count : ToolbarList.SelectedIndex + 1;
        var item = new ListBoxItem { Content = SeparatorLabel, Tag = AppSettings.ToolbarSeparator, Opacity = 0.75, Padding = new Thickness(6, 1, 2, 1) };
        ToolbarList.Items.Insert(at, item); ToolbarList.SelectedIndex = at; ToolbarList.ScrollIntoView(item);
    }
    // 3.1.3 (David): a blank space the size of a button.
    internal void AddToolbarSpacer(object sender, RoutedEventArgs e)
    {
        var at = ToolbarList.SelectedIndex < 0 ? ToolbarList.Items.Count : ToolbarList.SelectedIndex + 1;
        var item = SpacerItem();
        ToolbarList.Items.Insert(at, item); ToolbarList.SelectedIndex = at; ToolbarList.ScrollIntoView(item);
    }
    internal void RemoveToolbarSeparator(object sender, RoutedEventArgs e)
    {
        var index = ToolbarList.SelectedIndex;
        if (index >= 0 && (string?)((FrameworkElement)ToolbarList.Items[index]).Tag is AppSettings.ToolbarSeparator or AppSettings.ToolbarSpacer) ToolbarList.Items.RemoveAt(index);
        UpdateToolbarButtons();
    }
    private void ResetToolbar(object sender, RoutedEventArgs e) => ShowToolbar(AppSettings.DefaultEditorToolbar, AppSettings.DefaultHiddenEditorButtons);
    private (List<string> Layout, List<string> Hidden) ToolbarChosen()
    {
        var items = ToolbarList.Items.Cast<FrameworkElement>().ToList();
        return (items.Select(i => (string)i.Tag).ToList(), items.OfType<CheckBox>().Where(c => c.IsChecked != true).Select(c => (string)c.Tag).ToList());
    }
    private TextBox BoxFor(string what) => what switch { "Screenshot" => ScreenshotBox, "Recording" => RecordingBox, "Bar" => BarShortcutBox, _ => EditorShortcutBox };
    private string WhatFor(TextBox box) => ShortcutOrder.First(w => BoxFor(w) == box);
    private void ShowShortcuts()
    {
        foreach (var what in ShortcutOrder) BoxFor(what).Text = shortcuts[what].Length == 0 ? "None" : AppSettings.DisplayShortcut(shortcuts[what]);
    }
    private void ClearShortcut(object sender, RoutedEventArgs e) { shortcuts[(string)((Button)sender).Tag] = ""; ShortcutMessage.Text = ""; ShowShortcuts(); }
    // Tab and Esc keep their usual jobs (move on, cancel); every other key press is a shortcut attempt.
    private void ShortcutKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Tab or Key.Escape) return;
        e.Handled = true;
        // Windows sends Print Screen only as a key release, so it is taken in ShortcutKeyUp.
        if (key != Key.Snapshot) TryShortcut((TextBox)sender, Keyboard.Modifiers, key);
    }
    private void ShortcutKeyUp(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key != Key.Snapshot) return;
        e.Handled = true; TryShortcut((TextBox)sender, Keyboard.Modifiers, key);
    }
    internal bool TryShortcut(TextBox box, ModifierKeys modifiers, Key key)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt) return false;
        if (!AppSettings.IsAllowed(modifiers, key))
        {
            ShortcutMessage.Text = "Use Ctrl or Alt with the key (Print Screen and F1–F24 also work on their own).";
            return false;
        }
        var text = AppSettings.FormatShortcut(modifiers, key);
        var what = WhatFor(box);
        var clash = ShortcutOrder.FirstOrDefault(w => w != what && string.Equals(shortcuts[w], text, StringComparison.OrdinalIgnoreCase));
        if (clash != null)
        {
            ShortcutMessage.Text = $"{AppSettings.DisplayShortcut(text)} is already used for {ShortcutName(clash)}.";
            return false;
        }
        shortcuts[what] = text;
        ShortcutMessage.Text = ""; ShowShortcuts(); return true;
    }
    private void ResetShortcuts(object sender, RoutedEventArgs e)
    {
        shortcuts["Screenshot"] = AppSettings.DefaultScreenshotShortcut; shortcuts["Recording"] = AppSettings.DefaultRecordingShortcut;
        shortcuts["Bar"] = AppSettings.DefaultBarShortcut; shortcuts["Editor"] = AppSettings.DefaultEditorShortcut;
        ShortcutMessage.Text = ""; ShowShortcuts();
        previousKey = AppSettings.DefaultPreviousKey; nextKey = AppSettings.DefaultNextKey; ShowPictureKeys();
    }
    internal AppSettings Collect()
    {
        Result.SmallIcons = SmallIconsBox.IsChecked == true;
        Result.VerticalToolbar = VerticalBox.IsChecked == true;
        Result.ScreenshotShortcut = shortcuts["Screenshot"]; Result.RecordingShortcut = shortcuts["Recording"];
        Result.BarShortcut = shortcuts["Bar"]; Result.EditorShortcut = shortcuts["Editor"];
        Result.ShowCaptureBar = ShowBarBox.IsChecked == true;
        Result.StripAtSetPlace = StripSetPlaceBox.IsChecked == true; Result.StripPositionPercent = (int)Math.Round(StripPositionSlider.Value);
        Result.HideOptionsBar = HideOptionsBarBox.IsChecked == true;
        Result.LineWidth = (int)Math.Clamp(Math.Round(LineWidthBox.Value), AppSettings.MinLineWidth, AppSettings.MaxLineWidth);
        Result.AutoRedactionColour = AutoColourSettingBox.IsChecked == true; Result.TrayClickOpensEditor = TrayEditorBox.IsChecked == true;
        Result.StartBarInTab = StartInTabBox.IsChecked == true;
        StartupChosen = StartupBox.IsChecked == true;
        ThemeChosen = ThemeShown;
        Result.CaptureDelaySeconds = DelayChoice.SelectedItem is int delay ? delay : 0;
        Result.CaptureMousePointer = CapturePointerBox.IsChecked == true;
        Result.FullScreenAllMonitors = FullScreenChoice.SelectedIndex == 1;
        Result.RecordingFramesPerSecond = FrameRateChoice.SelectedItem is int fps ? fps : 15;
        (Result.EditorToolbar, Result.EditorHiddenButtons) = ToolbarChosen();
        Result.PreviousPictureKey = previousKey; Result.NextPictureKey = nextKey;
        Result.SlideshowSeconds = SlideshowTimeChoice.SelectedItem is int seconds ? seconds : 5; Result.SlideshowRepeat = SlideshowRepeatBox.IsChecked == true;
        Result.RecordMousePointer = RecordPointerBox.IsChecked == true;
        Result.CloseButtonQuits = CloseQuitsBox.IsChecked == true;
        ExplorerMenuChosen = ExplorerMenuBox.IsChecked == true;
        DefaultPictureAppChosen = DefaultPictureAppBox.IsChecked == true;
        Result.NavBarInEditor = NavBarEditorBox.IsChecked == true; Result.NavBarInSlideshow = NavBarSlideshowBox.IsChecked == true;
        Result.NavBarPinnedInSlideshow = NavBarPinnedBox.IsChecked == true;
        Result.NavBarThumbnailSize = (int)Math.Clamp(Math.Round(NavBarHeightBox.Value), AppSettings.MinNavBarSize, AppSettings.MaxNavBarSize);
        Result.BarButtons = BarButtonChoices.Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
        if (OcrLanguageChoice.SelectedItem is ComboBoxItem { Tag: string ocrLanguage }) Result.OcrLanguage = ocrLanguage;
        if (OcrCopyBox.IsEnabled) Result.OcrCopyText = OcrCopyBox.IsChecked == true; // Under policy the user's own choice is kept.
        Result.OcrEnlargeSmallText = OcrEnlargeBox.IsChecked == true;
        Result.StripWidth = (int)Math.Round(StripWidthSlider.Value);
        CollectTranslation();
        return Result;
    }
    private void Accept(object sender, RoutedEventArgs e) { Collect(); DialogResult = true; }
    // 3.6.0 (M2): the OCR tab. A managed policy can turn OCR, or its copying to the clipboard, off; the tab says so.
    private void ShowOcrSettings(AppSettings current, ManagedPolicy policy)
    {
        IReadOnlyList<(string Setting, string Name)> choices; string installed;
        try
        {
            choices = Ocr.OcrLanguages.Choices();
            var packs = Ocr.OcrLanguages.Installed();
            installed = packs.Count == 0 ? "No language packs are installed, so OCR can't read text." : "Installed language packs: " + string.Join(", ", packs.Select(l => l.Name)) + ".";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or DllNotFoundException)
        { choices = [(AppSettings.AutomaticOcrLanguage, "Automatic")]; installed = "The OCR engine or its language packs can't be found: " + ex.Message; }
        foreach (var (setting, name) in choices) OcrLanguageChoice.Items.Add(new ComboBoxItem { Content = name, Tag = setting });
        OcrLanguageChoice.SelectedItem = OcrLanguageChoice.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current.OcrLanguage) ?? OcrLanguageChoice.Items[0];
        OcrInstalledText.Text = installed;
        OcrCopyBox.IsChecked = current.OcrCopyText && !policy.DisableAutomaticOcrClipboard;
        OcrCopyBox.IsEnabled = !policy.DisableAutomaticOcrClipboard;
        OcrEnlargeBox.IsChecked = current.OcrEnlargeSmallText;
        var notes = new List<string>();
        if (policy.DisableOcr) notes.Add(Ocr.OcrAuthorization.Blocked);
        if (policy.DisableAutomaticOcrClipboard) notes.Add("Your organisation's policy stops TRT copying text read by OCR to the clipboard automatically.");
        if (notes.Count > 0) { OcrPolicyNote.Text = string.Join(" ", notes); OcrPolicyNote.Visibility = Visibility.Visible; }
    }

    // ---- 3.6.0 (specs/03 M3): the Translation and Components tabs. ----
    private ManagedPolicy settingsPolicy = new();
    private CancellationTokenSource? componentDownload;
    internal Func<TranslationModel, bool>? ConfirmComponentInstall { get; set; } // Checks answer without the dialog.
    private string ChosenProvider => TranslationProviderChoice.SelectedItem is ComboBoxItem { Tag: string id } ? id : ProviderIds.Offline;
    private readonly Dictionary<string, string> endpoints = [];
    private string shownProvider = ProviderIds.Offline;
    private bool translationShown;
    private void ShowTranslationSettings(AppSettings current, ManagedPolicy policy)
    {
        settingsPolicy = policy;
        foreach (var id in ProviderIds.All) TranslationProviderChoice.Items.Add(new ComboBoxItem { Content = ProviderIds.Name(id), Tag = id });
        TranslationProviderChoice.SelectedItem = TranslationProviderChoice.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current.TranslationProvider) ?? TranslationProviderChoice.Items[0];
        TranslationSourceChoice.Items.Add(new ComboBoxItem { Content = "Automatic", Tag = TranslationLanguages.Automatic });
        foreach (var (code, name) in TranslationLanguages.All)
        {
            TranslationSourceChoice.Items.Add(new ComboBoxItem { Content = name, Tag = code });
            TranslationTargetChoice.Items.Add(new ComboBoxItem { Content = name, Tag = code });
        }
        TranslationSourceChoice.SelectedItem = TranslationSourceChoice.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current.TranslationSource) ?? TranslationSourceChoice.Items[0];
        TranslationTargetChoice.SelectedItem = TranslationTargetChoice.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current.TranslationTarget) ?? TranslationTargetChoice.Items[0];
        TranslationNetworkBox.IsChecked = current.TranslationNetworkEnabled && !policy.DisableOnlineTranslation && !policy.DisableTranslation;
        TranslationNetworkBox.IsEnabled = !policy.DisableOnlineTranslation && !policy.DisableTranslation;
        TranslationReviewBox.IsChecked = current.TranslationReviewBeforeSend;
        TranslationKeepBox.IsChecked = current.TranslationKeepUnchanged;
        TranslationCopyBox.IsChecked = current.TranslationCopyText && !policy.DisableAutomaticOcrClipboard;
        TranslationCopyBox.IsEnabled = !policy.DisableAutomaticOcrClipboard;
        TranslationLoopbackBox.IsChecked = current.TranslationAllowLoopbackHttp;
        endpoints[ProviderIds.LibreTranslate] = current.LibreTranslateEndpoint ?? "";
        endpoints[ProviderIds.OpenAi] = current.OpenAiEndpoint ?? "";
        TranslationModelBox.Text = current.OpenAiModel ?? "";
        shownProvider = ChosenProvider; translationShown = true; ShowProviderDetails();
        var notes = new List<string>();
        if (policy.DisableTranslation) notes.Add(TranslationAuthorization.Blocked);
        else if (policy.DisableOnlineTranslation) notes.Add(TranslationAuthorization.OnlineBlocked);
        if (policy.DisableAutomaticOcrClipboard) notes.Add("Your organisation's policy stops TRT copying translations to the clipboard automatically.");
        if (notes.Count > 0) { TranslationPolicyNote.Text = string.Join(" ", notes); TranslationPolicyNote.Visibility = Visibility.Visible; }
        ComponentFolderBox.Text = current.ComponentFolder ?? "";
        ComponentFolderBox.LostFocus += (_, _) => ShowComponents();
        if (policy.DisableExternalModelDownloads) { ComponentsPolicyNote.Text = TranslationAuthorization.DownloadsBlocked; ComponentsPolicyNote.Visibility = Visibility.Visible; }
        ShowComponents();
    }
    private void TranslationProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!translationShown) return;
        endpoints[shownProvider] = TranslationEndpointBox.Text.Trim();
        shownProvider = ChosenProvider; ShowProviderDetails();
    }
    private void TranslationNetworkChanged(object sender, RoutedEventArgs e) => ShowProviderDetails();
    // Shows only what the chosen service uses, and says plainly where the text goes.
    private void ShowProviderDetails()
    {
        var id = ChosenProvider;
        var online = id != ProviderIds.Offline;
        var hasEndpoint = id is ProviderIds.LibreTranslate or ProviderIds.OpenAi;
        var hasKey = id is ProviderIds.GoogleCloud or ProviderIds.LibreTranslate or ProviderIds.OpenAi;
        TranslationServiceHeading.Visibility = online && id != ProviderIds.GoogleFree ? Visibility.Visible : Visibility.Collapsed;
        TranslationEndpointRow.Visibility = TranslationLoopbackBox.Visibility = hasEndpoint ? Visibility.Visible : Visibility.Collapsed;
        TranslationModelRow.Visibility = id == ProviderIds.OpenAi ? Visibility.Visible : Visibility.Collapsed;
        TranslationKeyRow.Visibility = TranslationKeyStatus.Visibility = hasKey ? Visibility.Visible : Visibility.Collapsed;
        TranslationEndpointBox.Text = endpoints.TryGetValue(id, out var endpoint) ? endpoint : "";
        TranslationKeyBox.Password = "";
        ShowKeyStatus();
        TranslationTestResult.Text = "";
        TranslationDisclosure.Text = id switch
        {
            ProviderIds.Offline => "Offline: the text is translated on this PC with the installed models (see the Components tab). Nothing is sent anywhere.",
            ProviderIds.GoogleFree => "Google Translate (unofficial, free): the text is sent to translate.googleapis.com. This is not an official Google service for apps; it may stop working or limit you without warning, and Google's terms apply.",
            ProviderIds.GoogleCloud => "Google Cloud Translation: the text is sent to translation.googleapis.com with your key, under your Google Cloud account and its terms and charges.",
            ProviderIds.LibreTranslate => "LibreTranslate: the text is sent to the server address above. Use a server you trust, ideally your own.",
            _ => "OpenAI-Compatible: the text is sent to the server address above, for the model named. Use a server you trust; a server on this PC keeps the text here.",
        } + (online ? " Only the text is sent, never the picture, and TRT keeps no copy." : "");
        if (online && TranslationNetworkBox.IsChecked != true) TranslationDisclosure.Text += " Internet translation is off, so this service won't be used until you allow it above.";
        TranslationTestButton.IsEnabled = !settingsPolicy.DisableTranslation && (!online || TranslationNetworkBox.IsChecked == true);
    }
    private void ShowKeyStatus()
    {
        var id = ChosenProvider;
        bool has; try { has = CredentialStore.Has(id); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { has = false; }
        TranslationKeyStatus.Text = has ? "A key is saved for this service, encrypted for your Windows account. It isn't shown again." : id == ProviderIds.GoogleCloud ? "No key is saved. Google Cloud needs one." : "No key is saved. It is optional for this service.";
        TranslationKeyRemove.IsEnabled = has;
        TranslationKeySave.Content = has ? "Replace Key" : "Save Key";
    }
    private void SaveTranslationKey(object sender, RoutedEventArgs e)
    {
        var key = TranslationKeyBox.Password.Trim();
        TranslationKeyBox.Password = "";
        if (key.Length == 0) { TranslationKeyStatus.Text = "Type or paste the key first."; return; }
        try { CredentialStore.Save(ChosenProvider, key); ShowKeyStatus(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception) { TranslationKeyStatus.Text = "Couldn't save the key: " + ex.Message; }
    }
    private void RemoveTranslationKey(object sender, RoutedEventArgs e)
    {
        try { CredentialStore.Remove(ChosenProvider); ShowKeyStatus(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { TranslationKeyStatus.Text = "Couldn't remove the key: " + ex.Message; }
    }
    private void CollectTranslation()
    {
        endpoints[shownProvider] = TranslationEndpointBox.Text.Trim();
        Result.TranslationProvider = ChosenProvider;
        if (TranslationNetworkBox.IsEnabled) Result.TranslationNetworkEnabled = TranslationNetworkBox.IsChecked == true;
        if (TranslationSourceChoice.SelectedItem is ComboBoxItem { Tag: string source }) Result.TranslationSource = source;
        if (TranslationTargetChoice.SelectedItem is ComboBoxItem { Tag: string target }) Result.TranslationTarget = target;
        Result.TranslationReviewBeforeSend = TranslationReviewBox.IsChecked == true;
        Result.TranslationKeepUnchanged = TranslationKeepBox.IsChecked == true;
        if (TranslationCopyBox.IsEnabled) Result.TranslationCopyText = TranslationCopyBox.IsChecked == true;
        Result.TranslationAllowLoopbackHttp = TranslationLoopbackBox.IsChecked == true;
        Result.LibreTranslateEndpoint = Blank(endpoints.GetValueOrDefault(ProviderIds.LibreTranslate));
        Result.OpenAiEndpoint = Blank(endpoints.GetValueOrDefault(ProviderIds.OpenAi));
        Result.OpenAiModel = Blank(TranslationModelBox.Text.Trim());
        Result.ComponentFolder = Blank(ComponentFolderBox.Text.Trim());
        static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
    }
    private async void TestTranslation(object sender, RoutedEventArgs e)
    {
        var settings = Collect().Copy();
        TranslationTestButton.IsEnabled = false;
        string message;
        try
        {
            TranslationTestResult.Text = "Testing…";
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            message = await TranslationService.TestAsync(settingsPolicy, settings, cancel.Token);
        }
        catch (OperationCanceledException) { message = "The test took too long and was stopped."; }
        catch (Exception ex) when (ex is TranslationException or UnauthorizedAccessException or IOException) { message = ex.Message; }
        ShowProviderDetails();
        TranslationTestResult.Text = message;
    }

    private sealed record ComponentRow(TranslationModel Model, bool Installed)
    {
        public override string ToString() => $"{Model.Title} · {Model.Size / 1_000_000:N0} MB · {Model.Licence} · {(Installed ? "Installed" : "Not Installed")}";
    }
    private ComponentStore.Location ComponentLocation()
    {
        var custom = ComponentFolderBox.Text.Trim();
        return ComponentStore.Resolve(custom.Length == 0 ? null : custom);
    }
    private void ShowComponents()
    {
        var location = ComponentLocation();
        ComponentsLocation.Text = $"Where: {location.Kind}, {location.Path}." + (location.Problem is { } problem ? " " + problem : "");
        var selected = (ComponentList.SelectedItem as ComponentRow)?.Model.Id;
        ComponentList.Items.Clear();
        foreach (var model in TranslationCatalog.Models)
        {
            bool installed; try { installed = ComponentStore.IsInstalled(location.Path, model); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { installed = false; }
            var row = new ComponentRow(model, installed);
            ComponentList.Items.Add(row);
            if (model.Id == selected) ComponentList.SelectedItem = row;
        }
        ComponentSelected(this, null);
    }
    private void ComponentSelected(object sender, SelectionChangedEventArgs? e)
    {
        var row = ComponentList.SelectedItem as ComponentRow;
        var busy = componentDownload != null;
        ComponentInstallButton.IsEnabled = row is { Installed: false } && !busy && !settingsPolicy.DisableExternalModelDownloads;
        ComponentRemoveButton.IsEnabled = row is { Installed: true } && !busy;
        ComponentCancelButton.IsEnabled = busy;
    }
    private void InstallComponent(object sender, RoutedEventArgs e) { if (ComponentList.SelectedItem is ComponentRow row) _ = InstallComponentAsync(row.Model); }
    internal async Task InstallComponentAsync(TranslationModel model)
    {
        if (componentDownload != null) return;
        var ok = ConfirmComponentInstall?.Invoke(model) ?? ThemedMessage.Show(this,
            $"Download the {model.Title} translation model?\n\nAbout {model.Size / 1_000_000:N0} MB from Hugging Face ({model.Repository}), licence {model.Licence}. TRT checks every file against its pinned SHA-256 hash and keeps nothing that doesn't match.\n\nTRT connects only to download the model; nothing about you or your pictures is sent.",
            "Install Component", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
        if (!ok) return;
        var root = ComponentLocation().Path;
        componentDownload = new CancellationTokenSource();
        ComponentProgress.Value = 0; ComponentProgress.Visibility = Visibility.Visible;
        ComponentStatus.Text = $"Downloading the {model.Title} model…";
        ComponentSelected(this, null);
        try
        {
            await new ComponentInstaller(TranslationService.TestHandler).InstallAsync(root, model, settingsPolicy, new Progress<double>(v => ComponentProgress.Value = v), componentDownload.Token);
            ComponentStatus.Text = $"The {model.Title} model is installed.";
        }
        catch (OperationCanceledException) { ComponentStatus.Text = "The download was cancelled. Nothing was kept."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Net.Http.HttpRequestException) { ComponentStatus.Text = "The model couldn't be installed: " + ex.Message; }
        finally { componentDownload.Dispose(); componentDownload = null; ComponentProgress.Visibility = Visibility.Collapsed; ShowComponents(); }
    }
    private void CancelComponent(object sender, RoutedEventArgs e) => componentDownload?.Cancel();
    private void RemoveComponent(object sender, RoutedEventArgs e)
    {
        if (ComponentList.SelectedItem is not ComponentRow { Installed: true } row) return;
        try { OfflineEngine.Sweep(all: true); ComponentStore.Remove(ComponentLocation().Path, row.Model); ComponentStatus.Text = $"The {row.Model.Title} model was removed."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ComponentStatus.Text = "The model couldn't be removed: " + ex.Message; }
        ShowComponents();
    }
    protected override void OnClosed(EventArgs e) { componentDownload?.Cancel(); base.OnClosed(e); }

    // ---- Export / import (0.22.0, David): the settings as a .json file. The Windows startup entry, the
    // right-click menu and the theme are not in it (they belong to this PC's Windows user). ----
    internal Func<bool, string?>? ChooseSettingsFile { get; set; } // Checks answer without the file dialogs (true = export).
    internal string? SettingsFileMessage { get; private set; }
    private string? AskSettingsFile(bool export)
    {
        if (ChooseSettingsFile != null) return ChooseSettingsFile(export);
        Microsoft.Win32.FileDialog dialog = export
            ? new Microsoft.Win32.SaveFileDialog { FileName = "TRT settings.json", AddExtension = true, DefaultExt = ".json" }
            : new Microsoft.Win32.OpenFileDialog();
        dialog.Filter = "TRT Settings|*.json"; dialog.AddToRecent = false; dialog.Title = export ? "Export Settings" : "Import Settings";
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
    private void ExportSettings(object sender, RoutedEventArgs e) => ExportSettingsTo(AskSettingsFile(true));
    internal bool ExportSettingsTo(string? path)
    {
        if (path == null) return false;
        try { var exported = Collect().Copy(); exported.Theme = ThemeShown; exported.EditorPlacement = null; System.IO.File.WriteAllText(path, exported.ToJson()); SettingsFileMessage = $"Settings exported to {System.IO.Path.GetFileName(path)}."; }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { SettingsFileMessage = "Couldn't save the settings there: " + ex.Message; Report(); return false; }
        Report(); return true;
    }
    private string ThemeShown => ThemeDarkBox.IsChecked == true ? "Dark" : ThemeSystemBox.IsChecked == true ? "System" : "Light";
    private void ImportSettings(object sender, RoutedEventArgs e) => ImportSettingsFrom(AskSettingsFile(false));
    internal bool ImportSettingsFrom(string? path)
    {
        if (path == null) return false;
        try
        {
            var text = System.IO.File.ReadAllText(path);
            if (text.Length > 1_000_000) throw new System.Text.Json.JsonException("too large");
            var imported = AppSettings.Parse(text);
            imported.LastSaveFolder = Result.LastSaveFolder; // A folder on another PC means nothing here.
            imported.EditorPlacement = Result.EditorPlacement; // Nor does another PC's window place (3.0.0).
            if (imported.Theme is "Dark" or "System" or "Light") (imported.Theme == "Dark" ? ThemeDarkBox : imported.Theme == "System" ? ThemeSystemBox : ThemeLightBox).IsChecked = true;
            imported.Theme = null; // Kept in theme.preference once OK is pressed, not in the settings.
            Result = imported.Copy(); ShowValues(imported);
            SettingsFileMessage = $"Settings imported from {System.IO.Path.GetFileName(path)}. Press OK to use them.";
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException or NotSupportedException)
        { SettingsFileMessage = "That isn't a TRT settings file. Nothing was changed."; Report(); return false; }
        Report(); return true;
    }
    private void Report() { if (ChooseSettingsFile == null) ThemedMessage.Show(this, SettingsFileMessage ?? "", "Settings File"); }
}
