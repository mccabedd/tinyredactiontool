// 3.6.0 candidate 3: the owner's hand test of candidate 2 found Grab & Translate on a web form (einkamal.is) left text
// overlapping its drop-downs and some pieces untranslated. These checks hold the layout fix on small drawn pictures:
// a box's edge and a drop-down's arrow end a piece, icons read as letters are left out, accents above a word box are
// painted out, a longer translation runs on into empty space instead of failing, translations never overlap, and bold
// is told from the strokes. Also the owner's new defaults (Google with the network on) and the bar's new label.
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TinyRedaction.Core;
using TinyRedaction.Desktop;
using TinyRedaction.Desktop.Ocr;
using TinyRedaction.Desktop.Translation;

internal static class Release360Rc3Checks
{
    public static void Run(string output, Action<bool, string> check)
    {
        DropDowns(check);
        Accents(check);
        Room(check);
        Bold(check);
        check(SettingsWindow.BarButtonLabel("Ocr") == "OCR" && !AppSettings.BarButtonIds.Contains("Translate"), "3.6.0 c5: Settings lists OCR on the bar; Grab and Translate is one of its choices, not a button");
        check(new AppSettings() is { TranslationProvider: ProviderIds.GoogleFree, TranslationNetworkEnabled: true, TranslationReviewBeforeSend: false, TranslationCopyText: true },
            "3.6.0 c3: a fresh install translates with Google Translate (Free, Unofficial), network on, copy on; c5: review off");
        SettingsFolder(output, check);
    }

    // Candidate 5 (David: an update lost every setting): settings live beside the .exe, and a candidate's are moved there.
    private static void SettingsFolder(string output, Action<bool, string> check)
    {
        check(AppSettings.FolderOf(@"D:\Tools\TinyRedactionTool.exe") == @"D:\Tools" && AppSettings.FolderOf(@"C:\Program Files\dotnet\dotnet.exe") == null && AppSettings.FolderOf(null) == null,
            "3.6.0 c5 settings: they live in the running .exe's folder (not the folder it unpacks to), unless run through dotnet.exe");
        var root = System.IO.Path.Combine(output, "c5-settings"); if (System.IO.Directory.Exists(root)) System.IO.Directory.Delete(root, true);
        var temp = System.IO.Path.Combine(root, "temp"); var program = System.IO.Path.Combine(root, "program");
        var older = System.IO.Path.Combine(temp, "TinyRedactionTool", "AAA"); var newer = System.IO.Path.Combine(temp, "TinyRedactionTool", "BBB");
        System.IO.Directory.CreateDirectory(older); System.IO.Directory.CreateDirectory(newer); System.IO.Directory.CreateDirectory(program);
        System.IO.File.WriteAllText(System.IO.Path.Combine(older, "settings.json"), "old");
        System.IO.File.WriteAllText(System.IO.Path.Combine(newer, "settings.json"), "new");
        System.IO.File.SetLastWriteTimeUtc(System.IO.Path.Combine(older, "settings.json"), DateTime.UtcNow.AddDays(-2));
        var moved = AppSettings.MoveOutOfTemporary(program, temp);
        check(moved.Count == 1 && System.IO.File.ReadAllText(System.IO.Path.Combine(program, "settings.json")) == "new",
            "3.6.0 c5 settings: a candidate's newest settings are moved beside the .exe once");
        System.IO.File.WriteAllText(System.IO.Path.Combine(program, "settings.json"), "mine");
        check(AppSettings.MoveOutOfTemporary(program, temp).Count == 0 && System.IO.File.ReadAllText(System.IO.Path.Combine(program, "settings.json")) == "mine"
            && AppSettings.MoveOutOfTemporary(System.IO.Path.Combine(temp, "TinyRedactionTool", "BBB"), temp).Count == 0,
            "3.6.0 c5 settings: settings already beside the .exe are never replaced, and nothing moves into a temporary folder");
    }

