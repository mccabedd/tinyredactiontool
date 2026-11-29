using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;
using TinyRedaction.Desktop;
using Drawing = System.Drawing;

// 3.5.2 (specs/01, approved by David): Crop starts with the whole picture, one drag or click-click rectangle gesture
// for screen capture, and combined fill and stroke shapes. `--release-352-only` runs these (with the crop window checks).
// The gesture is checked through its state machine; the overlay itself still needs a person at the screen (C03–C05).
internal static class Release352Checks
{
    public static void Run(MediaTools tools, string output, Action<bool, string> check)
    {
        Selection(check);
        StrokeModel(output, check);
        StrokeRendering(output, check);
        NoFill(output, check);
        // Blocks this (UI) thread so the window checks after it stay on it. In the full suite earlier window checks have
        // installed WPF's synchronisation context, and the export's continuations would wait for this blocked thread
        // (a deadlock), so the context is cleared for the wait and put back afterwards.
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try { StrokeExport(tools, output, check).GetAwaiter().GetResult(); }
        finally { SynchronizationContext.SetSynchronizationContext(context); }
        Release352StyleChecks.Run(output, check);
    }
    private static void Selection(Action<bool, string> check)
    {
        const int drag = 4; // As SM_CXDRAG/SM_CYDRAG at 100%.
        RectangleSelection New() => new(drag, drag);
        // C03: drag in all four directions gives the same rectangle, including both corner pixels.
        var expected = new SelectionRect(10, 20, 31, 21);
        foreach (var (from, to) in new[] { ((10, 20), (40, 40)), ((40, 40), (10, 20)), ((40, 20), (10, 40)), ((10, 40), (40, 20)) })
        {
            var s = New(); s.Down(from.Item1, from.Item2); s.Move(from.Item1 + 1, from.Item2); s.Move(to.Item1, to.Item2);
            var committed = s.Up(to.Item1, to.Item2);
            check(committed && s.Result == expected, $"3.5.2: drag from {from} to {to} selects the same rectangle (C03)");
            check(!s.Up(to.Item1, to.Item2) && s.Result == expected, $"3.5.2: a repeated mouse-up after the drag from {from} does not commit again (C03)");
        }
        // C03: click-click in all four directions.
        foreach (var (from, to) in new[] { ((10, 20), (40, 40)), ((40, 40), (10, 20)), ((40, 20), (10, 40)), ((10, 40), (40, 20)) })
        {
            var s = New(); s.Down(from.Item1, from.Item2);
            check(!s.Up(from.Item1 + 1, from.Item2) && s.Phase == SelectionPhase.FirstCorner, $"3.5.2: a click at {from} fixes the first corner (C03)");
            s.Move(25, 30); check(s.Rectangle is { IsEmpty: false } && s.IsSizing, "3.5.2: the rectangle follows the pointer after the first corner (C03)");
            s.Move(to.Item1, to.Item2); s.Down(to.Item1, to.Item2);
            check(s.Up(to.Item1, to.Item2) && s.Result == expected, $"3.5.2: click-click from {from} to {to} selects the rectangle once (C03)");
            s.Down(1, 1); check(!s.Up(90, 90) && s.Result == expected, "3.5.2: clicks after the selection is made change nothing (C03)");
        }
        // C04: a double click on the first corner, a press too small to drag, and a tiny drag do not capture.
        var d = New(); d.Down(10, 10); d.Up(10, 10); d.Down(11, 10);
        check(!d.Up(11, 10) && d.Phase == SelectionPhase.FirstCorner && d.Result == null, "3.5.2: a double click is not a second corner (C04)");
        var tiny = New(); tiny.Down(10, 10); tiny.Move(12, 8);
        check(tiny.Phase == SelectionPhase.Pressed, "3.5.2: moving less than the system drag distance is still a click (C04)");
        var thin = new RectangleSelection(0, 0); thin.Down(10, 10); thin.Move(20, 10);
        check(!thin.Up(20, 10) && thin.Phase == SelectionPhase.Idle && thin.Result == null, "3.5.2: a zero-height drag captures nothing and starts again (C04)");
        // C04: Escape and focus loss cancel every state; a lost pointer capture drops the press.
        foreach (var setup in new Action<RectangleSelection>[] { _ => { }, s => s.Down(5, 5), s => { s.Down(5, 5); s.Move(30, 30); }, s => { s.Down(5, 5); s.Up(5, 5); }, s => { s.Down(5, 5); s.Up(5, 5); s.Down(40, 40); } })
        {
            var s = New(); setup(s); s.Cancel();
            check(s.Phase == SelectionPhase.Cancelled && s.Rectangle == null && !s.Up(60, 60) && s.Result == null, "3.5.2: Esc or focus loss cancels at any stage (C04)");
        }
        var lost = New(); lost.Down(5, 5); lost.Move(40, 40); lost.CaptureLost();
        check(lost.Phase == SelectionPhase.Idle && !lost.Up(40, 40) && lost.Result == null, "3.5.2: losing the pointer mid-drag captures nothing (C04)");
        var done = New(); done.Down(5, 5); done.Move(30, 30); done.Up(30, 30); done.Cancel();
        check(done.Result == new SelectionRect(5, 5, 26, 26), "3.5.2: a committed selection is not undone by a late cancel");
        // C05: client pixels map to screen pixels with a virtual screen that starts left of and above the main monitor.
        var screen = new Drawing.Rectangle(-2560, -400, 6400, 1840);
        check(CaptureOverlay.ToScreen(new(100, 50, 300, 200), screen) == new Drawing.Rectangle(-2460, -350, 300, 200), "3.5.2: a selection on a monitor at a negative origin maps to the right screen pixels (C05)");
    }

