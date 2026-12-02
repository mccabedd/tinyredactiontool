using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using TinyRedaction.Core;

namespace TinyRedaction.Desktop;

// 3.5.2 (specs/01 §02–§04, decisions D1–D3): fill and stroke in the region popup.
// - Two swatches (Fill-Stroke.png): fill top left, stroke bottom right, the active one on top. Click makes one active,
//   double-click chooses its colour, None applies to the active one (never to both), the arrow swaps them.
// - Two profiles (Safe and Annotation), switched by the small icon; each keeps its own fill and stroke in settings.json.
//   TRT always starts in Safe with a black fill and no stroke (RedactionProfile.AtLaunch). Switching changes what
//   new shapes get and the shape just drawn while it is still selected and not yet applied (one Undo step):
//   applied shapes never change.
// - Fill None makes an outline annotation, never a redaction (NoFillShape). A shape drawn with Fill None becomes one
//   at once, in the drawing's Undo step, and stays "pending" while selected: this popup (not the line window) stays
//   with it, so Solid, Blur or Pixelate can still fill it (one Undo step) and Apply keeps it as an outline.
//   Tracked or keyframed video redactions cannot lose their fill (D1).
// The toolbar's Solid, Blur and Pixelate tools are unchanged (D3): choosing one gives new shapes that fill again.
public partial class MainWindow
{
    private RedactionProfile safeProfile = RedactionProfile.Safe(), annotationProfile = RedactionProfile.Annotation();
    private bool annotationProfileActive, profilesLoaded, strokeSwatchActive, styleUpdating;
    // The outline just made with Fill None, while it stays selected.
    private Guid? pendingOutline;
    // The redaction just drawn, while it stays selected and is not yet applied.
    private Guid? pendingRegion;
    private Region? PendingRegion => pendingRegion is { } id && Preview.Selected is { } r && r.Id == id && Project.Regions.Contains(r) ? r : null;
    private RedactionProfile ActiveProfile => annotationProfileActive ? annotationProfile : safeProfile;
    internal bool AnnotationProfileActive => annotationProfileActive;
    private Annotation? PendingOutline => pendingOutline is { } id && SelectedAnnotation is { } a && a.Id == id ? a : null;
    private const string NoFillNote = "it is an outline annotation, not a redaction";

    private void InitializeRedactionStyle()
    {
        PopupStrokeDash.ItemsSource = LineStyleItem.Dashes;
        Preview.NoFillShapeDrawn += OutlineDrawn;
        Preview.ShapeDrawn += r => pendingRegion = r.Id;
    }
    // Called by ApplySettings: the profiles are read once, at launch (Safe always starts black with no stroke).
    private void LoadProfiles(AppSettings settings)
    {
        if (profilesLoaded) return;
        profilesLoaded = true;
        safeProfile = settings.SafeProfile.AtLaunch(); annotationProfile = settings.AnnotationProfile.Copy(); annotationProfileActive = false;
        PushProfile();
    }
    // The active profile becomes the style for new shapes and the options shown with nothing selected.
    private void PushProfile()
    {
        var p = ActiveProfile;
        Preview.DrawingEffect = policy.DisableVisualObscuration ? RedactionEffect.Opaque : p.Effect;
        Preview.DrawingColor = p.FillColor; Preview.DrawingStrength = p.Strength; Preview.DrawingAggressive = p.Aggressive;
        Preview.DrawingNoFill = p.NoFill;
        Preview.DrawingStrokeColor = p.NoStroke ? null : p.StrokeColor; Preview.DrawingStrokeWidth = p.StrokeWidth; Preview.DrawingStrokeDash = p.StrokeDash;
        strokeSwatchActive = p.NoFill;
        if (Preview.Selected == null && EffectChoice != null)
        { updating = true; EffectChoice.SelectedIndex = (int)Preview.DrawingEffect; EffectMode.SelectedIndex = p.Aggressive ? 1 : 0; EffectStrength.Value = p.Strength; updating = false; }
        if (OpaqueTool != null) UpdateToolButtons();
        UpdateColorControls();
    }
    // The style for new shapes is kept in the active profile and saved for next time.
    private void StoreProfile()
    {
        var p = ActiveProfile;
        p.Effect = Preview.DrawingEffect; p.FillColor = Preview.DrawingColor.ToUpperInvariant(); p.Strength = Preview.DrawingStrength; p.Aggressive = Preview.DrawingAggressive;
        p.NoFill = Preview.DrawingNoFill; p.NoStroke = Preview.DrawingStrokeColor == null;
        if (Preview.DrawingStrokeColor != null) p.StrokeColor = Preview.DrawingStrokeColor.ToUpperInvariant();
        p.StrokeWidth = Preview.DrawingStrokeWidth; p.StrokeDash = Preview.DrawingStrokeDash;
        if (annotationProfileActive) Settings.AnnotationProfile = p.Copy(); else Settings.SafeProfile = p.Copy();
        Settings.Save();
    }

