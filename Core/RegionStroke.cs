namespace TinyRedaction.Core;

// 3.5.2 (specs/01 §03): the outline math for a redaction's stroke, shared by the preview, still export and both
// video paths so they draw the same dashes. The stroke lies wholly outside the fill (the renderer paints only
// pixels its coverage test leaves out), so it can never open a hole in a redaction. Dashes repeat along the
// shape's outline in its own unturned frame, measured from the top-left corner (rectangle), the right-hand end of
// the horizontal axis (oval) or the first corner (polygon), with the same patterns, in stroke widths, as the
// flat-capped annotation outlines.
public static class RegionStroke
{
    public const double MinWidth = Annotation.MinWidth, MaxWidth = Annotation.MaxWidth;
    public static IReadOnlyList<double> Pattern(AnnotationDash dash) => dash switch
    {
        AnnotationDash.Dash => [2, 2], AnnotationDash.Dot => [1, 1], AnnotationDash.DashDot => [3, 1.5, 1, 1.5],
        AnnotationDash.DashDotDot => [3, 1.5, 1, 1.5, 1, 1.5], _ => []
    };
    // Whether a point at this distance along the outline is drawn (true throughout for a solid stroke).
    public static bool DashOn(AnnotationDash dash, double along, double width)
    {
        var pattern = Pattern(dash); if (pattern.Count == 0 || width <= 0) return true;
        var period = pattern.Sum() * width; var at = along % period; if (at < 0) at += period;
        for (var i = 0; i < pattern.Count; i++) { at -= pattern[i] * width; if (at < 0) return i % 2 == 0; }
        return true;
    }
    // Distance along the outline of shape b (the region's box in the caller's pixels) to the outline point nearest (x, y).
    public static double Along(Region r, MediaRect b, double x, double y)
    {
        if (r.Rotation != 0) { var local = ShapeTurn.Rotate(new MediaPoint(x, y), ShapeTurn.Centre(b), -r.Rotation); x = local.X; y = local.Y; }
        if (r.Shape == RegionShape.Rectangle)
        {
            double right = b.X + b.Width, bottom = b.Y + b.Height;
            var cx = Math.Clamp(x, b.X, right); var cy = Math.Clamp(y, b.Y, bottom);
            if (x > b.X && x < right && y > b.Y && y < bottom)
            {
                // Inside (only reached by callers testing the outline itself): use the nearest side.
                var nearest = new[] { y - b.Y, right - x, bottom - y, x - b.X }.Select((d, i) => (d, i)).MinBy(t => t.d).i;
                if (nearest == 0) cy = b.Y; else if (nearest == 1) cx = right; else if (nearest == 2) cy = bottom; else cx = b.X;
            }
            if (cy <= b.Y) return cx - b.X;
            if (cx >= right) return b.Width + cy - b.Y;
            if (cy >= bottom) return b.Width + b.Height + right - cx;
            return 2 * b.Width + b.Height + bottom - cy;
        }
        if (r.Shape == RegionShape.Oval)
        {
            double rx = b.Width / 2, ry = b.Height / 2;
            var angle = Math.Atan2((y - b.Y - ry) / ry, (x - b.X - rx) / rx); if (angle < 0) angle += 2 * Math.PI;
            var h = Math.Pow(rx - ry, 2) / Math.Pow(rx + ry, 2);
            var perimeter = Math.PI * (rx + ry) * (1 + 3 * h / (10 + Math.Sqrt(4 - 3 * h))); // Ramanujan
            return angle / (2 * Math.PI) * perimeter;
        }
        var vertices = r.Polygon.Select(p => new MediaPoint(b.X + p.X * b.Width, b.Y + p.Y * b.Height)).ToArray();
        double best = double.MaxValue, result = 0, walked = 0;
        for (var i = 0; i < vertices.Length; i++)
        {
            var a = vertices[i]; var c = vertices[(i + 1) % vertices.Length];
            var dx = c.X - a.X; var dy = c.Y - a.Y; var length2 = dx * dx + dy * dy; var length = Math.Sqrt(length2);
            var t = length2 == 0 ? 0 : Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / length2, 0, 1);
            var distance = Math.Pow(x - a.X - t * dx, 2) + Math.Pow(y - a.Y - t * dy, 2);
            if (distance < best) { best = distance; result = walked + t * length; }
            walked += length;
        }
        return result;
    }
}
