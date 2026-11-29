using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Drawing = System.Drawing;

namespace TinyRedaction.Desktop.Scrolling;

// 3.5.3 (specs/02): the ways of scrolling a real window, best first. Each one is kept only if a first step is seen to
// move the content (ScrollSession.ProbeAsync).
internal static class ScrollDrivers
{
    // at: the point the user picked, in screen pixels.
    public static IEnumerable<Func<IScrollDriver?>> For(Drawing.Point at)
    {
        yield return () => UiaDriver.TryAttach(at);
        yield return () => ScrollBarDriver.TryAttach(at);
        yield return () => new WheelDriver(at);
        yield return () => KeyboardDriver.TryAttach(at);
    }

    internal static async Task<T?> OffThread<T>(Func<T> work, int milliseconds = 3000)
    {
        var task = Task.Run(work);
        return await Task.WhenAny(task, Task.Delay(milliseconds)).ConfigureAwait(false) == task ? await task.ConfigureAwait(false) : default;
    }
    // For the synchronous attach calls: waits on the worker without needing the caller's thread to come back to (3.5.3
    // candidate fix: awaiting OffThread and blocking on it from the UI thread deadlocked the editor; the owner's report).
    internal static T? OffThreadBlocking<T>(Func<T> work, int milliseconds = 3000)
    {
        var task = Task.Run(work);
        return task.Wait(milliseconds) ? task.Result : default;
    }

    [DllImport("user32.dll")] internal static extern IntPtr WindowFromPoint(Drawing.Point point);
    [DllImport("user32.dll")] internal static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] internal static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);
    [StructLayout(LayoutKind.Sequential)] internal struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct GUITHREADINFO { public int cbSize, flags; public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret; public RECT rcCaret; }
}

// The window under the point the user picked: gone, hidden or moved/resized ends the capture (TargetLost).
internal sealed class WindowTarget3 : IScrollTarget
{
    private readonly IntPtr root; private readonly Drawing.Rectangle bounds;
    private WindowTarget3(IntPtr root, Drawing.Rectangle bounds) { this.root = root; this.bounds = bounds; }
    public static IScrollTarget At(Drawing.Point at)
    {
        using var dpi = new ScreenCapture.DpiScope();
        var root = ScrollDrivers.GetAncestor(ScrollDrivers.WindowFromPoint(at), 2);
        return root != IntPtr.Zero && ScreenCapture.WindowBounds(root) is { } b ? new WindowTarget3(root, b) : new AlwaysThere();
    }
    public string? Lost()
    {
        if (!ScrollDrivers.IsWindow(root)) return "The window was closed.";
        if (ScrollDrivers.IsIconic(root)) return "The window was minimised.";
        using var dpi = new ScreenCapture.DpiScope();
        return ScreenCapture.WindowBounds(root) is { } now && now != bounds ? "The window was moved or resized." : null;
    }
}

// UI Automation's scroll pattern: exact positions (percent) and a reliable end.
internal sealed class UiaDriver : IScrollDriver
{
    private readonly ScrollPattern pattern;
    private UiaDriver(ScrollPattern pattern, double view) { this.pattern = pattern; InitialAmount = Math.Clamp(view * ScrollSession.PaneShare, 0.05, 50); MaxAmount = Math.Clamp(view * 0.9, 0.1, 90); }
    public string Name => "UI Automation";
    public double InitialAmount { get; }
    public double MinAmount => 0.01;
    public double MaxAmount { get; }
    public double Quantum => 0;
    private double? Percent { get { try { var p = pattern.Current.VerticalScrollPercent; return p < 0 ? null : p; } catch { return null; } } }
    public double? Position => Percent;
    public bool? AtEnd => Percent is { } p ? p >= 99.95 : null;
    public static IScrollDriver? TryAttach(Drawing.Point at)
    {
        var found = ScrollDrivers.OffThreadBlocking(() =>
        {
            try
            {
                using (new ScreenCapture.DpiScope())
                {
                    var element = AutomationElement.FromPoint(new(at.X, at.Y));
                    var root = ScrollDrivers.GetAncestor(ScrollDrivers.WindowFromPoint(at), 2);
                    for (var depth = 0; element != null && depth < 30; depth++)
                    {
                        if (element.TryGetCurrentPattern(ScrollPattern.Pattern, out var o) && o is ScrollPattern sp && sp.Current.VerticallyScrollable)
                            return (sp, sp.Current.VerticalViewSize);
                        var handle = (IntPtr)element.Current.NativeWindowHandle;
                        if (handle != IntPtr.Zero && handle == root) break;
                        element = TreeWalker.ControlViewWalker.GetParent(element);
                    }
                }
            }
            catch (Exception) { }
            return ((ScrollPattern?)null, 0.0);
        });
        return found.Item1 is { } pattern ? new UiaDriver(pattern, found.Item2) : null;
    }
    private async Task<bool> MoveTo(double percent)
    {
        var ok = await ScrollDrivers.OffThread(() => { try { pattern.SetScrollPercent(ScrollPattern.NoScroll, Math.Clamp(percent, 0, 100)); return true; } catch { return false; } });
        return ok;
    }
    public async Task<bool> StepAsync(double amount) => Percent is { } p && await MoveTo(p + amount);
    public async Task<bool> BackAsync(double amount) => Percent is { } p && await MoveTo(p - amount);
    public void Dispose() { }
}

