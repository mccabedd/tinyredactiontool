using TinyRedaction.Core;

namespace TinyRedaction.Desktop;

// 3.5.2 (specs/01 §02, decision D3): the two style profiles behind the region popup's profile switcher. Each keeps its
// own fill (Solid, Blur or Pixelate with its colour, strength and Aggressive, or None) and stroke (None or an opaque
// colour, with its width and dash), saved in settings.json. Safe is a secure solid black redaction with no stroke;
// Annotation is no fill with a red stroke. TRT always starts in Safe with a black fill and no stroke: only Safe's
// remembered blur strength and stroke width and dash carry over. Switching only changes what new shapes get.
public sealed class RedactionProfile
{
    public const string SafeFill = "#000000", AnnotationStroke = "#FF0000";
    public const double DefaultStrokeWidth = 4;
    public RedactionEffect Effect { get; set; }
    public bool NoFill { get; set; }
    public string FillColor { get; set; } = SafeFill;
    public int Strength { get; set; } = 5;
    public bool Aggressive { get; set; }
    public bool NoStroke { get; set; } = true;
    public string StrokeColor { get; set; } = AnnotationStroke;
    public double StrokeWidth { get; set; } = DefaultStrokeWidth;
    public AnnotationDash StrokeDash { get; set; }

    public static RedactionProfile Safe() => new();
    public static RedactionProfile Annotation() => new() { NoFill = true, NoStroke = false };
    public RedactionProfile Copy() => (RedactionProfile)MemberwiseClone();
    // The secure start: a black opaque fill and no stroke, keeping only the remembered strength, width and dash.
    public RedactionProfile AtLaunch() { var p = Copy(); p.Effect = RedactionEffect.Opaque; p.NoFill = false; p.FillColor = SafeFill; p.NoStroke = true; return p; }
    // Anything out of range goes back to the profile's default; a profile with neither fill nor stroke gets its stroke back.
    public RedactionProfile Cleaned(RedactionProfile defaults)
    {
        var p = Copy();
        if (!Enum.IsDefined(p.Effect)) p.Effect = defaults.Effect;
        if (p.FillColor == null || !Core.Annotation.ValidColor(p.FillColor)) p.FillColor = defaults.FillColor;
        if (p.StrokeColor == null || !Core.Annotation.ValidColor(p.StrokeColor)) p.StrokeColor = defaults.StrokeColor;
        p.FillColor = p.FillColor.ToUpperInvariant(); p.StrokeColor = p.StrokeColor.ToUpperInvariant();
        if (p.Strength is < 1 or > 10) p.Strength = defaults.Strength;
        if (!double.IsFinite(p.StrokeWidth) || p.StrokeWidth < RegionStroke.MinWidth || p.StrokeWidth > RegionStroke.MaxWidth) p.StrokeWidth = defaults.StrokeWidth;
        p.StrokeWidth = Math.Round(p.StrokeWidth);
        if (!Enum.IsDefined(p.StrokeDash)) p.StrokeDash = defaults.StrokeDash;
        if (p.NoFill && p.NoStroke) p.NoStroke = false;
        return p;
    }
}