    // ---- Drawing ---------------------------------------------------------------------------------------------------
    private sealed class Canvas(int width, int height)
    {
        public readonly int Width = width, Height = height;
        private readonly DrawingVisual visual = new();
        private readonly List<Action<DrawingContext>> draws = [];
        public void Text(string text, double size, Point at, bool bold = false) =>
            draws.Add(dc => dc.DrawText(Formatted(text, size, bold), at));
        public void Rectangle(Rect r, double thickness = 1) => draws.Add(dc => dc.DrawRectangle(null, new Pen(Brushes.Black, thickness), r));
        public void Disc(Point centre, double radius) => draws.Add(dc => dc.DrawEllipse(Brushes.Black, null, centre, radius, radius));
        public byte[] Pixels()
        {
            using (var dc = visual.RenderOpen()) { dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, Width, Height)); foreach (var d in draws) d(dc); }
            var rtb = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32); rtb.Render(visual);
            var p = new byte[Width * Height * 4]; rtb.CopyPixels(p, Width * 4, 0);
            // A screenshot is opaque; WPF leaves some anti-aliased text pixels partly see-through, which TRT leaves alone.
            for (var i = 3; i < p.Length; i += 4) p[i] = 255;
            return p;
        }
    }
    private static FormattedText Formatted(string text, double size, bool bold) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal), size, Brushes.Black, 1.0);
    /// <summary>The box round the ink of one piece of text drawn alone, as OCR would report it.</summary>
    private static Int32Rect Ink(string text, double size, Point at, int width, int height, bool bold = false)
    {
        var c = new Canvas(width, height); c.Text(text, size, at, bold); var p = c.Pixels();
        int left = width, top = height, right = -1, bottom = -1;
        for (var y = 0; y < height; y++) for (var x = 0; x < width; x++)
                if (p[(y * width + x) * 4] < 200) { left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
        return new(left, top, right - left + 1, bottom - top + 1);
    }
    private static RecognitionResult Read(int width, int height, params (string Text, Int32Rect Box)[] words)
    {
        var all = words.Select(w => new RecognizedWord(w.Text, w.Box, 90)).ToList();
        var bounds = TextUnits.Union(words.Select(w => w.Box).ToList());
        var line = new RecognizedLine(1, string.Join(' ', words.Select(w => w.Text)), bounds, all);
        return new(width, height, new Point(), "isl", line.Text, 90, [new RecognizedBlock(1, 0, bounds, [line])], [], TimeSpan.Zero, TimeSpan.Zero);
    }
    private static bool Overlap(MediaRect a, MediaRect b) => Overlap(new Rect(a.X, a.Y, a.Width, a.Height), new Rect(b.X, b.Y, b.Width, b.Height));
    private static bool Overlap(MediaRect a, Rect b) => Overlap(new Rect(a.X, a.Y, a.Width, a.Height), b);
    private static bool Overlap(Rect a, Rect b) => a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;

    // ---- A label, a drop-down with its arrow, and an icon ------------------------------------------------------------
    private static void DropDowns(Action<bool, string> check)
    {
        const int width = 420, height = 60; const double size = 20;
        var c = new Canvas(width, height);
        Point label = new(10, 16), inside = new(140, 16), arrow = new(232, 16), after = new(300, 16);
        c.Text("Konur", size, label); c.Rectangle(new Rect(130.5, 10.5, 125, 38)); c.Text("Allt", size, inside); c.Text("v", size, arrow);
        c.Disc(new Point(283, 30), 9); c.Text("Hæð", size, after);
        var pixels = c.Pixels(); var picture = new Picture(pixels, width, height);
        var konur = Ink("Konur", size, label, width, height); var allt = Ink("Allt", size, inside, width, height); var v = Ink("v", size, arrow, width, height);
        var icon = new Int32Rect(274, 21, 18, 18); /* the disc drawn above: x 274-291, y 21-38 */ var haed = Ink("Hæð", size, after, width, height);
        var result = Read(width, height, ("Konur", konur), ("Allt", allt), ("v", v), ("@", icon), ("Hæð", haed));

        check(TextUnits.Edge(picture, konur.X + konur.Width, allt.X, konur.Y, konur.Y + konur.Height) is >= 128 and <= 133,
            "3.6.0 c3: the edge of a box between two words is found");
        check(TextUnits.Edge(picture, konur.X, konur.X + konur.Width, konur.Y, konur.Y + konur.Height) < 0, "3.6.0 c3: the letters of a word are not taken for a box's edge");
        check(TextUnits.Icon(picture, new RecognizedWord("@", icon, 50)) && !TextUnits.Icon(picture, new RecognizedWord("v", v, 50)),
            "3.6.0 c3: a filled circle read as a letter is an icon; a drawn letter is not");
        var units = TextUnits.From(result, picture);
        var texts = units.Select(u => u.Text).ToList();
        check(texts.SequenceEqual(["Konur", "Allt", "Hæð"]), "3.6.0 c3: a label, the text in its drop-down and the next label are separate pieces, without the arrow or the icon (" + string.Join(" | ", texts) + ")");
        check(TextUnits.From(result).Any(u => u.Text == "v"), "3.6.0 c3: without the picture a lone \"v\" is kept (an arrow is only dropped when the pixels show the box)");

        // Each gets a longer translation: none may overlap another, the box's edge, the arrow or the icon.
        var translations = units.ToDictionary(u => u.Id, u => u.Text switch { "Konur" => "Women of all ages", "Allt" => "Everything", _ => "Height and weight" });
        var rebuilt = Reconstruction.Run(pixels, width, height, units, translations, new HashSet<string>(), null);
        var placed = rebuilt.Units.Where(r => r.Text != null).Select(r => r.Text!.Box).ToList();
        check(placed.Count >= 2, $"3.6.0 c3: the longer translations are placed ({placed.Count} of 3)");
        var overlap = false;
        for (var i = 0; i < placed.Count; i++) for (var j = i + 1; j < placed.Count; j++) overlap |= Overlap(placed[i], placed[j]);
        check(!overlap, "3.6.0 c3: no two translations overlap");
        var konurBox = rebuilt.Units.First(r => r.Unit.Text == "Konur").Text?.Box;
        check(konurBox is not { } k || k.X + k.Width <= 130, "3.6.0 c3: a label's translation stops before the drop-down beside it");
        check(placed.All(b => !Overlap(b, new Rect(icon.X, icon.Y, icon.Width, icon.Height)) && !Overlap(b, new Rect(v.X, v.Y, v.Width, v.Height))),
            "3.6.0 c3: no translation covers the arrow or the icon (" + string.Join("; ", rebuilt.Units.Select(r => $"{r.Unit.Text} {r.Status} {r.Text?.Box}")) + ")");
        var same = true;
        foreach (var r in new[] { icon, v }) for (var y = r.Y; y < r.Y + r.Height; y++) for (var x = r.X; x < r.X + r.Width; x++) same &= !rebuilt.Changed[y * width + x];
        check(same, "3.6.0 c3: the arrow's and the icon's pixels are left as they were");
    }

    // ---- Accents above the word box ----------------------------------------------------------------------------------
    private static void Accents(Action<bool, string> check)
    {
        const int width = 300, height = 70; const double size = 28; var at = new Point(20, 14);
        var c = new Canvas(width, height); c.Text("Öllu Ári", size, at); var pixels = c.Pixels();
        var ink = Ink("Öllu Ári", size, at, width, height);
        // OCR's box often starts at the capitals, under the dots and the acute: the same text without them.
        var box = Ink("Ollu Ari", size, at, width, height);
        var word = new Int32Rect(box.X, box.Y, box.Width, box.Height);
        check(ink.Y < word.Y - 2, "3.6.0 c3 (set-up): the accents sit above the word box");
        var unit = new TextUnit("u1", "Öllu Ári", word, [word], [word], word.Height, AnnotationAlign.Left);
        var rebuilt = Reconstruction.Run(pixels, width, height, [unit], new Dictionary<string, string> { ["u1"] = "All year" }, new HashSet<string>(), null);
        var dark = 0;
        for (var y = ink.Y; y < word.Y - 2; y++) for (var x = ink.X; x < ink.X + ink.Width; x++) if (rebuilt.Pixels[(y * width + x) * 4] < 160) dark++;
        check(rebuilt.Units[0].Status == UnitStatus.Replaced && dark == 0, $"3.6.0 c3: accents above the word box are painted out with the word ({dark} dark pixels left)");
    }

    // ---- Room beside the text, and pieces next to each other ---------------------------------------------------------
    private static void Room(Action<bool, string> check)
    {
        const int width = 460, height = 60; const double size = 20;
        var c = new Canvas(width, height); var a = new Point(10, 16); var b = new Point(200, 16);
        c.Text("Hi", size, a); c.Text("Ok", size, b); var pixels = c.Pixels();
        var ha = Ink("Hi", size, a, width, height); var hb = Ink("Ok", size, b, width, height);
        TextUnit Unit(string id, string text, Int32Rect r) => new(id, text, r, [r], [r], r.Height, AnnotationAlign.Left);
        var units = new[] { Unit("u1", "Hi", ha), Unit("u2", "Ok", hb) };
        var rebuilt = Reconstruction.Run(pixels, width, height, units, new Dictionary<string, string> { ["u1"] = "Hello to all of you here", ["u2"] = "Agreed by everyone" }, new HashSet<string>(), null);
        var first = rebuilt.Units[0]; var second = rebuilt.Units[1];
        check(first is { Status: UnitStatus.Replaced, Text: { } t } && t.Box.Width > ha.Width * 1.25 + 1 && t.FontSize >= ha.Height / 0.8 * 0.7 - 0.01,
            "3.6.0 c3: a much longer translation runs on into the empty space beside it instead of not fitting");
        check(first.Text is not { } f || second.Text is not { } s || !Overlap(f.Box, s.Box), "3.6.0 c3: a translation running on stops short of the next piece's translation");
        check(first.Text is not { } f2 || f2.Box.X + f2.Box.Width <= hb.X, "3.6.0 c3: a translation running on stops before the next piece's text");
    }

    // ---- Bold --------------------------------------------------------------------------------------------------------
    private static void Bold(Action<bool, string> check)
    {
        const int width = 360, height = 80; var at = new Point(10, 14);
        bool? Judge(bool bold, double size)
        {
            var c = new Canvas(width, height); c.Text("Search now", size, at, bold); var pixels = c.Pixels();
            var r = Ink("Search now", size, at, width, height, bold);
            var unit = new TextUnit("u1", "Search now", r, [r], [r], r.Height, AnnotationAlign.Left);
            return Reconstruction.Run(pixels, width, height, [unit], new Dictionary<string, string> { ["u1"] = "Leita núna" }, new HashSet<string>(), null).Units[0].Text?.Bold;
        }
        foreach (var size in new[] { 13.0, 15, 28, 36 }) // (18 and 22 px bold, drawn thin by WPF, read as regular: see Style)
        {
            var regular = Judge(false, size); var heavy = Judge(true, size);
            check(regular == false && heavy == true, $"3.6.0 c3: bold and regular text at {size} px are told apart from their strokes (regular {regular}, bold {heavy})");
        }
    }
}
