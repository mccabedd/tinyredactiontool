// TRT 3.6.6 (timed capture): the capture bar's Capture Delay (Timer), the Default Capture Delay setting, the countdown,
// and the rule that the picture is taken first when the countdown ends (a marker window that appears during the
// countdown, as a menu or tooltip would, and goes away when the selection screen opens, must be in the picture).
// `--release-366-only` runs these alone; `--timer-bench <folder> [--runs N] [--cycles N]` measures the delays and the
// resources of repeated timed, cancelled and immediate captures (development only; writes CSV files to the folder).
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TinyRedaction.Core;
using TinyRedaction.Desktop;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

internal static class Release366Checks
{
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr process, uint flags);
    private static readonly Color Marker = Color.FromRgb(251, 3, 247);

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
    private static T Wait<T>(Func<Task<T>> operation, int seconds = 60)
    {
        Task<T>? task = null; var frame = new DispatcherFrame(); var deadline = DateTime.UtcNow.AddSeconds(seconds);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) => { Program.Progress("3.6.6 timed capture step"); if (task?.IsCompleted == true || DateTime.UtcNow >= deadline) frame.Continue = false; };
        Dispatcher.CurrentDispatcher.BeginInvoke(() => { task = operation(); }); timer.Start(); Dispatcher.PushFrame(frame); timer.Stop();
        if (task?.IsCompleted != true) throw new TimeoutException("Timed capture step timed out.");
        return task.GetAwaiter().GetResult();
    }
    private static void Wait(Func<Task> operation, int seconds = 60) => Wait(async () => { await operation(); return true; }, seconds);
    // Runs `action` on the UI thread `ms` after now (while a capture is awaited).
    private static void After(int ms, Action action)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); action(); }; timer.Start();
    }
    // Answers the selection screen: runs `answer` on each CaptureOverlay that opens.
    private sealed class OverlayAnswer : IDisposable
    {
        private readonly Forms.Timer timer = new() { Interval = 30 };
        public int Answered;
        public OverlayAnswer(Action<CaptureOverlay> answer)
        {
            timer.Tick += (_, _) =>
            {
                foreach (var overlay in Forms.Application.OpenForms.OfType<CaptureOverlay>().ToList())
                    if (overlay.Visible && overlay.DialogResult == Forms.DialogResult.None) { answer(overlay); Answered++; }
            };
            timer.Start();
        }
        public void Dispose() { timer.Stop(); timer.Dispose(); }
    }
    private static void SelectAll(CaptureOverlay overlay)
    {
        var area = ScreenCapture.VirtualScreen;
        typeof(CaptureOverlay).GetProperty(nameof(CaptureOverlay.SelectedRegion))!.GetSetMethod(true)!.Invoke(overlay, [area]);
        typeof(CaptureOverlay).GetProperty(nameof(CaptureOverlay.ClickedPoint))!.GetSetMethod(true)!.Invoke(overlay, [new Drawing.Point(area.X + 10, area.Y + 10)]);
        overlay.DialogResult = Forms.DialogResult.OK;
    }
    // Something that appears during the countdown, as a menu or tooltip would: never activated, on top, a colour that
    // nothing else on screen has.
    private static Window ShowMarker()
    {
        var area = SystemParameters.WorkArea;
        var marker = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true,
            Width = 160, Height = 120, Left = area.Left + 60, Top = area.Top + 60, Background = new SolidColorBrush(Marker), Title = "3.6.6 transient marker",
        };
        marker.Show(); return marker;
    }
    private static int MarkerPixels(BitmapSource? image)
    {
        if (image == null) return -1;
        var bgra = image.Format.Equals(PixelFormats.Bgra32) ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4]; bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);
        var n = 0;
        for (var i = 0; i < pixels.Length; i += 4) if (Math.Abs(pixels[i] - Marker.B) < 6 && Math.Abs(pixels[i + 1] - Marker.G) < 6 && Math.Abs(pixels[i + 2] - Marker.R) < 6) n++;
        return n;
    }
    private static void ClearClipboard() { try { Clipboard.SetText("3.6.6 nothing captured"); } catch (COMException) { } }
    private static bool ClipboardUntouched() { try { return Clipboard.ContainsText() && Clipboard.GetText() == "3.6.6 nothing captured"; } catch (COMException) { return false; } }

    private static CaptureController NewController(string temp)
    {
        var controller = new CaptureController(new ManagedPolicy(), false, temp);
        controller.EditorFactory = () => new MainWindow(controller.Policy) { WindowState = WindowState.Normal, Width = 1000, Height = 700, Left = -20000, Top = 0, ShowInTaskbar = false, ShowActivated = false, ConfirmKeepQuestion = (_, _, _) => true };
        controller.Ask = (_, _, _) => true;
        controller.Start();
        var settings = controller.Settings.Copy();
        settings.BarButtons = [.. AppSettings.DefaultBarButtons]; settings.ShowCaptureBar = true; settings.Output = CaptureOutput.Clipboard;
        settings.FullScreenAllMonitors = true; settings.CaptureMousePointer = false; settings.CaptureDelaySeconds = 0;
        controller.Apply(settings);
        if (controller.Bar is { } bar) { bar.Left = 40; bar.Top = 40; bar.Show(); bar.UpdateLayout(); }
        Pump();
        return controller;
    }

    public static void Run(string output, Action<bool, string> check)
    {
        SettingsChecks(check);
        SettingsWindowChecks(check);
        var temp = Path.Combine(output, "release366"); Directory.CreateDirectory(temp);
        var escape = CaptureController.EscapeDown;
        try { ControllerChecks(temp, check); }
        finally { CaptureController.EscapeDown = escape; }
    }

    // ---- Settings: values, upgrade, validation -----------------------------------------------------------------------
    private static void SettingsChecks(Action<bool, string> check)
    {
        check(AppSettings.Delays.SequenceEqual([0, 3, 5, 10]) && new AppSettings().CaptureDelaySeconds == 0,
            "3.6.6 settings: the delays are No Delay, 3, 5 and 10 seconds, and a new configuration starts with No Delay");
        var parsed = new[] { 0, 1, 2, 3, 5, 7, 10, -4, 60 }.Select(d => AppSettings.Parse(JsonSerializer.Serialize(new { CaptureDelaySeconds = d })).CaptureDelaySeconds).ToArray();
        check(parsed.SequenceEqual([0, 3, 3, 3, 5, 0, 10, 0, 0]), "3.6.6 settings: a saved delay is kept if offered; 1 or 2 seconds (offered before 3.6.6) becomes 3; anything else becomes No Delay (" + string.Join(",", parsed) + ")");
        check(AppSettings.Parse("{}").CaptureDelaySeconds == 0, "3.6.6 settings: an upgraded configuration without a delay gets No Delay");
        var d = AppSettings.DefaultBarButtons.ToList();
        check(d.Contains("Timer") && d.IndexOf("Timer") == d.IndexOf("Scrolling") + 1 && AppSettings.BarButtonIds.Contains("Timer"),
            "3.6.6 settings: Capture Delay (Timer) is on the bar by default, straight after the capture buttons");
        // Upgraded 3.6.5 settings (KnownBarButtons saved without Timer): the timer appears in its place.
        var known365 = AppSettings.BarButtonIds.Where(id => id != "Timer").ToArray();
        var up = AppSettings.Parse(JsonSerializer.Serialize(new { BarButtons = new[] { "Region", "FullScreen", "Scrolling", "Recorder", "Editor", "Output" }, KnownBarButtons = known365, CaptureDelaySeconds = 5 }));
        check(up.BarButtons.SequenceEqual(["Region", "FullScreen", "Scrolling", "Timer", "Recorder", "Editor", "Output"]) && up.CaptureDelaySeconds == 5,
            "3.6.6 settings: a 3.6.5 configuration gets the timer after its capture buttons and keeps its delay (" + string.Join(",", up.BarButtons) + ")");
        var noScroll = AppSettings.Parse(JsonSerializer.Serialize(new { BarButtons = new[] { "Region", "Editor" }, KnownBarButtons = known365 }));
        check(noScroll.BarButtons.SequenceEqual(["Region", "Timer", "Editor"]), "3.6.6 settings: the timer follows the last capture button the user kept (" + string.Join(",", noScroll.BarButtons) + ")");
        var hidden = AppSettings.Parse(JsonSerializer.Serialize(new { BarButtons = new[] { "Region", "Editor" }, KnownBarButtons = AppSettings.BarButtonIds }));
        check(!hidden.BarButtons.Contains("Timer"), "3.6.6 settings: a timer the user took off the bar stays off");
        var copy = up.Copy(); copy.CaptureDelaySeconds = 10;
        check(up.CaptureDelaySeconds == 5 && AppSettings.Parse(JsonSerializer.Serialize(copy)).CaptureDelaySeconds == 10, "3.6.6 settings: the default delay is saved and read back (portable JSON)");
    }

    // ---- Settings window: Default Capture Delay and the timer's visibility on the Capture Bar page -----------------
    private static void SettingsWindowChecks(Action<bool, string> check)
    {
        var window = new SettingsWindow(new AppSettings { CaptureDelaySeconds = 5 });
        var choice = (ComboBox)window.FindName("DelayChoice");
        DependencyObject? node = choice; while (node != null && node is not TabItem) node = LogicalTreeHelper.GetParent(node);
        check(node is TabItem { Header: "Capture Bar" }, "3.6.6 Settings: Default Capture Delay is on the Capture Bar page");
        check(choice.Items.Cast<int>().SequenceEqual([0, 3, 5, 10]) && choice.SelectedItem is 5, "3.6.6 Settings: Default Capture Delay offers No Delay, 3, 5 and 10 seconds and shows the saved one");
        // What the closed box shows for each choice (the selection box draws the item through its template).
        window.Left = -20000; window.ShowActivated = false; window.Show();
        ((TabControl)window.FindName("Tabs")).SelectedItem = node; window.UpdateLayout();
        var names = AppSettings.Delays.Select(v => { choice.SelectedItem = v; window.UpdateLayout(); Pump(); return string.Join("", Texts(choice)); }).ToArray();
        check(names.SequenceEqual(["No Delay", "3 Seconds", "5 Seconds", "10 Seconds"]), "3.6.6 Settings: the chosen delay reads No Delay, 3 Seconds, 5 Seconds or 10 Seconds in the closed box (" + string.Join(" | ", names) + ")");
        choice.SelectedItem = 5;
        check(SettingsWindow.BarButtonLabel("Timer") == "Capture Delay (Timer)" && window.BarButtonChoices.Any(c => (string)c.Tag == "Timer" && c.IsChecked == true),
            "3.6.6 Settings: the Capture Bar page lists Capture Delay (Timer), ticked by default");
        choice.SelectedItem = 10;
        window.BarButtonChoices.First(c => (string)c.Tag == "Timer").IsChecked = false;
        var result = window.Collect(); window.Close();
        check(result.CaptureDelaySeconds == 10 && !result.BarButtons.Contains("Timer"), "3.6.6 Settings: the chosen default and the timer's visibility are returned");
        // Reset shows every button, the timer included.
        var reset = new SettingsWindow(new AppSettings { BarButtons = ["Region"] });
        typeof(SettingsWindow).GetMethod("ResetBarButtons", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(reset, [null!, null!]);
        check(reset.BarButtonChoices.Any(c => (string)c.Tag == "Timer" && c.IsChecked == true), "3.6.6 Settings: Reset puts the timer back on the bar");
        reset.Close();
    }

    private static IEnumerable<string> Texts(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock { Text.Length: > 0 } text && text.IsVisible) yield return text.Text;
            foreach (var inner in Texts(child)) yield return inner;
        }
    }

    // ---- The bar, the session delay and the countdown ----------------------------------------------------------------
    private static void ControllerChecks(string temp, Action<bool, string> check)
    {
        using var controller = NewController(temp);
        var bar = controller.Bar!;
        var timer = (Button)bar.FindName("TimerButton");
        check(bar.CaptureButtons.Children.Contains(timer) && timer.IsVisible && (string)timer.ToolTip == "Capture Delay" && (string)timer.Tag == "",
            "3.6.6 bar: the timer is on the bar, its tooltip is Capture Delay, and it shows no number with No Delay");
        var items = ((ContextMenu)bar.FindName("TimerMenu")).Items.OfType<MenuItem>().ToList();
        check(items.Select(i => (string)i.Header).SequenceEqual(["_No Delay", "_3 Seconds", "_5 Seconds", "_10 Seconds"]) && items[0].IsChecked && items.Skip(1).All(i => !i.IsChecked),
            "3.6.6 bar: the timer's menu offers No Delay, 3, 5 and 10 Seconds, No Delay ticked");
        // A delay chosen on the bar lasts for this session only.
        items[2].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        check(controller.SessionDelaySeconds == 5 && (string)timer.Tag == "5s" && items[2].IsChecked && !items[0].IsChecked && controller.Settings.CaptureDelaySeconds == 0,
            "3.6.6 bar: choosing 5 Seconds shows 5s and ticks it, without changing the default");
        check(System.Windows.Automation.AutomationProperties.GetName(timer) == "Capture Delay: 5 Seconds", "3.6.6 bar: screen readers hear the delay");
        controller.SetSessionDelay(10); check((string)timer.Tag == "10s", "3.6.6 bar: 10 Seconds shows 10s");
        controller.SetSessionDelay(7); check(controller.SessionDelaySeconds == 10, "3.6.6 bar: a delay the menu doesn't offer is refused");
        timer.UpdateLayout(); var wide = timer.ActualWidth;
        controller.SetSessionDelay(0); timer.UpdateLayout();
        check((string)timer.Tag == "" && timer.ActualWidth < wide, "3.6.6 bar: No Delay shows the clock alone");
        // Settings: same default kept → session kept; changed default → session follows it.
        controller.SetSessionDelay(3);
        var s = controller.Settings.Copy(); controller.Apply(s);
        check(controller.SessionDelaySeconds == 3, "3.6.6 session: Settings OK without changing the default keeps this session's delay");
        s = controller.Settings.Copy(); s.CaptureDelaySeconds = 5; controller.Apply(s);
        check(controller.SessionDelaySeconds == 5 && (string)timer.Tag == "5s", "3.6.6 session: a new default in Settings becomes this session's delay");
        // Hidden timer → no delay; shown again → the default.
        controller.SetSessionDelay(10);
        s = controller.Settings.Copy(); s.BarButtons.Remove("Timer"); controller.Apply(s);
        check(controller.EffectiveDelaySeconds == 0 && !bar.CaptureButtons.Children.Contains(timer), "3.6.6 session: with the timer off the bar, captures are not delayed");
        s = controller.Settings.Copy(); s.BarButtons.Insert(s.BarButtons.IndexOf("Scrolling") + 1, "Timer"); controller.Apply(s);
        check(controller.EffectiveDelaySeconds == 5 && (string)timer.Tag == "5s", "3.6.6 session: put back on the bar, the timer starts again from the default");
        s = controller.Settings.Copy(); s.ShowCaptureBar = false; controller.Apply(s);
        check(controller.EffectiveDelaySeconds == 0, "3.6.6 session: with the capture bar switched off, captures are not delayed");
        s = controller.Settings.Copy(); s.ShowCaptureBar = true; s.CaptureDelaySeconds = 0; controller.Apply(s); bar.Show(); bar.Left = 40; bar.Top = 40;
        check(CaptureController.TimedModes.SequenceEqual([CaptureMode.ActiveWindow, CaptureMode.Object, CaptureMode.Rectangle, CaptureMode.Freehand, CaptureMode.FullScreen]),
            "3.6.6 modes: the timer applies to Active Window, Window or Object, Rectangle, Freehand and Full Screen (not the scrolling captures)");

        // A restart starts from the default again (a new session reads the saved default, not the bar's last choice).
        s = controller.Settings.Copy(); s.CaptureDelaySeconds = 3; controller.Apply(s); controller.SetSessionDelay(10); controller.Settings.Save();
        using (var restarted = new CaptureController(new ManagedPolicy(), false, temp))
        {
            restarted.Start(); restarted.Bar!.Left = -20000;
            check(restarted.SessionDelaySeconds == 3, "3.6.6 session: after a restart the timer is back to the default (3), not the bar's last choice (10)");
        }
        s = controller.Settings.Copy(); s.CaptureDelaySeconds = 0; controller.Apply(s); controller.Settings.Save();

        // No delay: unchanged behaviour (no countdown, quick).
        ClearClipboard(); var before = controller.LastPictureAfter;
        var watch = Stopwatch.StartNew(); Wait(() => controller.CaptureAsync(CaptureMode.FullScreen)); watch.Stop();
        check(watch.ElapsedMilliseconds < 2000 && controller.LastPictureAfter == before && !ClipboardUntouched(),
            $"3.6.6 no delay: Full Screen captures straight away as before ({watch.ElapsedMilliseconds} ms)");

        // Timed Full Screen: a marker that appears 1.5 s into the countdown is in the picture; the picture is taken 3 s after
        // the capture was asked for; nothing TRT does between the end and the picture changes the window in front or the pointer.
        controller.SetSessionDelay(3); ClearClipboard();
        Window? marker = null; IntPtr frontBefore = IntPtr.Zero, frontAtPicture = IntPtr.Zero; Drawing.Point pointerBefore = default, pointerAtPicture = default;
        var barHiddenDuring = false; var countingDuring = false;
        controller.TimedPictureTaking = () => { frontAtPicture = GetForegroundWindow(); pointerAtPicture = Forms.Cursor.Position; };
        After(1500, () => { marker = ShowMarker(); barHiddenDuring = !bar.IsVisible; countingDuring = controller.CountingDown; });
        After(2700, () => { frontBefore = GetForegroundWindow(); pointerBefore = Forms.Cursor.Position; });
        Wait(() => controller.CaptureAsync(CaptureMode.FullScreen));
        var picture = Transparency.ClipboardPicture(); marker?.Close();
        var after = controller.LastPictureAfter?.TotalMilliseconds ?? -1;
        check(controller.LastCountdownResult == "captured" && after >= 3000 && after < 3300, $"3.6.6 timed Full Screen: the picture is taken 3 s after asking ({after:0} ms)");
        check(barHiddenDuring && countingDuring && bar.IsVisible && !controller.CountingDown, "3.6.6 timed Full Screen: the bar is hidden during the countdown and back afterwards");
        check(MarkerPixels(picture) > 15000, $"3.6.6 timed Full Screen: what appeared during the countdown is in the picture ({MarkerPixels(picture)} marker pixels)");
        check(frontAtPicture == frontBefore && pointerAtPicture == pointerBefore, "3.6.6 timed Full Screen: the window in front and the pointer are unchanged at the moment of the picture");
        controller.TimedPictureTaking = null;

        // Timed Rectangle: the screen is frozen when the countdown ends, BEFORE the selection screen opens. The marker
        // closes as the selection screen appears (as a menu closes when it loses focus) and must still be in the picture.
        controller.SetSessionDelay(3); ClearClipboard(); marker = null;
        After(1500, () => marker = ShowMarker());
        using (new OverlayAnswer(overlay => { marker?.Close(); Pump(); SelectAll(overlay); }))
            Wait(() => controller.CaptureAsync(CaptureMode.Rectangle));
        picture = Transparency.ClipboardPicture(); marker?.Close();
        after = controller.LastPictureAfter?.TotalMilliseconds ?? -1;
        check(controller.LastCountdownResult == "captured" && after >= 3000 && after < 3300 && MarkerPixels(picture) > 15000,
            $"3.6.6 timed Rectangle: the screen is captured when the countdown ends, before the selection screen ({after:0} ms, {MarkerPixels(picture)} marker pixels)");

        // Esc cancels: no picture, nothing on the clipboard, TRT back as it was, and quickly.
        ClearClipboard(); watch.Restart();
        CaptureController.EscapeDown = () => watch.ElapsedMilliseconds > 1000;
        Wait(() => controller.CaptureAsync(CaptureMode.FullScreen)); var stopped = watch.ElapsedMilliseconds;
        CaptureController.EscapeDown = () => false;
        check(controller.LastCountdownResult == "cancelled: Esc" && ClipboardUntouched() && stopped < 1400 && bar.IsVisible && !controller.CountingDown,
            $"3.6.6 cancel: Esc during the countdown cancels it, takes nothing and brings the bar back ({stopped} ms)");
        check(CaptureToast.LastText == "Timed Capture Cancelled", "3.6.6 cancel: a short notice says it was cancelled");
        // An Esc still held when the capture is asked for (released during the countdown) doesn't cancel it.
        ClearClipboard(); watch.Restart();
        CaptureController.EscapeDown = () => watch.ElapsedMilliseconds < 400;
        Wait(() => controller.CaptureAsync(CaptureMode.FullScreen));
        CaptureController.EscapeDown = () => false;
        check(controller.LastCountdownResult == "captured" && !ClipboardUntouched(), "3.6.6 cancel: an Esc held from before the capture doesn't cancel it");

        // Other cancels: the notification-area item, opening the bar or editor, and Windows locking (the same path).
        foreach (var (name, action) in new (string, Action)[]
        {
            ("cancelled: notification-area menu", () => controller.CancelCountdown("cancelled: notification-area menu")),
            ("cancelled: the capture bar was opened", controller.ShowBar),
            ("cancelled: the editor was opened", () => controller.OpenEditor()),
            ("cancelled: Windows locked", () => controller.CancelCountdown("cancelled: Windows locked")),
        })
        {
            ClearClipboard(); watch.Restart();
            After(800, action);
            Wait(() => controller.CaptureAsync(CaptureMode.FullScreen));
            check(controller.LastCountdownResult == name && ClipboardUntouched() && watch.ElapsedMilliseconds < 2500 && !controller.CountingDown, // Well before the 3 s end (opening the editor takes a while).
                $"3.6.6 cancel: {name.Replace("cancelled: ", "")} ends the countdown without a picture ({watch.ElapsedMilliseconds} ms)");
        }
        controller.Editor?.Hide();

        // One countdown at a time: asking again while one runs is ignored, quietly.
        ClearClipboard(); var second = Task.CompletedTask; var secondDone = false;
        After(800, () => { second = controller.CaptureAsync(CaptureMode.Rectangle); secondDone = second.IsCompleted; });
        After(1200, () => controller.CancelCountdown("cancelled: check"));
        Wait(() => controller.CaptureAsync(CaptureMode.FullScreen));
        check(secondDone && controller.LastNotice == "Timed capture cancelled: check" && ClipboardUntouched(), "3.6.6: a second capture asked for during a countdown is ignored (no second countdown)");

        // Scrolling: never delayed, and it says so.
        controller.SetSessionDelay(5);
        watch.Restart();
        using (new OverlayAnswer(overlay => overlay.DialogResult = Forms.DialogResult.Cancel))
            Wait(() => controller.CaptureAsync(CaptureMode.Scrolling));
        check(watch.ElapsedMilliseconds < 2500 && CaptureToast.LastText == CaptureController.ScrollingIgnoresDelay,
            $"3.6.6 modes: Scrolling capture starts without the delay and says so ({watch.ElapsedMilliseconds} ms)");
        CaptureToast.Dismiss();

        // Resources: 25 countdowns cancelled at once leave no handles, GDI or USER objects behind.
        controller.SetSessionDelay(3);
        Sample(out var h0, out var g0, out var u0);
        for (var i = 0; i < 25; i++) { After(60, () => controller.CancelCountdown("cancelled: cycle")); Wait(() => controller.CaptureAsync(CaptureMode.FullScreen)); }
        CaptureToast.Dismiss(); Pump();
        Sample(out var h1, out var g1, out var u1);
        check(g1 - g0 <= 4 && u1 - u0 <= 4 && h1 - h0 <= 30, $"3.6.6 resources: 25 cancelled countdowns leave nothing behind (handles {h1 - h0:+#;-#;0}, GDI {g1 - g0:+#;-#;0}, USER {u1 - u0:+#;-#;0})");
        controller.SetSessionDelay(0);

        // Closed during a countdown: the capture ends quietly, nothing is shown again.
        var closing = new CaptureController(new ManagedPolicy(), false, temp);
        closing.Start(); closing.Bar!.Left = -20000; closing.Settings.Output = CaptureOutput.Clipboard; closing.SetSessionDelay(3);
        ClearClipboard(); Exception? failure = null;
        After(700, closing.Dispose);
        try { Wait(() => closing.CaptureAsync(CaptureMode.FullScreen)); } catch (Exception ex) { failure = ex; }
        check(failure == null && closing.LastCountdownResult == "cancelled: TRT closed" && ClipboardUntouched() && !closing.CountingDown,
            "3.6.6 cancel: closing TRT during a countdown ends it without a picture or an error" + (failure == null ? "" : " (" + failure.Message + ")"));
    }

    private static void Sample(out int handles, out int gdi, out int user)
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        using var p = Process.GetCurrentProcess(); p.Refresh();
        handles = p.HandleCount; gdi = (int)GetGuiResources(p.Handle, 0); user = (int)GetGuiResources(p.Handle, 1);
    }

    // ---- Icons: `--timer-icons <folder>` draws the bar's timer button (No Delay and 10s, Light and Dark, 100/150/200 %)
    // from the running bar, for the help and the report. Rendering at a scale is what a screen at that DPI shows.
    public static int Icons(string folder)
    {
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, "temp"); Directory.CreateDirectory(temp);
        using var controller = NewController(temp);
        var bar = controller.Bar!; var button = (Button)bar.FindName("TimerButton");
        foreach (var theme in new[] { "Light", "Dark" })
        {
            MainWindow.SetThemeWithoutEditor(theme); bar.UpdateLayout(); Pump();
            foreach (var delay in new[] { 0, 10 })
            {
                controller.SetSessionDelay(delay); bar.UpdateLayout(); Pump();
                foreach (var scale in new[] { 1.0, 1.5, 2.0 })
                {
                    var (w, h) = (button.ActualWidth, button.ActualHeight);
                    var shot = new RenderTargetBitmap((int)Math.Ceiling(w * scale), (int)Math.Ceiling(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                    var back = new DrawingVisual(); using (var dc = back.RenderOpen()) dc.DrawRectangle((Brush)bar.FindResource("Background"), null, new Rect(0, 0, w, h));
                    shot.Render(back);
                    var at = new DrawingVisual(); using (var dc = at.RenderOpen()) dc.DrawRectangle(new VisualBrush(button), null, new Rect(0, 0, w, h));
                    shot.Render(at);
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(shot));
                    var name = $"timer-{theme.ToLowerInvariant()}-{(delay == 0 ? "nodelay" : delay + "s")}-{scale * 100:0}.png";
                    using (var file = File.Create(Path.Combine(folder, name))) encoder.Save(file);
                    Console.WriteLine($"{name}: {shot.PixelWidth} x {shot.PixelHeight}");
                }
            }
        }
        MainWindow.SetThemeWithoutEditor("Light"); controller.SetSessionDelay(0);
        Directory.Delete(temp, true);
        return 0;
    }

    // ---- Bench: `--timer-bench <folder> [--runs N] [--cycles N]` ----------------------------------------------------
    public static int Bench(string folder, int runs, int cycles)
    {
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, "temp"); Directory.CreateDirectory(temp);
        var timing = new StringBuilder("mode,delay_s,run,picture_after_ms,error_ms,result\n");
        var resources = new StringBuilder("phase,cycle,private_bytes,working_set,handles,gdi_objects,user_objects,threads\n");
        void Row(string phase, int cycle)
        {
            using var p = Process.GetCurrentProcess(); p.Refresh();
            resources.Append(CultureInfo.InvariantCulture, $"{phase},{cycle},{p.PrivateMemorySize64},{p.WorkingSet64},{p.HandleCount},{GetGuiResources(p.Handle, 0)},{GetGuiResources(p.Handle, 1)},{p.Threads.Count}\n");
        }
        using var controller = NewController(temp);
        if (controller.Bar is { } bar) bar.Left = -20000;
        foreach (var delay in new[] { 3, 5, 10 })
            foreach (var mode in new[] { CaptureMode.FullScreen, CaptureMode.Rectangle, CaptureMode.ActiveWindow })
                for (var run = 1; run <= runs; run++)
                {
                    controller.SetSessionDelay(delay);
                    using (new OverlayAnswer(SelectAll)) Wait(() => controller.CaptureAsync(mode), delay + 30);
                    var ms = controller.LastPictureAfter?.TotalMilliseconds ?? double.NaN;
                    timing.Append(CultureInfo.InvariantCulture, $"{mode},{delay},{run},{ms:0.0},{ms - delay * 1000:0.0},{controller.LastCountdownResult}\n");
                    Console.WriteLine($"timing {mode} {delay}s run {run}: {ms:0.0} ms");
                }
        File.WriteAllText(Path.Combine(folder, "timer-timing.csv"), timing.ToString());
        Row("start", 0);
        controller.SetSessionDelay(3);
        for (var i = 1; i <= cycles; i++) { using (new OverlayAnswer(SelectAll)) Wait(() => controller.CaptureAsync(CaptureMode.FullScreen)); Row("timed", i); }
        for (var i = 1; i <= cycles * 4; i++) { After(100, () => controller.CancelCountdown("cancelled: bench")); Wait(() => controller.CaptureAsync(CaptureMode.FullScreen)); Row("cancelled", i); }
        controller.SetSessionDelay(0);
        for (var i = 1; i <= cycles * 4; i++) { Wait(() => controller.CaptureAsync(CaptureMode.FullScreen)); Row("immediate", i); }
        CaptureToast.Dismiss();
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); Row("settled-forced-gc", 0);
        File.WriteAllText(Path.Combine(folder, "timer-resources.csv"), resources.ToString());
        Directory.Delete(temp, true);
        Console.WriteLine("Timer bench written to " + folder);
        return 0;
    }
}
