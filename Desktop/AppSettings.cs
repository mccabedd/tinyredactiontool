using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace TinyRedaction.Desktop;

// Where a screenshot goes (0.12.0), set by the Output button: the editor, the clipboard or a file.
public enum CaptureOutput { Editor, Clipboard, File }
// What the Screen Recorder records (0.12.0).
public enum RecordingArea { Region, Window, FullScreen, FullScreenWithoutTaskbar }

// Settings window values (0.10.0). Stored next to the program like theme.preference; a missing or
// unreadable file gives the defaults. 0.12.0 adds the capture bar's choices.
public sealed class AppSettings
{
    public const string DefaultScreenshotShortcut = "Ctrl+PrintScreen", DefaultRecordingShortcut = "Ctrl+Shift+PrintScreen";
    // 3.6.6 (timed capture): No Delay, 3, 5 or 10 seconds. A saved 1 or 2 (offered before 3.6.6) becomes 3.
    public static readonly int[] Delays = [0, 3, 5, 10];
    public static readonly int[] FrameRates = [10, 15, 20, 25, 30];
    // 0 (0.24.0, David): no timer; the picture stays until a key moves on.
    public static readonly int[] SlideshowTimes = [0, 2, 3, 5, 8, 10, 15, 30, 60];
    // The editor's toolbar (0.24.0, David): every button in order, with "|" for a separator and ">" where the right
    // side starts (the bottom when the toolbar is vertical). Buttons in EditorHiddenButtons keep their place but
    // aren't shown. The names are the buttons' names in MainWindow.xaml.
    public const string ToolbarSeparator = "|", ToolbarRightSide = ">";
    // 3.1.3 (David): a blank gap the size of one button, as many as wanted, anywhere.
    public const string ToolbarSpacer = "_";
    // 0.27.0 (David's "TRT settings.json"): his order and hidden buttons are the defaults, with Add Image after Open.
    // 3.1.3 (David's "TRT Default Settings.json"): Save Media before Save Project, Copy and Paste in their own group.
    // 3.3.0 (David): Save, Save As (ExportButton) and Save Project, all shown; Save Media is gone.
    // 3.6.0 release (owner's exported settings, 30 Nov 2026): Slideshow and Nav Bar in their own group; OCR and Compare
    // start the right-hand side; Save Project hidden.
    // 3.6.2 release (owner's "TRT Default Settings.json", 2 Dec 2026): Select in a group of its own after Trim and Append;
    // Slideshow and Nav Bar join the view group.
    public static readonly string[] DefaultEditorToolbar =
    [
        "NewButton", "OpenButton", "AddImageButton", "OpenProjectButton", "PreviousPictureButton", "NextPictureButton", "SaveButton", "ExportButton", "SaveProjectButton", "OriginalButton", "|",
        "CopyButton", "PasteButton", "|",
        "UndoButton", "RedoButton", "DeleteButton", "|",
        "RectangleTool", "OvalTool", "PolygonTool", "|",
        "TrimToolButton", "AppendToolButton", "|",
        "SelectToolButton", "|",
        "OpaqueTool", "BlurTool", "PixelateTool", "|",
        "DrawRectangleTool", "DrawOvalTool", "TextTool", "LineTool", "PolylineTool", "FreehandTool", "|", // 3.2.0 (David): Outline, Ellipse, Text, Line, Polyline, Pen.
        "CropTool", "ResizeButton", "RotateClockwiseButton", "RotateCounterClockwiseButton", "FlipHorizontalButton", "FlipVerticalButton", "|",
        "ZoomInButton", "ZoomOutButton", "FitButton", "FitWidthButton", "ActualSizeButton", "FullScreenButton", "PanTool", "SlideshowButton", "NavBarButton", "|",
        ">", "OcrTool", "CompareButton", "|", "FileInfoButton", "|", "ToolClearRedactions", "ToolClearAnnotations", "ClearScreenButton", "|", "SettingsButton", "PanelButton",
    ];
    public static readonly string[] DefaultHiddenEditorButtons =
        ["NewButton", "AddImageButton", "OpenProjectButton", "PreviousPictureButton", "NextPictureButton", "SaveProjectButton", "OriginalButton",
         "RotateClockwiseButton", "RotateCounterClockwiseButton", "FlipHorizontalButton", "FlipVerticalButton", "ZoomInButton", "ZoomOutButton", "SettingsButton"];
    public static IEnumerable<string> EditorButtonIds => DefaultEditorToolbar.Where(id => id is not (ToolbarSeparator or ToolbarRightSide or ToolbarSpacer));
    public List<string> EditorToolbar { get; set; } = [.. DefaultEditorToolbar];
    public List<string> EditorHiddenButtons { get; set; } = [.. DefaultHiddenEditorButtons];
    // Keys for the previous and next picture (0.24.0, David), in the editor and the slideshow; Left and Right work too.
    public const string DefaultPreviousKey = "PageUp", DefaultNextKey = "PageDown";
    public string PreviousPictureKey { get; set; } = DefaultPreviousKey;
    public string NextPictureKey { get; set; } = DefaultNextKey;
    // "Ctrl+Shift+N", "Right", "PageDown": a key with any modifiers; null when it isn't a key.
    public static (ModifierKeys Modifiers, Key Key)? ParseKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var modifiers = ModifierKeys.None;
        foreach (var part in parts[..^1])
        {
            if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) modifiers |= ModifierKeys.Control;
            else if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase)) modifiers |= ModifierKeys.Shift;
            else if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase)) modifiers |= ModifierKeys.Alt;
            else return null;
        }
        if (!Enum.TryParse<Key>(parts[^1], true, out var key) || key is Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.System) return null;
        return (modifiers, key);
    }
    public static string KeyText(ModifierKeys modifiers, Key key) =>
        (modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (modifiers.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") + (modifiers.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") + key;
    public static bool Matches(string setting, ModifierKeys modifiers, Key key) => ParseKey(setting) is { } k && k.Key == key && k.Modifiers == modifiers;
    // The saved toolbar, put right: unknown names dropped, every button once (new ones in their default place), one ">".
    public static List<string> CleanToolbar(IEnumerable<string>? saved)
    {
        var known = EditorButtonIds.ToHashSet();
        var result = new List<string>(); var seen = new HashSet<string>();
        foreach (var id in saved ?? DefaultEditorToolbar)
        {
            if (id is ToolbarSeparator or ToolbarSpacer) { result.Add(id); continue; }
            if (id == ToolbarRightSide ? seen.Add(id) : known.Contains(id) && seen.Add(id)) result.Add(id);
        }
        if (!seen.Contains(ToolbarRightSide)) result.Add(ToolbarRightSide);
        // Buttons the saved list doesn't have (added in a later version) go just before the button that follows them by
        // default (3.6.0: OCR and Translate before Crop), or else after the one before them. Taken last first, so new
        // neighbours (OCR, then Translate) each find the one after them already placed.
        foreach (var (id, index) in DefaultEditorToolbar.Select((id, i) => (id, i)).Reverse())
        {
            if (!known.Contains(id) || seen.Contains(id)) continue;
            var next = index + 1 < DefaultEditorToolbar.Length ? DefaultEditorToolbar[index + 1] : null;
            if (next != null && known.Contains(next) && result.Contains(next)) { result.Insert(result.IndexOf(next), id); seen.Add(id); continue; }
            var before = DefaultEditorToolbar.Take(index).LastOrDefault(b => known.Contains(b) && result.Contains(b));
            result.Insert(before == null ? 0 : result.IndexOf(before) + 1, id); seen.Add(id);
        }
        return result;
    }
    // Candidate 6 (owner, 30 Nov 2026): OCR moved from before Crop to beside Compare. A toolbar saved by candidates 1-5
    // with OCR still where they put it (just before Crop) gets it moved once; one the user arranged otherwise is kept.
    internal static void MoveOcrBesideCompare(List<string> toolbar)
    {
        var ocr = toolbar.IndexOf("OcrTool");
        if (ocr < 0 || ocr + 1 >= toolbar.Count || toolbar[ocr + 1] != "CropTool") return;
        toolbar.RemoveAt(ocr);
        var compare = toolbar.IndexOf("CompareButton"); var nav = toolbar.IndexOf("NavBarButton");
        if (compare >= 0) toolbar.Insert(compare, "OcrTool");
        else if (nav >= 0) toolbar.Insert(nav + 1, "OcrTool");
        else toolbar.Insert(ocr, "OcrTool");
        var at = toolbar.IndexOf("OcrTool");
        if (at > 0 && toolbar[at - 1] == "NavBarButton") toolbar.Insert(at, ToolbarSeparator);
    }
    // Slideshow (0.23.0): seconds per picture, and starting again after the last.
    public int SlideshowSeconds { get; set; } = 5;
    public bool SlideshowRepeat { get; set; } = true;
    // The navigation bar (0.25.0, David): the folder's pictures along the bottom of the editor or the
    // slideshow. Always pinned in the editor; in the slideshow it can be unpinned (it then hides like the capture bar).
    public static readonly int[] NavBarSizes = [48, 72, 96];
    public const int MinNavBarSize = 32, MaxNavBarSize = 256;
    public bool NavBarInEditor { get; set; } // 3.1.3: shown by default; 3.6.0 release (owner's exported settings): hidden.
    public bool NavBarInSlideshow { get; set; } = true;
    public bool NavBarPinnedInSlideshow { get; set; } = true;
    public const int DefaultNavBarSize = 48; // 3.1.3: David's default (was 72).
    public int NavBarThumbnailSize { get; set; } = DefaultNavBarSize;
    public bool SmallIcons { get; set; }
    public bool VerticalToolbar { get; set; }
    public string ScreenshotShortcut { get; set; } = DefaultScreenshotShortcut;
    public string RecordingShortcut { get; set; } = DefaultRecordingShortcut;
    [JsonConverter(typeof(LenientEnum<CaptureOutput>))] public CaptureOutput Output { get; set; } = CaptureOutput.Editor;
    public bool CaptureMousePointer { get; set; }
    // 3.6.6: the Default Capture Delay (Settings › Capture Bar). The capture bar's timer starts each session from it.
    public int CaptureDelaySeconds { get; set; }
    public bool FullScreenAllMonitors { get; set; }
    [JsonConverter(typeof(LenientEnum<RecordingArea>))] public RecordingArea RecordingArea { get; set; } = RecordingArea.Region;
    public int RecordingFramesPerSecond { get; set; } = 15;
    public bool RecordMousePointer { get; set; } = true;
    // 0.22.4 (David: dark mode was lost on import): the theme is kept in theme.preference, and travels only in an
    // exported settings file (Light, Dark or System).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Theme { get; set; }
    // 0.13.0: a yellow ring round the pointer while a mouse button is pressed, so clicks show in the video.
    public bool RecordMouseClicks { get; set; } = true;
    // The capture bar's ✕: false hides TRT in the notification area (the inherited default), true quits.
    public bool CloseButtonQuits { get; set; }
    // 3.0.0 (David): how the editor was last closed (MainWindow.PlacementText); none opens it maximised.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? EditorPlacement { get; set; }
    public double? BarLeft { get; set; }
    public double? BarTop { get; set; }
    // 0.14.0: which capture bar buttons show, in their order (the Menu button always shows, last), and
    // the width of the red tab the bar hides into at the top of the screen.
    public static readonly string[] BarButtonIds = ["ActiveWindow", "WindowObject", "Region", "Freehand", "FullScreen", "Scrolling", "Timer", "Recorder", "Ocr", "Ruler", "Editor", "Output"];
    // 3.6.0: the buttons a settings file from before 3.6.0 knew about. A button missing from BarButtons is hidden, so a
    // new one would never appear for people who already had settings; KnownBarButtons (saved from 3.6.0) tells "hidden"
    // apart from "didn't exist yet", and a button that didn't exist yet is shown in its default place.
    private static readonly string[] BarButtonsBefore360 = ["ActiveWindow", "WindowObject", "Region", "Freehand", "FullScreen", "Scrolling", "Recorder", "Ruler", "Editor", "Output"];
    public List<string> KnownBarButtons { get; set; } = [.. BarButtonIds];
    public const int MinStripWidth = 30, MaxStripWidth = 600, DefaultStripWidth = 30; // 3.1.3: 30; 3.6.0 release (owner's exported settings): 60; 3.6.2 release: 30 again.
    // 0.27.0 (David's settings file): his order, without the Ruler (Settings › Capture bar shows it again).
    // 3.6.0 (specs/03 M2): OCR straight after the Screen Recorder. Candidate 5 (owner, 30 Nov 2026): Grab & Translate is
    // no longer a button of its own but one of OCR's choices (OcrAction), so a saved "Translate" is dropped.
    // 3.6.6: the Capture Delay timer straight after the capture buttons; shown for new and upgraded settings alike.
    public static readonly string[] DefaultBarButtons = ["Region", "Freehand", "ActiveWindow", "WindowObject", "FullScreen", "Scrolling", "Timer", "Recorder", "Ocr", "Editor", "Output"];
    public List<string> BarButtons { get; set; } = [.. DefaultBarButtons];
    public int StripWidth { get; set; } = DefaultStripWidth;
    public string? LastSaveFolder { get; set; }
    // 0.18.0 (David): the capture bar can be switched off (TRT then lives in the notification area), and
    // two more shortcuts show/hide the bar and open the editor. An empty shortcut means none.
    public const string DefaultBarShortcut = "Ctrl+Alt+B", DefaultEditorShortcut = "Ctrl+Alt+E";
    public bool ShowCaptureBar { get; set; } = true;
    public string BarShortcut { get; set; } = DefaultBarShortcut;
    public string EditorShortcut { get; set; } = DefaultEditorShortcut;
    // Where the red tab sits along the top edge: under the bar's left end, or at a set place (0-100 % across).
    public bool StripAtSetPlace { get; set; }
    public int StripPositionPercent { get; set; } = 50;
    // The editor's options bar (colour, width, font...) can be hidden: the floating style windows have the same choices.
    public bool HideOptionsBar { get; set; } = true; // 0.27.0: David's default.
    // 3.2.0 (David): new Solid Fill redactions match the colour around them (Auto in the redaction window). Off to start.
    public bool AutoRedactionColour { get; set; }
    // 3.5.2 (specs/01 §02): the region popup's two style profiles (RedactionProfile). TRT starts in Safe every time.
    public RedactionProfile SafeProfile { get; set; } = RedactionProfile.Safe();
    public RedactionProfile AnnotationProfile { get; set; } = RedactionProfile.Annotation();
    // 3.2.0 (David): the line width new outlines, ellipses, lines and arrows, polylines and pen strokes start with (was 6).
    public const int MinLineWidth = 1, MaxLineWidth = 20, DefaultLineWidth = 4;
    public int LineWidth { get; set; } = DefaultLineWidth;
    // 3.2.0 (David): a single click on the notification-area icon opens the editor and a double-click shows the capture
    // bar; false swaps them back (the bar on a single click, as before).
    public bool TrayClickOpensEditor { get; set; } = true;
    // 3.2.0 (David): when TRT starts, the capture bar waits in the red tab at the top of the screen.
    public bool StartBarInTab { get; set; } = true;
    // 3.6.0 (specs/03 M2) Settings › OCR: the language to read ("auto", or Tesseract codes such as "isl+eng"), whether the
    // text read is copied to the clipboard as well (a managed policy can stop that), and enlarging small text first.
    public const string AutomaticOcrLanguage = "auto";
    public string OcrLanguage { get; set; } = AutomaticOcrLanguage;
    public bool OcrCopyText { get; set; } = true;
    public bool OcrEnlargeSmallText { get; set; } = true;
    // 3.6.0 candidate 5 (owner, 30 Nov 2026): what OCR does with the selection (Copy Text, Translate Text or Translate
    // Picture), chosen under the selection and remembered, so Enter repeats the last choice. 3.6.0 release (owner's
    // exported settings): Translate Text to start with; 3.6.2 release (owner's settings, 2 Dec 2026): Translate Picture.
    // Copy Text is still used wherever translation is turned off.
    [JsonConverter(typeof(LenientEnum<OcrAction>))] public OcrAction OcrAction { get; set; } = OcrAction.TranslatePicture;
    // 3.6.0 (specs/03 M3) Settings › Translation. Online providers need the network switch. Candidate 3 (owner's decision,
    // 30 Nov 2026, overriding A07 / 06.x): a fresh install uses Google Translate with the network
    // switch on; managed policy still blocks online translation. An unknown provider in settings.json still falls back to
    // Offline. API keys are never here (CredentialStore). Candidate 5 (owner's decision D8, 30 Nov 2026): review before
    // sending starts off; Settings › Translation › Show Me the Text Before It Is Translated turns it on.
    public string TranslationProvider { get; set; } = Translation.ProviderIds.GoogleFree;
    public bool TranslationNetworkEnabled { get; set; } = true;
    // Candidate 6 (owner: "should be Off by default"): saved under a new name, so the value candidates 1-5 saved (on, by
    // their default) is not read and the setting starts off once. No released TRT had it.
    [JsonPropertyName("TranslationReview")] public bool TranslationReviewBeforeSend { get; set; }
    public bool TranslationCopyText { get; set; } = true;
    // 3.6.0 quality Stage D (owner's choice): numbers, prices, names and text already in the target language are kept
    // as they were, not sent or repainted.
    public bool TranslationKeepUnchanged { get; set; } = true;
    public string TranslationSource { get; set; } = Translation.TranslationLanguages.Automatic;
    public string TranslationTarget { get; set; } = "en";
    public string? LibreTranslateEndpoint { get; set; }
    public string? OpenAiEndpoint { get; set; }
    public string? OpenAiModel { get; set; }
    public bool TranslationAllowLoopbackHttp { get; set; }
    // Settings › Components: a local folder of the user's choosing for optional components (null: the usual place).
    public string? ComponentFolder { get; set; }

    internal static string Path { get; set; } = System.IO.Path.Combine(ProgramFolder, "settings.json");
    // The folder people see the program in. A standalone .exe unpacks itself to a temporary folder
    // (AppContext.BaseDirectory), so its settings live beside the .exe instead (0.13.0).
    // 3.6.0 candidate 5 (David: an update lost every setting): the folder is the running .exe's, unless TRT runs through
    // dotnet.exe. It was decided from an empty Assembly.Location, but the 3.6.0 .exe unpacks its code too, so settings
    // went to a temporary folder named afresh for every build.
    internal static string ProgramFolder => FolderOf(Environment.ProcessPath) ?? AppContext.BaseDirectory;
    internal static string? FolderOf(string? process) =>
        string.IsNullOrEmpty(process) || System.IO.Path.GetFileName(process).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) ? null : System.IO.Path.GetDirectoryName(process);
    // Settings and the theme a 3.6.0 candidate left in its temporary folder are moved beside the .exe once, the newest
    // first, when nothing is there yet. Returns the files moved.
    internal static List<string> MoveOutOfTemporary(string programFolder, string temporaryRoot)
    {
        var moved = new List<string>();
        try
        {
            if (!Directory.Exists(temporaryRoot) || System.IO.Path.GetFullPath(programFolder).StartsWith(System.IO.Path.GetFullPath(temporaryRoot), StringComparison.OrdinalIgnoreCase)) return moved;
            foreach (var name in new[] { "settings.json", "theme.preference" })
            {
                var target = System.IO.Path.Combine(programFolder, name);
                if (File.Exists(target)) continue;
                var newest = Directory.EnumerateDirectories(temporaryRoot, "TinyRedactionTool*").SelectMany(Directory.EnumerateDirectories)
                    .Select(d => new FileInfo(System.IO.Path.Combine(d, name))).Where(f => f.Exists).MaxBy(f => f.LastWriteTimeUtc);
                if (newest == null) continue;
                File.Copy(newest.FullName, target); moved.Add(target);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return moved;
    }
    internal static string TemporaryRoot => System.IO.Path.Combine(System.IO.Path.GetTempPath(), ".net");
    public static AppSettings Load()
    {
        try
        {
            if (Updater.CanReplaceItself && Path == System.IO.Path.Combine(ProgramFolder, "settings.json")) MoveOutOfTemporary(ProgramFolder, TemporaryRoot);
            if (!File.Exists(Path)) return new();
            return Parse(File.ReadAllText(Path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return new(); }
    }
    // Settings from JSON (settings.json, or a file imported in Settings, 0.22.0): anything out of range is put
    // back to its default. Throws JsonException when the text is not TRT settings at all.
    public static AppSettings Parse(string json)
    {
        {
            var loaded = JsonSerializer.Deserialize<AppSettings>(json) ?? throw new JsonException("The file holds no settings.");
            if (ParseShortcut(loaded.ScreenshotShortcut) == null) loaded.ScreenshotShortcut = DefaultScreenshotShortcut;
            if (ParseShortcut(loaded.RecordingShortcut) == null) loaded.RecordingShortcut = DefaultRecordingShortcut;
            if (loaded.CaptureDelaySeconds is 1 or 2) loaded.CaptureDelaySeconds = 3; // 3.6.6: the shortest delay now offered.
            if (!Delays.Contains(loaded.CaptureDelaySeconds)) loaded.CaptureDelaySeconds = 0;
            if (!FrameRates.Contains(loaded.RecordingFramesPerSecond)) loaded.RecordingFramesPerSecond = 15;
            if (!SlideshowTimes.Contains(loaded.SlideshowSeconds)) loaded.SlideshowSeconds = 5;
            // 0.26.0: any height the bar was dragged to, within NavigationBar's limits.
            if (loaded.NavBarThumbnailSize is < MinNavBarSize or > MaxNavBarSize) loaded.NavBarThumbnailSize = DefaultNavBarSize;
            if (loaded.LineWidth is < MinLineWidth or > MaxLineWidth) loaded.LineWidth = DefaultLineWidth;
            loaded.SafeProfile = (loaded.SafeProfile ?? RedactionProfile.Safe()).Cleaned(RedactionProfile.Safe());
            loaded.AnnotationProfile = (loaded.AnnotationProfile ?? RedactionProfile.Annotation()).Cleaned(RedactionProfile.Annotation());
            loaded.EditorToolbar = CleanToolbar(loaded.EditorToolbar);
            bool beforeC6; using (var document = JsonDocument.Parse(json)) beforeC6 = document.RootElement.ValueKind == JsonValueKind.Object && !document.RootElement.TryGetProperty("TranslationReview", out _);
            if (beforeC6) MoveOcrBesideCompare(loaded.EditorToolbar);
            loaded.EditorHiddenButtons = (loaded.EditorHiddenButtons ?? [.. DefaultHiddenEditorButtons]).Where(EditorButtonIds.Contains).Distinct().ToList();
            if (ParseKey(loaded.PreviousPictureKey) == null) loaded.PreviousPictureKey = DefaultPreviousKey;
            if (ParseKey(loaded.NextPictureKey) == null) loaded.NextPictureKey = DefaultNextKey;
            if (!Enum.IsDefined(loaded.Output)) loaded.Output = CaptureOutput.Editor;
            if (!Enum.IsDefined(loaded.RecordingArea)) loaded.RecordingArea = RecordingArea.Region;
            if (!Enum.IsDefined(loaded.OcrAction)) loaded.OcrAction = OcrAction.TranslatePicture;
            loaded.BarButtons = (loaded.BarButtons ?? [.. DefaultBarButtons]).Where(BarButtonIds.Contains).Distinct().ToList();
            bool hasKnown; using (var document = JsonDocument.Parse(json)) hasKnown = document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(nameof(KnownBarButtons), out _);
            var known = hasKnown && loaded.KnownBarButtons != null ? loaded.KnownBarButtons : [.. BarButtonsBefore360];
            foreach (var (id, index) in DefaultBarButtons.Select((id, i) => (id, i)))
            {
                if (known.Contains(id) || loaded.BarButtons.Contains(id)) continue;
                var before = DefaultBarButtons.Take(index).LastOrDefault(loaded.BarButtons.Contains);
                loaded.BarButtons.Insert(before == null ? 0 : loaded.BarButtons.IndexOf(before) + 1, id);
            }
            loaded.KnownBarButtons = [.. BarButtonIds];
            if (!Ocr.OcrLanguages.IsValidSetting(loaded.OcrLanguage)) loaded.OcrLanguage = AutomaticOcrLanguage;
            if (!Translation.ProviderIds.All.Contains(loaded.TranslationProvider)) loaded.TranslationProvider = Translation.ProviderIds.Offline;
            if (!Translation.TranslationLanguages.IsSource(loaded.TranslationSource)) loaded.TranslationSource = Translation.TranslationLanguages.Automatic;
            if (!Translation.TranslationLanguages.IsTarget(loaded.TranslationTarget)) loaded.TranslationTarget = "en";
            if (loaded.OpenAiModel is { Length: > 200 }) loaded.OpenAiModel = null;
            foreach (var text in new[] { loaded.LibreTranslateEndpoint, loaded.OpenAiEndpoint, loaded.ComponentFolder }) if (text is { Length: > 2048 }) { loaded.LibreTranslateEndpoint = loaded.OpenAiEndpoint = loaded.ComponentFolder = null; break; }
            loaded.StripWidth = Math.Clamp(loaded.StripWidth, MinStripWidth, MaxStripWidth);
            loaded.StripPositionPercent = Math.Clamp(loaded.StripPositionPercent, 0, 100);
            if (loaded.BarShortcut is not "" && ParseShortcut(loaded.BarShortcut) == null) loaded.BarShortcut = DefaultBarShortcut;
            if (loaded.EditorShortcut is not "" && ParseShortcut(loaded.EditorShortcut) == null) loaded.EditorShortcut = DefaultEditorShortcut;
            return loaded;
        }
    }
    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
    public bool Save()
    {
        try { File.WriteAllText(Path, ToJson()); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
    public AppSettings Copy() { var copy = (AppSettings)MemberwiseClone(); copy.BarButtons = [.. BarButtons]; copy.KnownBarButtons = [.. KnownBarButtons];
 copy.EditorToolbar = [.. EditorToolbar]; copy.EditorHiddenButtons = [.. EditorHiddenButtons]; copy.SafeProfile = SafeProfile.Copy(); copy.AnnotationProfile = AnnotationProfile.Copy(); return copy; }

    // "Ctrl+Shift+PrintScreen" <-> modifiers and key. A shortcut needs Ctrl or Alt, except
    // Print Screen and F1-F24 on their own; Windows-key combinations are reserved by Windows.
    public static (ModifierKeys Modifiers, Key Key)? ParseShortcut(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var modifiers = ModifierKeys.None; Key? key = null;
        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl": modifiers |= ModifierKeys.Control; break;
                case "shift": modifiers |= ModifierKeys.Shift; break;
                case "alt": modifiers |= ModifierKeys.Alt; break;
                default:
                    if (key != null || !Enum.TryParse<Key>(part == "PrintScreen" ? "Snapshot" : part, out var k)) return null;
                    key = k; break;
            }
        }
        return key is { } found && IsAllowed(modifiers, found) ? (modifiers, found) : null;
    }
    public static bool IsAllowed(ModifierKeys modifiers, Key key)
    {
        if (key is Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System) return false;
        if (modifiers.HasFlag(ModifierKeys.Windows)) return false;
        return key == Key.Snapshot || key is >= Key.F1 and <= Key.F24 || modifiers.HasFlag(ModifierKeys.Control) || modifiers.HasFlag(ModifierKeys.Alt);
    }
    public static string FormatShortcut(ModifierKeys modifiers, Key key) =>
        string.Join("+", new[] { modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl" : null, modifiers.HasFlag(ModifierKeys.Shift) ? "Shift" : null, modifiers.HasFlag(ModifierKeys.Alt) ? "Alt" : null, key == Key.Snapshot ? "PrintScreen" : key.ToString() }.Where(p => p != null));
    // How a shortcut reads to people: "Ctrl+Shift+Print Screen".
    public static string DisplayShortcut(string shortcut) => shortcut.Replace("PrintScreen", "Print Screen");
}

/// <summary>3.6.0 candidate 5: what OCR does with the text in a selection.</summary>
public enum OcrAction { CopyText, TranslateText, TranslatePicture }
// Candidate 5: an enum setting written by name or number; anything unknown reads as the type's default (then corrected by
// Parse), so one bad value never throws away the whole settings file.
internal sealed class LenientEnum<T> : JsonConverter<T> where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && Enum.TryParse<T>(reader.GetString(), false, out var named) && Enum.IsDefined(named)) return named;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number) && Enum.IsDefined(typeof(T), number)) return (T)Enum.ToObject(typeof(T), number);
        reader.Skip();
        return (T)Enum.ToObject(typeof(T), -1);
    }
    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}
