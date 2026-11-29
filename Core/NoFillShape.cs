namespace TinyRedaction.Core;

// 3.5.2 (specs/01 §04, decisions D1 and D2): a shape applied with Fill None is an annotation, never a redaction,
// so it can never be counted as secure coverage. A rectangle or oval becomes the matching outline annotation (with
// the shape's rotation); a polygon becomes a closed Polyline through its turned corners. The outline takes the
// shape's stroke colour, width and dash, and keeps its creation order and (on video) its exact time range.
// Tracked or keyframed video shapes cannot be converted (D1): annotations hold one fixed geometry.
public static class NoFillShape
{
    // Whether this region can be applied (or turned) into a no-fill outline.
    public static bool CanConvert(Region r) => r.Keyframes.Count <= 1 && r.Tracking.Count == 0 && (r.Shape != RegionShape.Polygon || r.Polygon.Count >= 3);
    public const string TrackedReason = "Fill None is not available for a tracked or keyframed video redaction: an outline annotation keeps one fixed position.";

    // The outline annotation for r drawn at bounds (media pixels), or null when r has no stroke or cannot be converted.
    public static Annotation? ToAnnotation(Region r, MediaRect bounds, double mediaWidth, double mediaHeight)
    {
        if (!r.HasStroke || !CanConvert(r)) return null;
        var a = new Annotation
        {
            Order = r.Order, Start = r.Start, End = r.End, Color = r.StrokeColor!,
            Width = (int)Math.Clamp(Math.Round(r.StrokeWidth), Annotation.MinWidth, Annotation.MaxWidth), Dash = r.StrokeDash
        };
        MediaPoint Clamp(MediaPoint p) => new(Math.Clamp(p.X, 0, mediaWidth), Math.Clamp(p.Y, 0, mediaHeight));
        if (r.Shape == RegionShape.Polygon)
        {
            var centre = ShapeTurn.Centre(bounds);
            a.Kind = AnnotationKind.Polyline; a.Closed = true;
            a.Points = r.Polygon.Select(p => Clamp(ShapeTurn.Rotate(new(bounds.X + p.X * bounds.Width, bounds.Y + p.Y * bounds.Height), centre, r.Rotation))).ToList();
            return a;
        }
        var left = Math.Clamp(bounds.X, 0, mediaWidth); var top = Math.Clamp(bounds.Y, 0, mediaHeight);
        a.Kind = r.Shape == RegionShape.Oval ? AnnotationKind.Oval : AnnotationKind.Rectangle;
        a.Box = new(left, top, Math.Max(1, Math.Min(bounds.X + bounds.Width, mediaWidth) - left), Math.Max(1, Math.Min(bounds.Y + bounds.Height, mediaHeight) - top));
        a.Rotation = r.Rotation;
        return a;
    }
}
