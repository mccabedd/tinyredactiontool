using System.Diagnostics;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace TinyRedaction.Desktop;

// 3.6.6: timed capture. The capture bar's Capture Delay (Timer) button sets a delay for this session (No Delay, 3, 5 or
// 10 seconds); Settings › Capture Bar holds the Default Capture Delay that each session starts from.
//
// The rule that matters (spec §4): when the countdown ends TRT takes the picture first, straight away, and only then
// shows anything (the selection screen, the editor). Between the end of the countdown and the picture TRT does not
// move the pointer, send input, show or activate a window of its own, or change the window in front, so menus,
// tooltips, flyouts and previews opened during the countdown are still on screen when the picture is taken.
//
// The countdown runs on the UI thread without blocking it (an awaited 50 ms tick against a Stopwatch started when the
// capture was asked for). Esc is read with GetAsyncKeyState, as the scrolling capture does: no keyboard hook, and the
// key still reaches the program in front. It is also cancelled by "Cancel Timed Capture" in the notification-area menu,
// by opening one of TRT's windows (bar, editor, ruler), by quitting, and by Windows locking, going to sleep or the
// screens changing. Only one countdown runs at a time.
internal sealed partial class CaptureController
{
    // Modes the timer applies to. Both scrolling captures are left out: they need a click on the part to scroll and
    // then drive the window (scroll it, move the pointer away), so a delay would only add a wait before that click.
    internal static readonly CaptureMode[] TimedModes = [CaptureMode.ActiveWindow, CaptureMode.Object, CaptureMode.Rectangle, CaptureMode.Freehand, CaptureMode.FullScreen];
    internal const string TimerButtonId = "Timer";
    internal const string ScrollingIgnoresDelay = "Scrolling capture doesn't use the Capture Delay. It starts now.";

    // The delay this session: from the default when TRT starts, changed on the bar (not saved).
    internal int SessionDelaySeconds { get; private set; }
    // A timer taken off the bar (or the bar switched off) means no delay: nothing would show that one is set.
    internal static bool TimerShown(AppSettings settings) => settings.ShowCaptureBar && settings.BarButtons.Contains(TimerButtonId);
    internal int EffectiveDelaySeconds => TimerShown(Settings) ? SessionDelaySeconds : 0;
    internal void SetSessionDelay(int seconds)
    {
        if (!AppSettings.Delays.Contains(seconds)) return;
        SessionDelaySeconds = seconds;
        bar?.ShowDelay(seconds);
    }
    // Settings OK: a changed default replaces this session's delay; so does putting the timer back on the bar, so it
    // comes back showing the default rather than a delay chosen before it was hidden.
    private void ApplyDelaySettings(AppSettings old, AppSettings now)
    {
        if (now.CaptureDelaySeconds != old.CaptureDelaySeconds || (TimerShown(now) && !TimerShown(old))) SessionDelaySeconds = now.CaptureDelaySeconds;
    }

    private CancellationTokenSource? countdown;
    private string? countdownEnd;
    private bool quitAfterCountdown;
    private Forms.ToolStripMenuItem? cancelTimerItem;
    internal bool CountingDown => countdown != null;
    // What became of the last timed capture ("captured", "cancelled: Esc", …) and when its picture was taken, measured
    // from the moment the capture was asked for. Checks and the timing bench read them.
    internal string? LastCountdownResult { get; private set; }
    internal TimeSpan? LastPictureAfter { get; private set; }
    internal static Func<bool> EscapeDown { get; set; } = ScrollingCapture.EscapePressed; // Checks press Esc here.
    internal Action? TimedPictureTaking { get; set; } // Checks: the moment the timed picture is taken (what is in front, where the pointer is).
    internal static TimeSpan CountdownTick { get; set; } = TimeSpan.FromMilliseconds(50);

    // Ends a countdown in progress (no-op without one). reason is kept in LastCountdownResult.
    internal void CancelCountdown(string reason)
    {
        if (countdown is not { } running || running.IsCancellationRequested) return;
        countdownEnd = reason;
        running.Cancel();
    }

    // Waits until `seconds` after `initiated`. True: time to take the picture. False: cancelled.
    private async Task<bool> CountDownAsync(int seconds, Stopwatch initiated)
    {
        using var cancel = new CancellationTokenSource();
        countdown = cancel; countdownEnd = null;
        SessionSwitchEventHandler sessionSwitch = (_, e) => { if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect) CancelCountdown("cancelled: Windows locked"); };
        PowerModeChangedEventHandler power = (_, e) => { if (e.Mode == PowerModes.Suspend) CancelCountdown("cancelled: Windows went to sleep"); };
        EventHandler screens = (_, _) => CancelCountdown("cancelled: the screens changed");
        SystemEvents.SessionSwitch += sessionSwitch; SystemEvents.PowerModeChanged += power; SystemEvents.DisplaySettingsChanged += screens;
        var trayText = tray?.Text;
        if (cancelTimerItem != null) cancelTimerItem.Visible = true;
        try
        {
            var total = TimeSpan.FromSeconds(seconds);
            CaptureToast.Show($"Capturing in {seconds} seconds. Esc cancels.", 1.2);
            var escArmed = !EscapeDown(); // An Esc still held from before the capture was asked for doesn't count.
            var shown = -1;
            while (true)
            {
                if (cancel.IsCancellationRequested) return false;
                var left = total - initiated.Elapsed;
                if (left <= TimeSpan.Zero) break;
                if (EscapeDown()) { if (escArmed) { CancelCountdown("cancelled: Esc"); return false; } }
                else escArmed = true;
                var whole = (int)Math.Ceiling(left.TotalSeconds);
                if (whole != shown && tray != null) { shown = whole; tray.Text = $"TinyRedactionTool: capturing in {whole} s (Esc cancels)"; }
                await Task.Delay(left < CountdownTick ? left : CountdownTick);
            }
            CaptureToast.Dismiss(); // Kept out of pictures anyway; gone before the picture is taken.
            return !cancel.IsCancellationRequested;
        }
        finally
        {
            SystemEvents.SessionSwitch -= sessionSwitch; SystemEvents.PowerModeChanged -= power; SystemEvents.DisplaySettingsChanged -= screens;
            if (tray != null && trayText != null) tray.Text = trayText;
            if (cancelTimerItem != null) cancelTimerItem.Visible = false;
            LastCountdownResult = cancel.IsCancellationRequested ? countdownEnd ?? "cancelled" : "captured";
            countdown = null;
        }
    }
    // After a cancelled countdown: a short notice, unless Windows is locked or asleep (nobody would see it).
    private void ReportCountdownCancelled()
    {
        var result = LastCountdownResult ?? "cancelled";
        LastNotice = "Timed capture " + result;
        if (result.Contains("locked") || result.Contains("sleep") || quitting || disposed) return;
        CaptureToast.Show(result.Contains("screens") ? "Timed Capture Cancelled (the screens changed)" : "Timed Capture Cancelled", 1);
    }
    private void AddCancelTimerItem(Forms.ContextMenuStrip menu)
    {
        cancelTimerItem = new Forms.ToolStripMenuItem("Cancel Timed Capture", null, (_, _) => CancelCountdown("cancelled: notification-area menu")) { Visible = false };
        menu.Items.Insert(0, cancelTimerItem);
    }
}
