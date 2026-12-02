using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;
using TinyRedaction.Desktop;

// 3.5.2 (specs/01 §02–§04, decisions D1–D3) through the real window: the region popup's fill and stroke swatches,
// None, Swap, the Safe and Annotation profiles (saved, and Safe at every launch), Apply, Undo, and the policy.
internal static class Release352StyleChecks
{
    private const int W = 200, H = 120;
    public static void Run(string output, Action<bool, string> check)
    {
        var savedPath = AppSettings.Path;
        AppSettings.Path = Path.Combine(output, "release352-settings.json"); if (File.Exists(AppSettings.Path)) File.Delete(AppSettings.Path);
        try
        {
            FirstSession(output, check);
            Restart(output, check);
            Editing(output, check);
            Policy(output, check);
        }
        finally { AppSettings.Path = savedPath; }
    }

    private sealed class Session : IDisposable
    {
        public readonly MainWindow Window; public readonly PreviewSurface Preview;
        private readonly double scale;
        public Session(string output, ManagedPolicy policy)
        {
            var pixels = new byte[W * H * 4];
            for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = 0xC0; pixels[i + 1] = 0xD0; pixels[i + 2] = 0xE0; pixels[i + 3] = 255; }
            var image = BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgra32, null, pixels, W * 4); image.Freeze();
            Window = new MainWindow(policy) { WindowState = WindowState.Normal, Width = 1240, Height = 800, Left = -20000, Top = 0, ShowInTaskbar = false };
            Window.Show();
            Preview = (PreviewSurface)Window.FindName("Preview");
            Preview.Image = image;
            Preview.Project = new RedactionProject { Media = new(Path.Combine(output, "style-ui.png"), 1, new string('0', 64), W, H, 0, false) };
            Call("Refresh");
            Preview.ResetViewport(); Window.UpdateLayout(); Preview.Fit(); Preview.UpdateLayout();
            scale = Math.Min(Preview.ActualWidth / W, Preview.ActualHeight / H);
        }
        public Point At(double x, double y) => new((Preview.ActualWidth - W * scale) / 2 + x * scale, (Preview.ActualHeight - H * scale) / 2 + y * scale);
        public void Drag(double x1, double y1, double x2, double y2) { Preview.PointerDown(At(x1, y1), MouseButton.Left); Preview.PointerMove(At(x2, y2)); Preview.PointerUp(); Window.UpdateLayout(); }
        public void Click(string name) { ((Button)Window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Window.UpdateLayout(); }
        public T Find<T>(string name) => (T)Window.FindName(name);
        public object? Call(string method, params object?[] args) => typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Window, args);
        public void Undo() { Call("Undo", Window, new RoutedEventArgs()); Window.UpdateLayout(); }
        public RedactionProject Project => Preview.Project;
        public bool PopupShown => Find<Border>("RegionPopup").Visibility == Visibility.Visible;
        public bool LinePopupShown => Find<Border>("LinePopup").Visibility == Visibility.Visible;
        public string ApplyLabel => (string)Find<Button>("PopupRedact").Content;
        public void Dispose() { Preview.Project = new(); Preview.Selected = null; Preview.SelectAnnotation(null); Window.Close(); }
    }

    private static void FirstSession(string output, Action<bool, string> check)
    {
        using var s = new Session(output, new());
        var p = s.Preview;
        // S02: the first launch is Safe: a black solid fill and no stroke.
        check(!s.Window.AnnotationProfileActive && p.DrawingEffect == RedactionEffect.Opaque && p.DrawingColor == "#000000" && !p.DrawingNoFill && p.DrawingStrokeColor == null,
            "3.5.2: TRT starts in the Redaction profile: a black solid fill and no stroke (S02)");
        s.Click("RectangleTool");
        s.Drag(20, 20, 60, 50);
        var safe = s.Project.Regions.SingleOrDefault();
        check(safe is { Effect: RedactionEffect.Opaque, Color: "#000000", HasStroke: false } && s.PopupShown && s.ApplyLabel == "Apply",
            "3.5.2: a Safe shape is a black redaction with no stroke, and the popup's button says Apply (S01, S02)");
        check(!s.Find<Button>("PopupStyleNone").IsEnabled && (s.Find<Button>("PopupStyleNone").ToolTip as string ?? "").Contains("stroke first", StringComparison.Ordinal),
            "3.5.2: Fill None is not offered while the shape has no stroke (a shape needs a fill or a stroke) (S01)");
        s.Click("PopupRedact");
        check(p.Selected == null && s.Project.Regions.Count == 1 && !s.PopupShown, "3.5.2: Apply accepts the redaction (S03)");
        check(s.Find<Button>("PopupProfile").ToolTip as string == "Redaction Profile (click for Annotation)",
            $"3.6.2: the profile button says Redaction Profile (click for Annotation) ({s.Find<Button>("PopupProfile").ToolTip})");

        // S02: switching profile changes only what new shapes get.
        var before = ProjectStore.Serialize(s.Project);
        s.Click("PopupProfile");
        check(s.Window.AnnotationProfileActive && p.DrawingNoFill && p.DrawingStrokeColor == "#FF0000" && p.DrawingStrokeWidth == 4 && ProjectStore.Serialize(s.Project) == before,
            "3.5.2: the Annotation profile gives no fill and a red 4 px stroke, and switching changes no shape already drawn (S02, S03)");

        // S02 (owner's report, 29 November 2026): the shape just drawn and not yet applied follows the profile switch.
        s.Click("PopupProfile");
        s.Drag(90, 30, 140, 70);
        var drawn = s.Project.Regions.LastOrDefault();
        check(!s.Window.AnnotationProfileActive && s.Project.Regions.Count == 2 && drawn is { Effect: RedactionEffect.Opaque, Color: "#000000", HasStroke: false } && p.Selected == drawn,
            "3.5.2: back in Safe, a new shape is a black redaction waiting for Apply (S02)");
        s.Click("PopupProfile");
        var switched = s.Project.Annotations.SingleOrDefault();
        check(s.Window.AnnotationProfileActive && s.Project.Regions.Count == 1 && switched is { Kind: AnnotationKind.Rectangle, Color: "#FF0000", Width: 4 } && switched.Id == drawn!.Id
            && p.SelectedAnnotation == switched && s.PopupShown && s.ApplyLabel == "Apply",
            $"3.5.2: switching to Annotation turns the unapplied shape into a red 4 px outline with no fill, still waiting for Apply (S02, S03); annotations: {string.Join(", ", s.Project.Annotations.Select(a => $"{a.Kind} {a.Color} {a.Width}"))}, regions {s.Project.Regions.Count}");
        check(s.Find<Button>("PopupProfile").ToolTip as string == "Annotation Profile (click for Redaction)",
            $"3.6.2: in Annotation the profile button says Annotation Profile (click for Redaction) ({s.Find<Button>("PopupProfile").ToolTip})");
        s.Click("PopupProfile");
        var refilled = s.Project.Regions.LastOrDefault();
        check(!s.Window.AnnotationProfileActive && s.Project.Annotations.Count == 0 && s.Project.Regions.Count == 2 && refilled is { Effect: RedactionEffect.Opaque, Color: "#000000", HasStroke: false }
            && refilled.Id == drawn!.Id && p.Selected == refilled,
            "3.5.2: switching back to Safe makes it a black redaction with no stroke again (S02, S03)");
        s.Undo();
        check(s.Project.Annotations.Count == 1 && s.Project.Regions.Count == 1, "3.5.2: Undo undoes one profile switch of the unapplied shape (S03)");
        s.Undo(); s.Undo();
        check(ProjectStore.Serialize(s.Project) == before, "3.5.2: two more Undo steps remove the drawing, leaving the applied shape as it was (S03)");
        // An applied shape selected again does not follow the switch.
        p.Selected = s.Project.Regions.Single(); s.Call("Refresh");
        s.Click("PopupProfile");
        check(s.Window.AnnotationProfileActive && ProjectStore.Serialize(s.Project) == before && s.Project.Annotations.Count == 0,
            "3.5.2: switching profile with an applied shape selected leaves it unchanged (S02)");
        p.Selected = null; s.Call("Refresh");

        // S01: a shape drawn with Fill None is an outline annotation straight away, in the drawing's Undo step.
        s.Drag(90, 30, 140, 70);
        var outline = s.Project.Annotations.SingleOrDefault();
        check(s.Project.Regions.Count == 1 && outline is { Kind: AnnotationKind.Rectangle, Color: "#FF0000", Width: 4 } && Math.Abs(outline.Box.Width - 50) < 1 && p.SelectedAnnotation == outline,
            "3.5.2: a rectangle drawn with Fill None becomes a red outline annotation, not a redaction (S01)");
        check(s.PopupShown && !s.LinePopupShown && s.ApplyLabel == "Apply" && s.Find<StackPanel>("PopupColorOption").Visibility != Visibility.Visible,
            "3.5.2: the new outline keeps the region popup (fill, stroke, Apply), without Auto or the Eyedropper (S03, D3)");
        // S03: Blur on the new outline fills it, as one Undo step; Undo makes it an outline again.
        s.Click("PopupBlur");
        var filled = s.Project.Regions.LastOrDefault();
        check(s.Project.Annotations.Count == 0 && s.Project.Regions.Count == 2 && filled is { Effect: RedactionEffect.Blur, StrokeColor: "#FF0000", StrokeWidth: 4 } && filled.Id == outline!.Id && p.Selected == filled,
            "3.5.2: Blur on the new outline makes it a Blur redaction with the red stroke, keeping its identity (S03)");
        s.Undo();
        check(s.Project.Regions.Count == 1 && s.Project.Annotations.SingleOrDefault() is { Kind: AnnotationKind.Rectangle }, "3.5.2: one Undo makes it an outline again (S03)");
        s.Undo();
        check(s.Project.Regions.Count == 1 && s.Project.Annotations.Count == 0, "3.5.2: the next Undo removes the drawing: drawing with Fill None is one Undo step (S03)");

        // S03: Apply keeps the outline; it is saved as an annotation only.
        // Blur on the outline also became the style for new shapes (as any effect choice does); Fill None again.
        check(p.DrawingEffect == RedactionEffect.Blur && !p.DrawingNoFill && s.Window.ApplyFillNone() && p.DrawingNoFill,
            "3.5.2: filling an outline sets the style for new shapes, and Fill None can be chosen again with nothing selected (S03)");
        s.Click("RectangleTool"); s.Drag(90, 30, 140, 70);
        s.Click("PopupRedact");
        check(s.Project.Annotations.Count == 1 && s.Project.Regions.Count == 1 && p.SelectedAnnotation == null && !s.PopupShown,
            "3.5.2: Apply keeps the outline as an annotation and adds no redaction (S03)");
        try { ProjectStore.Validate(ProjectStore.Deserialize(ProjectStore.Serialize(s.Project))); check(true, "3.5.2: the project with the outline passes validation (S01)"); }
        catch (InvalidDataException ex) { check(false, "3.5.2: the project with the outline passes validation (S01): " + ex.Message); }

        // A polygon with Fill None is a closed polyline (D2).
        s.Click("PolygonTool");
        foreach (var (x, y) in new[] { (150.0, 80.0), (190.0, 85.0), (170.0, 110.0) }) { p.PointerDown(s.At(x, y), MouseButton.Left); p.PointerUp(); }
        p.CompletePolygon(); s.Window.UpdateLayout();
        check(s.Project.Annotations.LastOrDefault() is { Kind: AnnotationKind.Polyline, Closed: true, Points.Count: 3 } && s.Project.Regions.Count == 1,
            "3.5.2: a polygon drawn with Fill None becomes a closed polyline outline (S01, D2)");
        s.Click("PopupRedact");

        // S03: Swap for new shapes: no fill + red stroke ⇄ red fill + no stroke.
        check(s.Window.Swap() && !p.DrawingNoFill && p.DrawingColor == "#FF0000" && p.DrawingEffect == RedactionEffect.Opaque && p.DrawingStrokeColor == null,
            "3.5.2: Swap turns no fill and a red stroke into a red fill and no stroke (S03)");
        check(s.Window.Swap() && p.DrawingNoFill && p.DrawingStrokeColor == "#FF0000", "3.5.2: Swap again gives back no fill and the red stroke (S03)");

        // S01: a stroke on the Safe redaction, then Fill None makes it an outline (one Undo step).
        safe = s.Project.Regions.Single(); // Undo restores a copy of the project
        p.Selected = safe; s.Call("Refresh");
        s.Window.ApplyStroke("#00FF00", null, null, false);
        check(safe!.StrokeColor == "#00FF00" && safe.StrokeWidth == 4 && safe.Effect == RedactionEffect.Opaque, "3.5.2: a stroke colour on the selected redaction gives it a stroke and keeps its fill (S01, S03)");
        s.Window.ApplyStroke(null, 7, AnnotationDash.Dash, false);
        check(safe.StrokeWidth == 7 && safe.StrokeDash == AnnotationDash.Dash, "3.5.2: the popup's width and dash restyle the selected redaction's stroke (S01)");
        s.Click("PopupFillSwatch");
        check(s.Find<Button>("PopupStyleNone").IsEnabled, "3.5.2: with a stroke, Fill None is offered for the selected redaction (S01)");
        var regionsBefore = s.Project.Regions.Count;
        s.Click("PopupStyleNone");
        check(s.Project.Regions.Count == regionsBefore - 1 && s.Project.Annotations.Any(a => a.Kind == AnnotationKind.Rectangle && a.Color == "#00FF00" && a.Width == 7 && a.Dash == AnnotationDash.Dash),
            "3.5.2: Fill None on the selected redaction makes a matching outline annotation (S01)");
        s.Undo();
        check(s.Project.Regions.Count == regionsBefore && s.Project.Regions.Any(r => r.StrokeColor == "#00FF00" && r.Effect == RedactionEffect.Opaque), "3.5.2: Undo gives the redaction back (S03)");

        // D1: a keyframed redaction keeps its fill.
        var keyed = new Region { Name = "Keyed", Start = 0, End = 0, StrokeColor = "#0000FF", StrokeWidth = 3, Order = AnnotationRules.NextOrder(s.Project) };
        keyed.PutManual(0, new(10, 80, 30, 20)); keyed.Keyframes.Add(new(1, new(12, 80, 30, 20), keyed.Keyframes[0].Origin));
        s.Project.Regions.Add(keyed); p.Selected = keyed; s.Call("Refresh"); s.Click("PopupFillSwatch");
        check(!s.Find<Button>("PopupStyleNone").IsEnabled && s.Find<Button>("PopupStyleNone").ToolTip as string == NoFillShape.TrackedReason && !s.Window.ApplyFillNone() && s.Project.Regions.Contains(keyed),
            "3.5.2: Fill None is disabled, with the reason, for a keyframed or tracked redaction (S01, D1)");
        s.Project.Regions.Remove(keyed); p.Selected = null; s.Call("Refresh");

        // S02: Safe again (its own style), and the profiles are saved.
        s.Click("PopupProfile");
        check(!s.Window.AnnotationProfileActive && !p.DrawingNoFill && p.DrawingStrokeColor == null && p.DrawingColor == "#000000" && p.DrawingEffect == RedactionEffect.Opaque,
            "3.5.2: back in Safe, new shapes get Safe's own style (black, no stroke); the restyling went to the Annotation profile (S02)");
        s.Click("BlurTool");
        var saved = AppSettings.Load();
        check(saved.SafeProfile is { Effect: RedactionEffect.Blur, NoStroke: true } && saved.AnnotationProfile is { NoFill: true, NoStroke: false, StrokeColor: "#00FF00", StrokeWidth: 7, StrokeDash: AnnotationDash.Dash },
            "3.5.2: both profiles are saved in settings.json (S02)");
    }

    // S02: after a restart Safe starts black with no stroke again; Annotation keeps what it was given.
    private static void Restart(string output, Action<bool, string> check)
    {
        using var s = new Session(output, new());
        var p = s.Preview;
        check(!s.Window.AnnotationProfileActive && p.DrawingEffect == RedactionEffect.Opaque && p.DrawingColor == "#000000" && p.DrawingStrokeColor == null && !p.DrawingNoFill,
            "3.5.2: after a restart TRT starts in Safe with a black fill and no stroke, even though Blur was saved (S02)");
        s.Click("PopupProfile");
        check(p.DrawingNoFill && p.DrawingStrokeColor == "#00FF00" && p.DrawingStrokeWidth == 7 && p.DrawingStrokeDash == AnnotationDash.Dash, "3.5.2: the Annotation profile is remembered across a restart (S02)");
        var bad = AppSettings.Parse("{\"SafeProfile\":{\"Effect\":9,\"FillColor\":\"red\",\"Strength\":40,\"StrokeWidth\":-3,\"NoFill\":true,\"NoStroke\":true}}");
        check(bad.SafeProfile is { Effect: RedactionEffect.Opaque, FillColor: "#000000", Strength: 5, StrokeWidth: 4, NoStroke: false }, "3.5.2: damaged saved profiles fall back to safe values (S02)");
    }

    // S01/S03: an oval with every dash style, Swap rules, and Delete and Undo of a filled shape with its stroke.
    private static void Editing(string output, Action<bool, string> check)
    {
        if (File.Exists(AppSettings.Path)) File.Delete(AppSettings.Path);
        using var s = new Session(output, new());
        var p = s.Preview;
        s.Click("OvalTool"); s.Drag(30, 30, 90, 80);
        var oval = s.Project.Regions.SingleOrDefault();
        s.Window.ApplyStroke("#FF0000", 5, null, false);
        var dashes = true;
        foreach (var dash in Enum.GetValues<AnnotationDash>())
        {
            s.Window.ApplyStroke(null, null, dash, false);
            var back = ProjectStore.Deserialize(ProjectStore.Serialize(s.Project)).Regions.Single();
            dashes &= oval!.StrokeDash == dash && back.StrokeDash == dash && back.StrokeColor == "#FF0000" && back.StrokeWidth == 5 && back.Shape == RegionShape.Oval && back.Effect == RedactionEffect.Opaque;
        }
        check(oval is { Shape: RegionShape.Oval } && dashes, "3.5.2: an oval redaction takes every existing dash style on its stroke, and each is saved and loaded back (S01)");

        // S03: Swap on the selected redaction trades its colours, as one Undo step.
        s.Window.ApplyStroke(null, null, AnnotationDash.Solid, false);
        check(s.Window.Swap() && oval!.Color == "#FF0000" && oval.StrokeColor == "#000000" && oval.Effect == RedactionEffect.Opaque, "3.5.2: Swap trades the selected redaction's fill and stroke colours (S03)");
        s.Undo(); oval = s.Project.Regions.Single(); p.Selected = oval; s.Call("Refresh");
        check(oval.Color == "#000000" && oval.StrokeColor == "#FF0000", "3.5.2: one Undo reverses the Swap (S03)");

        // S03: with a Blur fill there is no colour to swap, so Swap is disabled and says why; the effect is unchanged.
        s.Click("PopupBlur");
        var swap = s.Find<Button>("PopupSwapStyle");
        check(oval.Effect == RedactionEffect.Blur && !swap.IsEnabled && (swap.ToolTip as string ?? "").Contains("Blur and Pixelate", StringComparison.Ordinal) && !s.Window.Swap() && oval.Effect == RedactionEffect.Blur && oval.StrokeColor == "#FF0000",
            "3.5.2: Swap is disabled with a reason for a Blur fill and never turns Blur into Solid (S03)");
        s.Click("PopupPixelate");
        check(oval.Effect == RedactionEffect.Pixelate && !swap.IsEnabled && oval.StrokeColor == "#FF0000", "3.5.2: Swap stays disabled for a Pixelate fill, which keeps its stroke (S03)");

        // S03: the fill and its stroke are one shape: Delete removes both, Undo brings both back.
        var id = oval.Id;
        s.Click("PopupDelete");
        check(s.Project.Regions.Count == 0 && s.Project.Annotations.Count == 0 && p.Selected == null, "3.5.2: Delete removes the redaction together with its stroke (S03)");
        s.Undo();
        check(s.Project.Regions.SingleOrDefault() is { Effect: RedactionEffect.Pixelate, StrokeColor: "#FF0000", StrokeWidth: 5, Shape: RegionShape.Oval } r && r.Id == id && s.Project.Annotations.Count == 0,
            "3.5.2: Undo brings the redaction back with its stroke, as one shape (S03)");

        // S01: an oval drawn with Fill None is an oval outline.
        s.Click("PopupProfile"); s.Click("OvalTool"); s.Drag(110, 20, 180, 100);
        check(s.Project.Annotations.SingleOrDefault() is { Kind: AnnotationKind.Oval, Color: "#FF0000" } && s.Project.Regions.Count == 1, $"3.5.2: an oval drawn with Fill None becomes an oval outline annotation (S01) (annotations: {string.Join(", ", s.Project.Annotations.Select(a => a.Kind + " " + a.Color))}; redactions: {string.Join(", ", s.Project.Regions.Select(r => r.Shape + " " + r.Effect))}; no fill {p.DrawingNoFill}, tool {p.Tool})");
        s.Click("PopupRedact");
    }

    // S06: DisableVisualObscuration still blocks Blur and Pixelate, also when filling an outline or switching profile.
    private static void Policy(string output, Action<bool, string> check)
    {
        var settings = AppSettings.Load(); settings.AnnotationProfile.Effect = RedactionEffect.Pixelate; settings.Save();
        using var s = new Session(output, new(DisableVisualObscuration: true));
        var p = s.Preview;
        s.Click("PopupProfile");
        check(p.DrawingEffect == RedactionEffect.Opaque, "3.5.2: a saved Pixelate profile gives Solid when the policy disables visual obscuration (S06)");
        s.Click("RectangleTool"); s.Drag(90, 30, 140, 70);
        var outline = s.Project.Annotations.SingleOrDefault();
        s.Click("PopupBlur");
        check(outline != null && s.Project.Annotations.Contains(outline) && s.Project.Regions.Count == 0, "3.5.2: Blur cannot fill an outline when the policy disables it (S06)");
        s.Click("PopupOpaque");
        check(s.Project.Regions.SingleOrDefault() is { Effect: RedactionEffect.Opaque } && s.Project.Annotations.Count == 0, "3.5.2: Solid still fills the outline under the policy (S06)");
        s.Undo(); var again = s.Project.Annotations.Single(); s.Window.SelectPendingOutline(again); s.Call("Refresh");
        s.Click("PopupPixelate");
        check(s.Project.Regions.Count == 0 && s.Project.Annotations.Contains(again) && !s.Find<Button>("PopupBlur").IsEnabled && !s.Find<Button>("PopupPixelate").IsEnabled,
            "3.5.2: Pixelate cannot fill an outline either, and the popup's Blur and Pixelate are disabled (S06)");
        s.Click("PopupOpaque");
        var region = s.Project.Regions.Single();
        s.Window.ApplyStroke("#00FF00", null, null, false);
        check(s.Window.Swap() && region.Effect == RedactionEffect.Opaque && s.Window.ApplyFillNone() && s.Project.Regions.Count == 0 && s.Project.Annotations.Count == 1,
            "3.5.2: under the policy, Swap and Fill None never produce Blur or Pixelate: outlines hide nothing and are not counted as redactions (S06)");
    }
}