// The window's own scroll bar (WM_VSCROLL line steps), for classic windows.
internal sealed class ScrollBarDriver : IScrollDriver
{
    private readonly IntPtr window;
    private ScrollBarDriver(IntPtr window) { this.window = window; }
    public string Name => "the scroll bar";
    public double InitialAmount => 3;
    public double MinAmount => 1;
    public double MaxAmount => 60;
    public double Quantum => 1;
    private SCROLLINFO? Info { get { var i = new SCROLLINFO { cbSize = (uint)Marshal.SizeOf<SCROLLINFO>(), fMask = 0x17 }; return GetScrollInfo(window, 1, ref i) ? i : null; } }
    public double? Position => Info is { } i ? i.nPos : null;
    public bool? AtEnd => Info is { } i && i.nPage > 0 ? i.nPos + (int)i.nPage - 1 >= i.nMax : null;
    public static IScrollDriver? TryAttach(Drawing.Point at)
    {
        using var dpi = new ScreenCapture.DpiScope();
        for (var w = ScrollDrivers.WindowFromPoint(at); w != IntPtr.Zero; w = ScrollDrivers.GetParent(w))
        {
            if ((GetWindowLongPtr(w, -16).ToInt64() & 0x00200000) != 0) // WS_VSCROLL
            {
                var d = new ScrollBarDriver(w);
                if (d.Info is { } i && i.nMax > i.nMin && i.nPage > 0 && i.nPage <= i.nMax - i.nMin) return d;
            }
        }
        return null;
    }
    private Task<bool> Lines(double count, int code) => Task.Run(() =>
    {
        for (var n = 0; n < (int)Math.Round(count); n++)
            if (SendMessageTimeout(window, 0x115, (IntPtr)code, IntPtr.Zero, 0x2, 1000, out _) == IntPtr.Zero) return false;
        SendMessageTimeout(window, 0x115, (IntPtr)8, IntPtr.Zero, 0x2, 1000, out _); // SB_ENDSCROLL
        return true;
    });
    public Task<bool> StepAsync(double amount) => Lines(amount, 1);
    public Task<bool> BackAsync(double amount) => Lines(amount, 0);
    public void Dispose() { }
    [StructLayout(LayoutKind.Sequential)] private struct SCROLLINFO { public uint cbSize, fMask; public int nMin, nMax; public uint nPage; public int nPos, nTrackPos; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetScrollInfo(IntPtr window, int bar, ref SCROLLINFO info);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
}

// The pointer, moved just outside the window for an automatic capture and put back where it was afterwards.
internal sealed class PointerParking : IDisposable
{
    private readonly Drawing.Point cursor;
    private PointerParking(Drawing.Point cursor, Drawing.Point spot) { this.cursor = cursor; Move(spot); }
    public static PointerParking? Away(Drawing.Point at) => ScrollingCapture.ParkingSpot(at) is { } spot ? new(ScreenCapture.CursorPosition, spot) : null;
    private static void Move(Drawing.Point p) { using (new ScreenCapture.DpiScope()) ScrollingCapture.SetCursorPos(p.X, p.Y); }
    public void Dispose() => Move(cursor);
}

// The mouse wheel at the point picked (the 3.2 way). The pointer waits outside the window between turns, so links do
// not light up, and is put back where it was at the end. No position and no end: the end is inferred.
internal sealed class WheelDriver : IScrollDriver
{
    private readonly Drawing.Point at, cursor; private readonly Drawing.Point? park;
    public WheelDriver(Drawing.Point at) { this.at = at; cursor = ScreenCapture.CursorPosition; park = ScrollingCapture.ParkingSpot(at); Move(park ?? at); }
    public string Name => "the mouse wheel";
    public double InitialAmount => 120;
    public double MinAmount => 30;
    public double MaxAmount => 600;
    public double Quantum => 30;
    public double? Position => null;
    public bool? AtEnd => null;
    private static void Move(Drawing.Point p) { using (new ScreenCapture.DpiScope()) ScrollingCapture.SetCursorPos(p.X, p.Y); }
    private async Task<bool> Turn(int delta)
    {
        await ScrollingCapture.KeysReleasedAsync(() => false);
        // The window must see the pointer arrive before the wheel turns: WPF (and others) send the wheel to what was last
        // under the pointer, so a turn straight after the jump from the parking spot went nowhere (found on a live run).
        Move(at); if (park != null) { await Task.Delay(30); Move(new(at.X + 1, at.Y)); await Task.Delay(15); Move(at); }
        // One message per notch, as a real wheel sends: some windows (WPF) scroll a fixed distance per message
        // whatever its size, so a large turn has to be several notches.
        for (var left = delta; left != 0;) { var notch = Math.Clamp(left, -120, 120); ScrollingCapture.Wheel(notch); left -= notch; if (left != 0) await Task.Delay(8); }
        if (park is { } spot) { await Task.Delay(40); Move(spot); }
        return true;
    }
    public Task<bool> StepAsync(double amount) => Turn(-(int)amount);
    public Task<bool> BackAsync(double amount) => Turn((int)amount);
    public void Dispose() => Move(cursor);
}

// The Down arrow, only when the window is in front and the focus is not in a text box (where it would move the caret).
internal sealed class KeyboardDriver : IScrollDriver
{
    public string Name => "the keyboard";
    public double InitialAmount => 3;
    public double MinAmount => 1;
    public double MaxAmount => 30;
    public double Quantum => 1;
    public double? Position => null;
    public bool? AtEnd => null;
    public static IScrollDriver? TryAttach(Drawing.Point at)
    {
        using var dpi = new ScreenCapture.DpiScope();
        var root = ScrollDrivers.GetAncestor(ScrollDrivers.WindowFromPoint(at), 2);
        var front = ScrollDrivers.GetForegroundWindow();
        if (root == IntPtr.Zero || ScrollDrivers.GetAncestor(front, 2) != root) return null;
        var info = new ScrollDrivers.GUITHREADINFO { cbSize = Marshal.SizeOf<ScrollDrivers.GUITHREADINFO>() };
        if (!ScrollDrivers.GetGUIThreadInfo(ScrollDrivers.GetWindowThreadProcessId(front, out _), ref info)) return null;
        if (info.hwndCaret != IntPtr.Zero) return null; // A caret: typing goes somewhere.
        var name = new StringBuilder(64); ScrollDrivers.GetClassName(info.hwndFocus, name, name.Capacity);
        return name.ToString().Contains("Edit", StringComparison.OrdinalIgnoreCase) ? null : new KeyboardDriver();
    }
    private static async Task<bool> Press(ushort key, double count)
    {
        await ScrollingCapture.KeysReleasedAsync(() => false);
        for (var n = 0; n < (int)Math.Round(count); n++) { Key(key, false); Key(key, true); await Task.Delay(15); }
        return true;
    }
    public Task<bool> StepAsync(double amount) => Press(0x28, amount);
    public Task<bool> BackAsync(double amount) => Press(0x26, amount);
    public void Dispose() { }
    private static void Key(ushort key, bool up)
    {
        var input = new INPUT { type = 1, ki = new KEYBDINPUT { wVk = key, dwFlags = up ? 2u : 0u } };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }
    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit, Size = 40)] private struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KEYBDINPUT ki; }
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
}