    private void SwitchProfile(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        annotationProfileActive = !annotationProfileActive;
        PushProfile();
        var name = annotationProfileActive ? "Annotation profile" : "Redaction profile";
        var restyled = RestylePendingShape();
        Refresh();
        Status.Text = restyled != null ? $"{name}: {restyled} Applied shapes are unchanged."
            : $"{name}: new shapes get {Describe(ActiveProfile)}. Applied shapes are unchanged.";
    }
    // The shape just drawn and not yet applied takes the new profile's fill and stroke, as one Undo step.
    // Returns what changed, or null when nothing is pending. Fill None keeps the rules of ApplyFillNone (D1),
    // and DisableVisualObscuration keeps Blur and Pixelate out (NewDrawingRegion).
    private string? RestylePendingShape()
    {
        if (Project.Media is not { } media) return null;
        var p = ActiveProfile;
        if (PendingRegion is { } r)
        {
            if (p.NoFill && !p.NoStroke)
            {
                var stroked = new Region { Shape = r.Shape, Polygon = r.Polygon, Rotation = r.Rotation, Keyframes = r.Keyframes, Tracking = r.Tracking, Order = r.Order, Start = r.Start, End = r.End,
                    StrokeColor = p.StrokeColor, StrokeWidth = p.StrokeWidth, StrokeDash = p.StrokeDash };
                if (NoFillShape.CanConvert(r) && NoFillShape.ToAnnotation(stroked, r.GeometryAt(r.Start), media.Width, media.Height) is { } a)
                {
                    a.Id = r.Id;
                    history.Checkpoint(Project);
                    Project.Regions.Remove(r); Project.Annotations.Add(a);
                    pendingRegion = null; SelectPendingOutline(a);
                    return $"{r.Name} is now an outline with {Describe(p)} ({NoFillNote}). Undo restores it.";
                }
                // A tracked or keyframed video redaction keeps its fill (D1); it still takes the stroke.
                history.Checkpoint(Project);
                r.StrokeColor = p.StrokeColor; r.StrokeWidth = p.StrokeWidth; r.StrokeDash = p.StrokeDash;
                return $"{r.Name} keeps its fill (a tracked or keyframed video redaction cannot lose it) and gets the profile's stroke.";
            }
            var template = Preview.NewDrawingRegion(r.Shape);
            history.Checkpoint(Project);
            CopyFillAndStroke(template, r);
            ApplyAutoColour();
            return $"{r.Name} now has {Describe(p)}. Undo restores it.";
        }
        if (PendingOutline is { } outline)
        {
            if (p.NoFill)
            {
                if (p.NoStroke) return null;
                history.Checkpoint(Project);
                outline.Color = p.StrokeColor; outline.Width = (int)Math.Clamp(Math.Round(p.StrokeWidth), Annotation.MinWidth, Annotation.MaxWidth); outline.Dash = p.StrokeDash;
                return $"the outline now has {Describe(p)}. Undo restores it.";
            }
            var template = Preview.NewDrawingRegion(RegionShape.Rectangle);
            if (NoFillShape.ToRegion(outline, template) is not { } region) return null;
            CopyFillAndStroke(template, region);
            history.Checkpoint(Project);
            Project.Annotations.Remove(outline); Project.Regions.Add(region);
            pendingOutline = null; strokeSwatchActive = p.NoStroke ? false : strokeSwatchActive;
            Preview.SelectAnnotation(null); Preview.Selected = region; pendingRegion = region.Id;
            ApplyAutoColour();
            return $"{region.Name} is a redaction again with {Describe(p)}. Undo makes it an outline.";
        }
        return null;
    }
    private static void CopyFillAndStroke(Region from, Region to)
    {
        to.Effect = from.Effect; to.Color = from.Color; to.AutoColor = from.AutoColor; to.Strength = from.Strength; to.Aggressive = from.Aggressive;
        to.StrokeColor = from.StrokeColor; to.StrokeWidth = from.StrokeWidth; to.StrokeDash = from.StrokeDash;
    }
    private static string Describe(RedactionProfile p) =>
        (p.NoFill ? "no fill" : p.Effect == RedactionEffect.Opaque ? $"a {p.FillColor} solid fill" : $"a {p.Effect.ToString().ToLowerInvariant()} fill") +
        (p.NoStroke ? " and no stroke" : $" and a {p.StrokeColor} stroke {p.StrokeWidth:0} px wide");

