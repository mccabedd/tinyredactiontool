namespace TinyRedaction.Core;

// 3.5.2 (specs/01 §02): one rectangle selection gesture, shared by rectangular screen capture and, later, by
// OCR and Grab & Translate (with an adapter for the editor). Two ways to choose a rectangle:
//  - drag: press, move further than the system drag distance, release;
//  - click-click: click (press and release without moving that far) to fix the first corner, move, click again.
// It commits once; every later event is ignored, so a repeated mouse-up or a double click cannot commit again.
// A second click on the first corner (an accidental double click) is ignored. Cancel, used for Esc and focus loss,
// ends every state. Points are whole pixels in one coordinate space (the overlay's client pixels); the rectangle
// covers both corner pixels, whatever the direction, and must be at least MinimumSize pixels each way.
public enum SelectionPhase { Idle, Pressed, Dragging, FirstCorner, SecondPress, Committed, Cancelled }
public readonly record struct SelectionRect(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;
}
public sealed class RectangleSelection(int dragWidth, int dragHeight, int minimumSize = 2)
{
    private int anchorX, anchorY, pressX, pressY;
    public SelectionPhase Phase { get; private set; }
    // The rectangle to show now: while dragging, after the first corner, and once committed.
    public SelectionRect? Rectangle { get; private set; }
    public SelectionRect? Result => Phase == SelectionPhase.Committed ? Rectangle : null;
    public bool IsFinished => Phase is SelectionPhase.Committed or SelectionPhase.Cancelled;
    // True while a rectangle is being sized (the crosshair gives way to the rectangle and its size).
    public bool IsSizing => Phase is SelectionPhase.Dragging or SelectionPhase.FirstCorner or SelectionPhase.SecondPress;
    public int MinimumSize { get; } = Math.Max(1, minimumSize);

    public static SelectionRect Normalize(int x1, int y1, int x2, int y2) =>
        new(Math.Min(x1, x2), Math.Min(y1, y2), Math.Abs(x2 - x1) + 1, Math.Abs(y2 - y1) + 1);
    // Windows' drag rectangle is centred on the press point: moving more than half its width or height starts a drag.
    private bool Beyond(int x, int y, int fromX, int fromY) => Math.Abs(x - fromX) > dragWidth / 2 || Math.Abs(y - fromY) > dragHeight / 2;
    private bool Valid(SelectionRect r) => r.Width >= MinimumSize && r.Height >= MinimumSize;

    public void Down(int x, int y)
    {
        switch (Phase)
        {
            case SelectionPhase.Idle: anchorX = pressX = x; anchorY = pressY = y; Phase = SelectionPhase.Pressed; Rectangle = null; break;
            case SelectionPhase.FirstCorner: pressX = x; pressY = y; Phase = SelectionPhase.SecondPress; Rectangle = Normalize(anchorX, anchorY, x, y); break;
        }
    }
    public void Move(int x, int y)
    {
        switch (Phase)
        {
            case SelectionPhase.Pressed when Beyond(x, y, pressX, pressY): Phase = SelectionPhase.Dragging; Rectangle = Normalize(anchorX, anchorY, x, y); break;
            case SelectionPhase.Dragging or SelectionPhase.FirstCorner or SelectionPhase.SecondPress: Rectangle = Normalize(anchorX, anchorY, x, y); break;
        }
    }
    // Returns true only on the release that commits the selection.
    public bool Up(int x, int y)
    {
        switch (Phase)
        {
            case SelectionPhase.Pressed: // A click: the first corner is fixed.
                Phase = SelectionPhase.FirstCorner; Rectangle = Normalize(anchorX, anchorY, x, y); return false;
            case SelectionPhase.Dragging:
                return Commit(Normalize(anchorX, anchorY, x, y), SelectionPhase.Idle);
            case SelectionPhase.SecondPress:
                // Clicking the first corner again (a double click) is not a second corner.
                if (!Beyond(x, y, anchorX, anchorY)) { Phase = SelectionPhase.FirstCorner; return false; }
                return Commit(Normalize(anchorX, anchorY, x, y), SelectionPhase.FirstCorner);
            default: return false; // Idle, FirstCorner (a release without a press), Committed and Cancelled.
        }
    }
    private bool Commit(SelectionRect r, SelectionPhase tooSmall)
    {
        if (!Valid(r)) { Phase = tooSmall; Rectangle = tooSmall == SelectionPhase.Idle ? null : Rectangle; return false; }
        Rectangle = r; Phase = SelectionPhase.Committed; return true;
    }
    // The pointer capture was taken away mid-press (another window, a system dialog): drop that press, never commit.
    public void CaptureLost()
    {
        if (Phase is SelectionPhase.Pressed or SelectionPhase.Dragging) { Phase = SelectionPhase.Idle; Rectangle = null; }
        else if (Phase == SelectionPhase.SecondPress) Phase = SelectionPhase.FirstCorner;
    }
    public void Cancel() { if (Phase != SelectionPhase.Committed) { Phase = SelectionPhase.Cancelled; Rectangle = null; } }
}