    private const int W = 200, H = 120;
    private static MediaReference Still(string output) => new(Path.Combine(output, "stroke.png"), 1, new string('0', 64), W, H, 0, false);
    private static Region Shape(RegionShape shape, RedactionEffect effect, MediaRect bounds, long order, AnnotationDash dash = AnnotationDash.Solid, double width = 4, double rotation = 0)
    {
        var r = new Region { Shape = shape, Effect = effect, Color = "#000000", ShowDecorations = false, Order = order, Rotation = rotation, StrokeColor = "#FF0000", StrokeWidth = width, StrokeDash = dash };
        if (shape == RegionShape.Polygon) r.Polygon = [new(0, 0), new(1, 0.2), new(0.6, 1)];
        r.PutManual(0, bounds); return r;
    }
    private static BitmapSource Picture()
    {
        // A pattern, so blur and pixelate change what they cover.
        var pixels = new byte[W * H * 4];
        for (var y = 0; y < H; y++) for (var x = 0; x < W; x++) { var i = (y * W + x) * 4; pixels[i] = (byte)(x * 5); pixels[i + 1] = (byte)(y * 7); pixels[i + 2] = (byte)((x ^ y) * 3); pixels[i + 3] = 255; }
        var image = BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgra32, null, pixels, W * 4); image.Freeze(); return image;
    }
    private static byte[] Pixels(BitmapSource image)
    {
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4]; converted.CopyPixels(pixels, converted.PixelWidth * 4, 0); return pixels;
    }
    private static bool Is(byte[] p, int i, byte b, byte g, byte r) => p[i] == b && p[i + 1] == g && p[i + 2] == r && p[i + 3] == 255;

    // S01/S04: the stroke fields, their validation, save and load, undo, and the unchanged layout of projects without one.
    private static void StrokeModel(string output, Action<bool, string> check)
    {
        var plain = new RedactionProject { Media = Still(output) };
        var box = new Region { Shape = RegionShape.Rectangle }; box.PutManual(0, new(10, 10, 40, 30)); plain.Regions.Add(box);
        var json = ProjectStore.Serialize(plain);
        check(!json.Contains("Stroke", StringComparison.Ordinal), "3.5.2: a redaction without a stroke is saved exactly as before (S04)");
        var legacy = ProjectStore.Deserialize(json).Regions[0];
        check(!legacy.HasStroke && legacy.StrokeColor == null && legacy.StrokeWidth == 0 && legacy.StrokeDash == AnnotationDash.Solid, "3.5.2: an older project loads with no stroke (S04)");
        var stroked = ProjectStore.Deserialize(json); var r = stroked.Regions[0];
        r.StrokeColor = "#12AB34"; r.StrokeWidth = 6; r.StrokeDash = AnnotationDash.DashDotDot;
        var saved = ProjectStore.Serialize(stroked); var back = ProjectStore.Deserialize(saved).Regions[0];
        check(saved.Contains("\"StrokeColor\"", StringComparison.Ordinal) && back.StrokeColor == "#12AB34" && back.StrokeWidth == 6 && back.StrokeDash == AnnotationDash.DashDotDot && back.Id == r.Id,
            "3.5.2: the stroke is saved and loaded with its redaction (S01)");
        var history = new EditHistory(); history.Checkpoint(stroked); stroked.Regions.Clear();
        var undone = history.Undo(stroked);
        check(undone.Regions.Count == 1 && undone.Regions[0].HasStroke && undone.Regions[0].StrokeDash == AnnotationDash.DashDotDot, "3.5.2: deleting a stroked redaction and undoing restores fill and stroke together (S03)");
        void Rejects(Action<Region> change, string name)
        {
            var candidate = ProjectStore.Deserialize(saved); change(candidate.Regions[0]);
            try { ProjectStore.Validate(candidate); check(false, "3.5.2: validation rejects " + name + " (S01)"); }
            catch (InvalidDataException) { check(true, "3.5.2: validation rejects " + name + " (S01)"); }
        }
        Rejects(c => c.StrokeWidth = 0, "a stroke colour without a width");
        Rejects(c => c.StrokeWidth = 21, "a stroke wider than 20");
        Rejects(c => c.StrokeWidth = double.NaN, "a stroke width that is not a number");
        Rejects(c => c.StrokeColor = "#12AB34CC", "a stroke colour with transparency");
        Rejects(c => c.StrokeColor = "red", "a malformed stroke colour");
        Rejects(c => c.StrokeDash = (AnnotationDash)99, "an unknown dash style");
        Rejects(c => c.StrokeColor = null, "a stroke width without a colour");
        Rejects(c => { c.StrokeColor = null; c.StrokeWidth = 0; }, "a dash style without a stroke");
    }

    // S01 (D1, D2): Fill None makes an outline annotation, never a redaction; tracked or keyframed video shapes refuse it.
    private static void NoFill(string output, Action<bool, string> check)
    {
        var media = Still(output); var bounds = new MediaRect(60, 30, 70, 50);
        Annotation? Convert(Region r) => NoFillShape.ToAnnotation(r, bounds, W, H);
        var box = Convert(Shape(RegionShape.Rectangle, RedactionEffect.Opaque, bounds, 7, AnnotationDash.DashDot, 5.4, 30));
        check(box is { Kind: AnnotationKind.Rectangle, Rotation: 30, Color: "#FF0000", Width: 5, Dash: AnnotationDash.DashDot, Order: 7, Closed: false } && box.Box == bounds,
            "3.5.2: a rectangle with Fill None becomes a turned rectangle outline in the stroke's colour, width and dash (S01)");
        var oval = Convert(Shape(RegionShape.Oval, RedactionEffect.Opaque, bounds, 2));
        check(oval is { Kind: AnnotationKind.Oval } && oval.Box == bounds, "3.5.2: an oval with Fill None becomes an oval outline (S01)");
        var turned = Convert(Shape(RegionShape.Polygon, RedactionEffect.Opaque, bounds, 3, rotation: 90))!;
        var centre = ShapeTurn.Centre(bounds); var expected = ShapeTurn.Rotate(new(60, 30), centre, 90);
        check(turned is { Kind: AnnotationKind.Polyline, Closed: true, Ends: AnnotationEnds.None, Rotation: 0 } && turned.Points.Count == 3 &&
              Math.Abs(turned.Points[0].X - expected.X) < 1e-9 && Math.Abs(turned.Points[0].Y - expected.Y) < 1e-9,
            "3.5.2: a polygon with Fill None becomes a closed polyline through its turned corners (S01, D2)");
        var project = new RedactionProject { Media = media }; project.Annotations.AddRange([box!, oval!, turned]);
        var saved = ProjectStore.Serialize(project); var back = ProjectStore.Deserialize(saved);
        try { ProjectStore.Validate(back); check(back.Regions.Count == 0 && back.Annotations.Count(a => a.Closed) == 1, "3.5.2: no-fill outlines are saved as annotations (never redactions) and pass validation (S01)"); }
        catch (InvalidDataException ex) { check(false, "3.5.2: no-fill outlines pass validation (S01): " + ex.Message); }
        var open = new RedactionProject { Media = media }; open.Annotations.Add(new Annotation { Kind = AnnotationKind.Polyline, Points = [new(1, 1), new(5, 5)] });
        check(!ProjectStore.Serialize(open).Contains("Closed", StringComparison.Ordinal) && saved.Contains("\"Closed\"", StringComparison.Ordinal), "3.5.2: Closed is saved only for closed outlines, so older projects are unchanged (S01, D2)");
        void Rejects(Action<Annotation> change, string name)
        {
            var candidate = ProjectStore.Deserialize(saved); change(candidate.Annotations.First(a => a.Closed));
            try { ProjectStore.Validate(candidate); check(false, "3.5.2: validation rejects " + name + " (S01)"); }
            catch (InvalidDataException) { check(true, "3.5.2: validation rejects " + name + " (S01)"); }
        }
        Rejects(a => a.Ends = AnnotationEnds.ArrowEnd, "a closed outline with arrow ends");
        Rejects(a => a.Points.RemoveAt(0), "a closed outline with two points");
        Rejects(a => a.Kind = AnnotationKind.Freehand, "a closed pen drawing");
        var styled = ProjectStore.Deserialize(saved).Annotations.First(a => a.Closed); styled.CopyStyleFrom(new Annotation { Ends = AnnotationEnds.DotBoth, Color = "#0000FF" });
        check(styled.Ends == AnnotationEnds.None && styled.Color == "#0000FF", "3.5.2: restyling a closed outline keeps it without ends (S01)");
        var bare = Shape(RegionShape.Rectangle, RedactionEffect.Opaque, bounds, 1); bare.StrokeColor = null; bare.StrokeWidth = 0;
        check(Convert(bare) == null, "3.5.2: Fill None with no stroke makes nothing (S01)");

        // D1: a keyframed or tracked video shape cannot become an outline.
        var keyed = Shape(RegionShape.Rectangle, RedactionEffect.Opaque, bounds, 1); keyed.Start = 0; keyed.End = 5; keyed.PutManual(4, new(70, 40, 70, 50));
        var tracked = Shape(RegionShape.Rectangle, RedactionEffect.Opaque, bounds, 1); tracked.Tracking.Add(new TrackingSegment(0, 5, default, ""));
        check(!NoFillShape.CanConvert(keyed) && Convert(keyed) == null && !NoFillShape.CanConvert(tracked) && Convert(tracked) == null,
            "3.5.2: Fill None is refused for a keyframed or tracked video redaction (S01, D1)");
        var timed = Shape(RegionShape.Oval, RedactionEffect.Opaque, bounds, 4); timed.Start = 1.5; timed.End = 3.25;
        check(Convert(timed) is { Start: 1.5, End: 3.25 }, "3.5.2: a static video shape with Fill None keeps its exact time range (S01, D1)");

        // The closing side is drawn: (102, 80) back to (60, 30) passes through (81, 55).
        var source = Picture();
        Annotation Ring(bool closed) => new() { Kind = AnnotationKind.Polyline, Closed = closed, Points = [new(60, 30), new(130, 40), new(102, 80)], Width = 4, Color = "#FF0000", Order = 1 };
        byte[] Draw(Annotation a) { var p = new RedactionProject { Media = media }; p.Annotations.Add(a); return Pixels(EffectRenderer.Render(source, p, 0, null, default, AnnotationRaster.Create(p, W, H))); }
        check(Is(Draw(Ring(true)), (55 * W + 81) * 4, 0, 0, 255) && !Is(Draw(Ring(false)), (55 * W + 81) * 4, 0, 0, 255), "3.5.2: a closed outline draws its closing side (S01, D2)");
    }

    // S05: validated still exports with a later stroke crossing an earlier box (the strict colour check must allow it).
    private static async Task StrokeExport(MediaTools tools, string output, Action<bool, string> check)
    {
        var sourcePath = Path.Combine(output, "stroke-source.png"); if (File.Exists(sourcePath)) File.Delete(sourcePath);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(Picture()));
        using (var file = File.Create(sourcePath)) encoder.Save(file);
        var project = new RedactionProject { Media = new(sourcePath, new FileInfo(sourcePath).Length, await ProjectStore.HashAsync(sourcePath), W, H, 0, false) };
        var earlier = new Region { Shape = RegionShape.Rectangle, Color = "#000000", ShowDecorations = false, Order = 1 }; earlier.PutManual(0, new(10, 10, 90, 90)); project.Regions.Add(earlier);
        project.Regions.Add(Shape(RegionShape.Oval, RedactionEffect.Opaque, new(60, 20, 60, 60), 2, AnnotationDash.Dash, 8));
        project.Regions.Add(Shape(RegionShape.Rectangle, RedactionEffect.Blur, new(140, 20, 40, 60), 3, AnnotationDash.Solid, 5));
        foreach (var extension in new[] { ".png", ".jpg", ".webp" })
        {
            var destination = Path.Combine(output, "stroked" + extension); if (File.Exists(destination)) File.Delete(destination);
            try
            {
                await ImageExport.ExportAsync(destination, project, new(), Picture(), CancellationToken.None, tools);
                var decoded = Pixels(await tools.FrameAsync(destination, null, null, CancellationToken.None));
                bool Near(int x, int y, int b, int g, int r) { var i = (y * W + x) * 4; return Math.Abs(decoded[i] - b) < 50 && Math.Abs(decoded[i + 1] - g) < 50 && Math.Abs(decoded[i + 2] - r) < 50; }
                check(Near(30, 50, 0, 0, 0) && Near(90, 50, 0, 0, 0) && Near(137, 50, 0, 0, 255),
                    $"3.5.2: {extension} export with strokes over an earlier box is validated and keeps fills and strokes (S05)");
            }
            catch (Exception ex) { check(false, $"3.5.2: {extension} export with strokes over an earlier box is validated (S05): {ex.Message}"); }
        }
    }

    // S01/S05: every shape, fill and dash style; the stroke lies only outside the fill; ordering; video overlay parity.
    private static void StrokeRendering(string output, Action<bool, string> check)
    {
        var source = Picture(); var original = Pixels(source);
        var bounds = new MediaRect(60, 30, 70, 50);
        foreach (var shape in new[] { RegionShape.Rectangle, RegionShape.Oval, RegionShape.Polygon })
        foreach (var effect in new[] { RedactionEffect.Opaque, RedactionEffect.Blur, RedactionEffect.Pixelate })
        foreach (var dash in Enum.GetValues<AnnotationDash>())
        foreach (var rotation in new[] { 0d, 30d })
        {
            var name = $"{shape} {effect} {dash}{(rotation != 0 ? " turned" : "")}";
            var withStroke = new RedactionProject { Media = Still(output) }; withStroke.Regions.Add(Shape(shape, effect, bounds, 1, dash, 4, rotation));
            var without = ProjectStore.Deserialize(ProjectStore.Serialize(withStroke)); var bare = without.Regions[0]; bare.StrokeColor = null; bare.StrokeWidth = 0; bare.StrokeDash = AnnotationDash.Solid;
            var a = Pixels(EffectRenderer.Render(source, withStroke, 0, null)); var b = Pixels(EffectRenderer.Render(source, without, 0, null));
            var placed = EffectRenderer.AppliedRegion.Place(withStroke.Regions[0], bounds, 1, 1);
            int fillSame = 0, fillTotal = 0, strayChanges = 0, drawn = 0, band = 0, gaps = 0;
            for (var y = 0; y < H; y++) for (var x = 0; x < W; x++)
            {
                var i = (y * W + x) * 4;
                if (EffectRenderer.Covers(placed.Region, placed.Bounds, placed.Margin, x, y)) { fillTotal++; if (a[i] == b[i] && a[i + 1] == b[i + 1] && a[i + 2] == b[i + 2] && a[i + 3] == b[i + 3]) fillSame++; continue; }
                var differs = a[i] != b[i] || a[i + 1] != b[i + 1] || a[i + 2] != b[i + 2];
                if (!placed.InStrokeBand(x, y)) { if (differs) strayChanges++; continue; }
                band++;
                if (Is(a, i, 0, 0, 255)) drawn++;
                else if (a[i] == original[i] && a[i + 1] == original[i + 1] && a[i + 2] == original[i + 2]) gaps++;
            }
            check(fillTotal > 0 && fillSame == fillTotal, $"3.5.2: {name}: the stroke never changes a pixel of the fill (S01)");
            check(strayChanges == 0 && drawn > 0 && drawn + gaps == band, $"3.5.2: {name}: the stroke is drawn only just outside the fill, in its colour (S01)");
            check(dash == AnnotationDash.Solid ? gaps == 0 : gaps > band / 5, $"3.5.2: {name}: {(dash == AnnotationDash.Solid ? "a solid stroke has no gaps" : "a dashed stroke has gaps")} (S01)");
        }
        // The band is the stroke width beyond the redaction's own 1 px margin (left edge at x = 60, so the fill reaches x = 59).
        var wide = new RedactionProject { Media = Still(output) }; wide.Regions.Add(Shape(RegionShape.Rectangle, RedactionEffect.Opaque, bounds, 1, width: 6));
        var wp = Pixels(EffectRenderer.Render(source, wide, 0, null));
        var firstStroke = Enumerable.Range(0, 60).First(x => Is(wp, (55 * W + x) * 4, 0, 0, 255)); var firstFill = Enumerable.Range(0, 80).First(x => Is(wp, (55 * W + x) * 4, 0, 0, 0));
        check(firstFill - firstStroke == 6, $"3.5.2: a 6 px stroke is 6 px wide, outside the redaction's margin (S01; stroke from x = {firstStroke}, fill from x = {firstFill})");

        // Ordering: an earlier annotation is hidden by a later stroke; a later annotation and a later redaction draw over it.
        var layered = new RedactionProject { Media = Still(output) };
        layered.Annotations.Add(new Annotation { Kind = AnnotationKind.Line, Points = [new(10, 25), new(190, 25)], Width = 2, Color = "#00FF00", Order = 1 });
        layered.Regions.Add(Shape(RegionShape.Rectangle, RedactionEffect.Opaque, bounds, 2, width: 6));
        layered.Annotations.Add(new Annotation { Kind = AnnotationKind.Line, Points = [new(10, 55), new(190, 55)], Width = 2, Color = "#0000FF", Order = 3 });
        var cover = new Region { Shape = RegionShape.Rectangle, Color = "#FFFFFF", ShowDecorations = false, Order = 4 }; cover.PutManual(0, new(120, 0, 30, 120)); layered.Regions.Add(cover);
        var lp = Pixels(EffectRenderer.Render(source, layered, 0, null, default, AnnotationRaster.Create(layered, W, H)));
        check(Is(lp, (25 * W + 90) * 4, 0, 0, 255) && Is(lp, (25 * W + 30) * 4, 0, 255, 0), "3.5.2: an earlier annotation passes under a later redaction's stroke (S04)");
        check(Is(lp, (55 * W + 56) * 4, 255, 0, 0), "3.5.2: a later annotation draws over the stroke (S04)");
        check(Is(lp, (25 * W + 130) * 4, 255, 255, 255), "3.5.2: a later redaction covers an earlier one's stroke (S04)");

        // S05: the coloured-box video overlay draws the same fill and stroke as the shared renderer, frame by frame.
        var media = Still(output) with { Duration = 10, IsVideo = true };
        var map = new FrameTimeline(Enumerable.Range(0, 10).Select(i => new FrameStamp(i, i, 1)));
        var video = new RedactionProject { Media = media };
        foreach (var (shape, dash, rotation, order) in new[] { (RegionShape.Rectangle, AnnotationDash.Dash, 0d, 1L), (RegionShape.Oval, AnnotationDash.Dot, 20d, 2L), (RegionShape.Polygon, AnnotationDash.DashDot, 0d, 3L) })
        {
            var r = Shape(shape, RedactionEffect.Opaque, new(10, 10, 40, 40), order, dash, 3, rotation); r.Start = 2; r.End = 6; r.Keyframes.Clear();
            r.PutManual(2, new(10 + 55 * (order - 1), 15, 40, 40)); r.PutManual(6, new(20 + 55 * (order - 1), 60, 40, 40)); video.Regions.Add(r);
        }
        var white = BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgra32, null, Enumerable.Repeat((byte)255, W * H * 4).ToArray(), W * 4); white.Freeze();
        var mismatches = 0; var strokeSeen = 0;
        foreach (var frame in new[] { 0, 2, 4, 6, 8 })
        {
            var overlay = VideoExport.OverlayPixels(video, map, frame); var rendered = Pixels(EffectRenderer.Render(white, video, frame, map));
            for (var i = 0; i < overlay.Length; i += 4)
            {
                if (overlay[i + 3] == 255) { if (!Is(rendered, i, overlay[i], overlay[i + 1], overlay[i + 2])) mismatches++; if (overlay[i + 2] == 255 && overlay[i] == 0) strokeSeen++; }
                else if (overlay[i + 3] == 0 && !Is(rendered, i, 255, 255, 255)) mismatches++;
            }
        }
        check(mismatches == 0 && strokeSeen > 0, $"3.5.2: video overlay export and the preview renderer draw identical fills, strokes and timing (S05; {mismatches} pixels differ)");
    }
}