    // ---- What the swatches show: the selected redaction, the pending outline, or the style for new shapes ----
    private readonly record struct StyleState(bool NoFill, RedactionEffect Effect, string FillColor, string? Stroke, double Width, Core.AnnotationDash Dash, bool CanLoseFill);
    private StyleState CurrentStyle()
    {
        if (PendingOutline is { } a) return new(true, RedactionEffect.Opaque, Preview.DrawingColor, a.Color, a.Width, a.Dash, true);
        if (Preview.Selected is { } r && Project.Regions.Contains(r))
            return new(false, r.Effect, r.Color, r.HasStroke ? r.StrokeColor : null, r.HasStroke ? r.StrokeWidth : Preview.DrawingStrokeWidth, r.HasStroke ? r.StrokeDash : Preview.DrawingStrokeDash, NoFillShape.CanConvert(r));
        return new(Preview.DrawingNoFill, Preview.DrawingEffect, Preview.DrawingColor, Preview.DrawingStrokeColor, Preview.DrawingStrokeWidth, Preview.DrawingStrokeDash, true);
    }
    private void UpdateStyleControls()
    {
        if (PopupFillSwatch == null) return;
        var s = CurrentStyle();
        var region = Preview.Selected is { } r && Project.Regions.Contains(r) ? r : null;
        if (s.NoFill) strokeSwatchActive = true; else if (s.Stroke == null) strokeSwatchActive = false;
        PopupFillSwatch.Content = Swatch(s.NoFill ? null : s.Effect, s.FillColor, false, !strokeSwatchActive);
        PopupStrokeSwatch.Content = Swatch(s.Stroke == null ? null : RedactionEffect.Opaque, s.Stroke ?? "#000000", true, strokeSwatchActive);
        Panel.SetZIndex(PopupFillSwatch, strokeSwatchActive ? 1 : 2); Panel.SetZIndex(PopupStrokeSwatch, strokeSwatchActive ? 2 : 1);
        PopupFillSwatch.ToolTip = s.NoFill ? "Fill: None (" + NoFillNote + "). Double-click to choose a fill colour."
            : s.Effect == RedactionEffect.Opaque ? $"Fill: {s.FillColor}. Double-click to choose the colour." : $"Fill: {s.Effect}";
        PopupStrokeSwatch.ToolTip = s.Stroke == null ? "Stroke: None. Double-click to choose a stroke colour." : $"Stroke: {s.Stroke}, {s.Width:0} px. Double-click to choose the colour.";
        // None for the active swatch: never both, and never for a tracked or keyframed video redaction's fill (D1).
        if (strokeSwatchActive)
        {
            PopupStyleNone.IsEnabled = !busy && s.Stroke != null && !s.NoFill;
            PopupStyleNone.ToolTip = s.NoFill ? "The stroke stays: a shape needs a fill or a stroke." : "Stroke None";
        }
        else
        {
            PopupStyleNone.IsEnabled = !busy && !s.NoFill && s.Stroke != null && s.CanLoseFill;
            PopupStyleNone.ToolTip = !s.CanLoseFill ? NoFillShape.TrackedReason : s.Stroke == null ? "The fill stays: a shape needs a fill or a stroke. Give it a stroke first." : "Fill None: the shape becomes an outline (" + NoFillNote + ")";
        }
        // Swap trades the fill and stroke colours (or None); Blur and Pixelate have no colour to swap.
        var swapFillNone = s.Stroke == null;
        PopupSwapStyle.IsEnabled = !busy && (s.NoFill || s.Effect == RedactionEffect.Opaque) && (!swapFillNone || s.CanLoseFill) && (region == null || !swapFillNone || region.Effect == RedactionEffect.Opaque);
        PopupSwapStyle.ToolTip = !s.NoFill && s.Effect != RedactionEffect.Opaque ? "Swap needs a Solid fill: Blur and Pixelate have no colour to swap."
            : swapFillNone && !s.CanLoseFill ? NoFillShape.TrackedReason : "Swap Fill and Stroke";
        PopupProfile.ToolTip = annotationProfileActive ? "Annotation Profile (click for Redaction)" : "Redaction Profile (click for Annotation)";
        PopupProfile.Content = annotationProfileActive ? "◑" : "◐";
        PopupStrokeOptions.Visibility = s.Stroke != null ? Visibility.Visible : Visibility.Collapsed;
        styleUpdating = true;
        PopupStrokeWidth.Value = Math.Round(s.Width); PopupStrokeDash.SelectedIndex = (int)s.Dash;
        styleUpdating = false;
        foreach (var b in new Control[] { PopupFillSwatch, PopupStrokeSwatch, PopupProfile, PopupStrokeWidth, PopupStrokeDash }) b.IsEnabled = !busy;
    }
    private static readonly Brush BlurSwatch = Frozen(new LinearGradientBrush(Color.FromRgb(0xE4, 0xE8, 0xEE), Color.FromRgb(0x84, 0x90, 0xA0), 45));
    private static readonly Brush PixelSwatch = Frozen(new DrawingBrush(new GeometryDrawing(Brushes.SlateGray, null, Geometry.Parse("M0,0 H4 V4 H0 Z M4,4 H8 V8 H4 Z")))
    { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 8, 8), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 8, 8), ViewboxUnits = BrushMappingMode.Absolute });
    private static Brush Frozen(Brush b) { b.Freeze(); return b; }
    // A swatch: a filled square (fill), a hollow square (stroke), or white with a red diagonal (None).
    private static UIElement Swatch(RedactionEffect? effect, string colour, bool stroke, bool active)
    {
        Brush brush;
        try { brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour)); } catch (FormatException) { brush = Brushes.Black; }
        var grid = new Grid { Width = 24, Height = 24 };
        var frame = new Border { BorderBrush = active ? new SolidColorBrush(Color.FromRgb(0x17, 0x65, 0xA5)) : new SolidColorBrush(Color.FromRgb(0x9A, 0xA3, 0xB2)), BorderThickness = new Thickness(active ? 2 : 1), Background = Brushes.White };
        grid.Children.Add(frame);
        if (effect == null)
            grid.Children.Add(new Line { X1 = 3, Y1 = 21, X2 = 21, Y2 = 3, Stroke = Brushes.Red, StrokeThickness = 2 });
        else if (stroke)
            grid.Children.Add(new Border { Margin = new Thickness(active ? 2 : 1), BorderBrush = brush, BorderThickness = new Thickness(6) });
        else
            grid.Children.Add(new Border { Margin = new Thickness(active ? 2 : 1), Background = effect == RedactionEffect.Blur ? BlurSwatch : effect == RedactionEffect.Pixelate ? PixelSwatch : brush });
        return grid;
    }

    private void ActivateSwatch(object sender, RoutedEventArgs e)
    {
        var s = CurrentStyle();
        var stroke = sender == PopupStrokeSwatch;
        // A missing fill or stroke can still be made active, to give it a colour.
        strokeSwatchActive = stroke || s.NoFill;
        UpdateStyleControls();
    }
    private void ChooseSwatchColour(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (busy) return;
        e.Handled = true;
        var stroke = sender == PopupStrokeSwatch;
        var s = CurrentStyle();
        if (!stroke && !s.NoFill && s.Effect != RedactionEffect.Opaque) { Status.Text = $"A {s.Effect} fill has no colour. Choose Solid to give it one."; return; }
        var start = (Color)ColorConverter.ConvertFromString(stroke ? s.Stroke ?? RedactionProfile.AnnotationStroke : s.FillColor);
        using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true, AnyColor = true, Color = System.Drawing.Color.FromArgb(start.R, start.G, start.B) };
        if (dialog.ShowDialog(new DialogOwner(new System.Windows.Interop.WindowInteropHelper(this).Handle)) != System.Windows.Forms.DialogResult.OK) return;
        var colour = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
        if (stroke) { strokeSwatchActive = true; ApplyStroke(colour, null, null, false); }
        else { strokeSwatchActive = false; ApplyFillColour(colour); }
    }
    // A fill colour: a pending outline is filled (Solid); a no-fill style for new shapes becomes a Solid fill.
    internal void ApplyFillColour(string colour)
    {
        if (busy) return;
        colour = colour.ToUpperInvariant();
        if (PendingOutline is { } outline) { FillOutline(outline, RedactionEffect.Opaque, colour); return; }
        if (Preview.Selected == null && Preview.DrawingNoFill) { Preview.DrawingNoFill = false; Preview.DrawingEffect = RedactionEffect.Opaque; StoreProfile(); }
        ApplyColor(colour, "Chose");
    }

    // A stroke change: colour (null with none = Stroke None), width or dash, on the selected redaction or pending
    // outline (one Undo step), and for new shapes.
    internal void ApplyStroke(string? colour, double? width, Core.AnnotationDash? dash, bool none)
    {
        if (busy) return;
        colour = colour?.ToUpperInvariant();
        var w = width is { } given ? Math.Clamp(Math.Round(given), RegionStroke.MinWidth, RegionStroke.MaxWidth) : (double?)null;
        if (PendingOutline is { } a)
        {
            if (none) return; // the outline is all stroke
            var newColour = colour ?? a.Color; var newWidth = w is { } nw ? (int)nw : a.Width; var newDash = dash ?? a.Dash;
            if (newColour != a.Color || newWidth != a.Width || newDash != a.Dash) { history.Checkpoint(Project); a.Color = newColour; a.Width = newWidth; a.Dash = newDash; }
            SetDrawingStroke(newColour, newWidth, newDash);
        }
        else if (Preview.Selected is { } r && Project.Regions.Contains(r))
        {
            string? newColour = none ? null : colour ?? r.StrokeColor;
            if (newColour == null && !none) return; // width or dash with no stroke: nothing to change
            var newWidth = newColour == null ? 0 : w ?? (r.HasStroke ? r.StrokeWidth : Preview.DrawingStrokeWidth);
            var newDash = newColour == null ? Core.AnnotationDash.Solid : dash ?? (r.HasStroke ? r.StrokeDash : Preview.DrawingStrokeDash);
            if (newColour != r.StrokeColor || newWidth != r.StrokeWidth || newDash != r.StrokeDash)
            { history.Checkpoint(Project); r.StrokeColor = newColour; r.StrokeWidth = newWidth; r.StrokeDash = newDash; }
            if (newColour != null) SetDrawingStroke(newColour, newWidth, newDash);
            else if (!Preview.DrawingNoFill) { Preview.DrawingStrokeColor = null; StoreProfile(); }
        }
        else
        {
            if (none) { if (Preview.DrawingNoFill) return; Preview.DrawingStrokeColor = null; StoreProfile(); }
            else SetDrawingStroke(colour, w ?? Preview.DrawingStrokeWidth, dash ?? Preview.DrawingStrokeDash);
        }
        Refresh();
    }
    private void SetDrawingStroke(string? colour, double width, Core.AnnotationDash dash)
    {
        if (colour != null) Preview.DrawingStrokeColor = colour;
        Preview.DrawingStrokeWidth = width; Preview.DrawingStrokeDash = dash;
        StoreProfile();
    }
    private void PopupStrokeWidthChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (styleUpdating || initializing || PopupStrokeWidth == null) return;
        ApplyStroke(null, e.NewValue, null, false);
    }
    private void PopupStrokeDashChanged(object sender, SelectionChangedEventArgs e)
    {
        if (styleUpdating || initializing || PopupStrokeDash.SelectedIndex < 0) return;
        ApplyStroke(null, null, (Core.AnnotationDash)PopupStrokeDash.SelectedIndex, false);
    }

    private void ChooseStyleNone(object sender, RoutedEventArgs e)
    {
        if (busy || !PopupStyleNone.IsEnabled) return;
        if (strokeSwatchActive) { ApplyStroke(null, null, null, true); Status.Text = "Stroke None."; return; }
        ApplyFillNone();
    }
    // Fill None: the selected redaction becomes an outline annotation (one Undo step); for new shapes, no fill.
    internal bool ApplyFillNone()
    {
        if (busy || Project.Media is not { } media) return false;
        if (Preview.Selected is { } r && Project.Regions.Contains(r))
        {
            if (!NoFillShape.CanConvert(r)) { Status.Text = NoFillShape.TrackedReason; return false; }
            if (NoFillShape.ToAnnotation(r, r.GeometryAt(r.Start), media.Width, media.Height) is not { } a) { Status.Text = "Give the shape a stroke first: a shape needs a fill or a stroke."; return false; }
            history.Checkpoint(Project);
            Project.Regions.Remove(r); Project.Annotations.Add(a);
            Preview.DrawingNoFill = true; StoreProfile();
            SelectPendingOutline(a);
            Status.Text = $"{r.Name} has no fill now: {NoFillNote}. Solid, Blur or Pixelate fills it again; Undo restores it.";
            return true;
        }
        if (PendingOutline != null || Preview.DrawingStrokeColor == null) return false;
        Preview.DrawingNoFill = true; strokeSwatchActive = true; StoreProfile(); Refresh();
        Status.Text = "New shapes get no fill: each one is an outline annotation, not a redaction.";
        return true;
    }
    internal void SelectPendingOutline(Annotation a)
    {
        pendingOutline = a.Id; strokeSwatchActive = true;
        Preview.Selected = null; Preview.SelectAnnotation(a); Refresh();
    }
    // A shape drawn with Fill None: an outline annotation at once, in the drawing's own Undo step.
    private void OutlineDrawn(Region r)
    {
        if (Project.Media is not { } media || !Project.Regions.Contains(r)) return;
        // Without a stroke it would be invisible: it stays a (filled) redaction, the safe side.
        if (NoFillShape.ToAnnotation(r, r.GeometryAt(r.Start), media.Width, media.Height) is not { } a) return;
        Project.Regions.Remove(r); Project.Annotations.Add(a);
        SelectPendingOutline(a);
        Status.Text = $"Outline drawn with Fill None: {NoFillNote}. Solid, Blur or Pixelate fills it; Apply keeps it.";
    }
    // Solid, Blur or Pixelate (or a fill colour) on the pending outline: it becomes a redaction again, one Undo step.
    internal bool FillOutline(Annotation outline, RedactionEffect effect, string? colour = null)
    {
        if (busy || policy.DisableVisualObscuration && effect != RedactionEffect.Opaque) return false;
        var template = Preview.NewDrawingRegion(RegionShape.Rectangle);
        template.Effect = effect; if (colour != null) { template.Color = colour; template.AutoColor = false; }
        if (NoFillShape.ToRegion(outline, template) is not { } region) return false;
        // A fill chosen by swapping takes the stroke's place (Swap leaves no stroke).
        history.Checkpoint(Project);
        Project.Annotations.Remove(outline); Project.Regions.Add(region);
        pendingOutline = null;
        Preview.DrawingNoFill = false; Preview.DrawingEffect = effect; if (colour != null) { Preview.DrawingColor = colour; Preview.DrawingAutoColor = false; }
        StoreProfile();
        strokeSwatchActive = false;
        Preview.SelectAnnotation(null); Preview.Selected = region;
        updating = true; EffectChoice.SelectedIndex = (int)effect; updating = false;
        Refresh();
        Status.Text = $"{region.Name} is a {(effect == RedactionEffect.Opaque ? "Solid" : effect.ToString())} Fill redaction again. Undo makes it an outline.";
        return true;
    }

    private void SwapStyle(object sender, RoutedEventArgs e) => Swap();
    // Swap: the fill and stroke trade colours (or None), as one Undo step.
    internal bool Swap()
    {
        if (busy || !PopupSwapStyle.IsEnabled || Project.Media is not { } media) return false;
        var s = CurrentStyle();
        if (PendingOutline is { } outline)
        {
            var colour = outline.Color;
            if (!FillOutline(outline, RedactionEffect.Opaque, colour)) return false;
            if (Preview.Selected is { } filled) { filled.StrokeColor = null; filled.StrokeWidth = 0; filled.StrokeDash = Core.AnnotationDash.Solid; }
            Preview.DrawingStrokeColor = null; StoreProfile(); Refresh();
            Status.Text = $"Swapped: a {colour} fill and no stroke. Undo swaps back.";
            return true;
        }
        if (Preview.Selected is { } r && Project.Regions.Contains(r))
        {
            if (r.Effect != RedactionEffect.Opaque) return false;
            if (!r.HasStroke)
            {
                // The fill colour becomes the stroke and the fill becomes None: an outline (D1 applies).
                if (!NoFillShape.CanConvert(r)) { Status.Text = NoFillShape.TrackedReason; return false; }
                var stroked = new Region { Shape = r.Shape, Polygon = r.Polygon, Rotation = r.Rotation, Keyframes = r.Keyframes, Tracking = r.Tracking, Order = r.Order, Start = r.Start, End = r.End,
                    StrokeColor = r.Color, StrokeWidth = Preview.DrawingStrokeWidth, StrokeDash = Preview.DrawingStrokeDash };
                if (NoFillShape.ToAnnotation(stroked, r.GeometryAt(r.Start), media.Width, media.Height) is not { } a) return false;
                a.Id = r.Id;
                history.Checkpoint(Project);
                Project.Regions.Remove(r); Project.Annotations.Add(a);
                SelectPendingOutline(a);
                Status.Text = $"Swapped: no fill and a {a.Color} stroke ({NoFillNote}). Undo swaps back.";
                return true;
            }
            history.Checkpoint(Project);
            (r.Color, r.StrokeColor) = (r.StrokeColor!, r.Color); r.AutoColor = false;
            Refresh();
            Status.Text = $"Swapped: a {r.Color} fill and a {r.StrokeColor} stroke. Undo swaps back.";
            return true;
        }
        // The style for new shapes.
        if (s.NoFill) { Preview.DrawingColor = s.Stroke!; Preview.DrawingEffect = RedactionEffect.Opaque; Preview.DrawingNoFill = false; Preview.DrawingStrokeColor = null; Preview.DrawingAutoColor = false; strokeSwatchActive = false; }
        else if (s.Stroke == null) { Preview.DrawingStrokeColor = s.FillColor; Preview.DrawingNoFill = true; strokeSwatchActive = true; }
        else { Preview.DrawingStrokeColor = s.FillColor; Preview.DrawingColor = s.Stroke; Preview.DrawingAutoColor = false; }
        StoreProfile(); Refresh();
        Status.Text = "Swapped the fill and stroke for new shapes.";
        return true;
    }
}
