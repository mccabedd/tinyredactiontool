// 3.6.0 Grab & Translate quality, Stage G: synthetic pages drawn with WPF, so their ground truth is exact. Each page has
// light or dark text, a coloured button, a menu with separators, an icon beside its label, a photo with a caption,
// italic, bold, coloured text, a price and a date. `--translate-synthetic <folder>` writes them with their truth files
// (the same format as the owner's fixtures) for `--translate-diagnose`; Release360QualityChecks.StageG runs them.
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class GrabTranslateSynthetic
{
    public const int Width = 860, Height = 360;

    private sealed record Region(string id, string kind, int[] box, string? text = null, bool bold = false, bool italic = false);

    /// <summary>Writes synthetic-light.png and synthetic-dark.png, each with its -truth.json; returns the pictures' paths.</summary>
    public static IReadOnlyList<string> Write(string folder)
    {
        Directory.CreateDirectory(folder);
        var written = new List<string>();
        foreach (var dark in new[] { false, true })
        {
            var name = dark ? "synthetic-dark" : "synthetic-light";
            var (pixels, regions) = Draw(dark);
            var png = Path.Combine(folder, name + ".png");
            using (var file = File.Create(png)) { var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(pixels)); encoder.Save(file); }
            var truth = new
            {
                picture = name + ".png", source = "is",
                note = "Synthetic page drawn by GrabTranslateSynthetic (3.6.0 quality Stage G); boxes are each piece's ink inflated by 4 px.",
                regions,
            };
            File.WriteAllText(Path.Combine(folder, name + "-truth.json"), JsonSerializer.Serialize(truth, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            written.Add(png);
        }
        return written;
    }

    private static (BitmapSource, List<Region>) Draw(bool dark)
    {
        Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
        var paper = dark ? C("#1E1F22") : Colors.White;
        Color Ink(string light, string onDark) => C(dark ? onDark : light);
        var regions = new List<Region>();
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(paper), null, new Rect(0, 0, Width, Height));

            int[] Box(Rect r, int by) => [(int)Math.Floor(r.X) - by, (int)Math.Floor(r.Y) - by, (int)Math.Ceiling(r.Width) + 2 * by, (int)Math.Ceiling(r.Height) + 2 * by];
            void Text(string id, string kind, string text, double x, double y, double size, Color ink, bool bold = false, bool italic = false)
            {
                var f = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), italic ? FontStyles.Italic : FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
                    size, new SolidColorBrush(ink), 1.0);
                dc.DrawText(f, new Point(x, y));
                regions.Add(new(id, kind, Box(f.BuildGeometry(new Point(x, y)).Bounds, 4), kind == "icon" ? null : text, bold, italic));
            }

            // Header: a dark band with a menu split by "|", and a coloured button.
            dc.DrawRectangle(new SolidColorBrush(C(dark ? "#0F1012" : "#24272B")), null, new Rect(0, 0, Width, 46));
            var x = 24.0;
            foreach (var (word, n) in new[] { "Heimilið", "Farartæki", "Fasteignir" }.Select((w, n) => (w, n)))
            {
                if (n > 0) { Text($"menu-bar-{n}", "icon", "|", x, 12, 15, C("#8A8F96")); x += 16; }
                Text($"menu-{n}", "translate", word, x, 12, 15, Colors.White);
                x += new FormattedText(word, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 15, Brushes.White, 1.0).Width + 16;
            }
            dc.DrawRoundedRectangle(new SolidColorBrush(C("#1F6FD1")), null, new Rect(640, 7, 190, 32), 5, 5);
            Text("button", "translate", "Skrá auglýsingu", 662, 12, 15, Colors.White, bold: true);

            // A search icon beside its label.
            var iconInk = new Pen(new SolidColorBrush(Ink("#555555", "#B0B0B0")), 2);
            dc.DrawEllipse(null, iconInk, new Point(31, 71), 6, 6);
            dc.DrawLine(iconInk, new Point(35.5, 75.5), new Point(41, 81));
            regions.Add(new("search-icon", "icon", [22, 62, 22, 22]));
            Text("search", "translate", "Leita að vörum", 52, 61, 15, Ink("#555555", "#B0B0B0"));

            Text("title", "translate", "Nýjustu auglýsingar", 24, 100, 22, Ink("#1E1E22", "#E6E6E6"), bold: true);

            // A photo, its caption, and the price under it.
            var random = new Random(7);
            for (var py = 0; py < 128; py += 8)
                for (var px = 0; px < 200; px += 8)
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb((byte)random.Next(40, 230), (byte)random.Next(40, 230), (byte)random.Next(40, 230))), null, new Rect(24 + px, 146 + py, 8, 8));
            regions.Add(new("photo", "icon", [24, 146, 200, 128]));
            Text("caption", "translate", "Notaður sófi til sölu", 24, 282, 14, Ink("#333333", "#D8D8D8"));
            Text("price", "preserve", "210.000 kr", 24, 306, 16, Ink("#1E1E22", "#E6E6E6"), bold: true);

            // Text beside the photo: italic, regular, coloured, bold coloured, and a date.
            Text("italic", "translate", "og vill eiga stefnumót", 260, 150, 16, Ink("#444444", "#CFCFCF"), italic: true);
            Text("regular", "translate", "Síðasta innskráning fyrir þremur dögum", 260, 190, 14, Ink("#333333", "#D8D8D8"));
            Text("blue", "translate", "Allar auglýsingar í flokknum", 260, 226, 14, Ink("#4A5560", "#AAB6C2"));
            Text("red", "translate", "Tilboð dagsins", 260, 262, 15, Ink("#B03A2E", "#FF8A7A"), bold: true);
            Text("date", "preserve", "12.11.2026", 260, 298, 14, Ink("#333333", "#D8D8D8"));
        }
        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual); bitmap.Freeze();
        return (bitmap, regions);
    }
}
