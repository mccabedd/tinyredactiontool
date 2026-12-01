// 3.6.0 (M1): the shared recognition service. Input is an immutable snapshot of composited pixels (never a
// file, so no image decoder inside the engine sees untrusted data); output keeps the engine's own words,
// bounds and confidences in the snapshot's pixel space. One engine per language set is created on demand,
// used by one recognition at a time, and disposed after it has been idle for a while.
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TinyRedaction.Desktop.Ocr;

/// <summary>A word as the engine read it. <see cref="Confidence"/> is Tesseract's own 0–100 value, never estimated.</summary>
/// <see cref="Language"/> (3.6.1 DEF-04): the pack the engine read the word with, when it was given more than one.
internal sealed record RecognizedWord(string Text, System.Windows.Int32Rect Bounds, float? Confidence, string? Language = null);
/// <summary><see cref="StartsParagraph"/>: the engine found a new paragraph here (M2 keeps paragraphs apart in the result).</summary>
internal sealed record RecognizedLine(int Id, string Text, System.Windows.Int32Rect Bounds, IReadOnlyList<RecognizedWord> Words, bool StartsParagraph = false);
internal sealed record RecognizedBlock(int Id, int ReadingOrder, System.Windows.Int32Rect Bounds, IReadOnlyList<RecognizedLine> Lines);

/// <summary>Bounds are in the pixels of the snapshot given to <see cref="TextRecognizer.RecognizeAsync"/>; add
/// <see cref="SelectionOrigin"/> to place them on the picture the snapshot was taken from.</summary>
internal sealed record RecognitionResult(int ImageWidth, int ImageHeight, System.Windows.Point SelectionOrigin, string Languages, string Text,
    float? MeanConfidence, IReadOnlyList<RecognizedBlock> Blocks, IReadOnlyList<string> Warnings, TimeSpan EngineLoad, TimeSpan Recognition);

internal sealed class TextRecognizer : IDisposable
{
    private readonly SemaphoreSlim busy = new(1, 1);
    private readonly string? rootOverride;
    private readonly TimeSpan idleEviction;
    private Tesseract.TesseractEngine? engine;
    private string? engineLanguages;
    private Timer? evictTimer;
    private bool disposed;

    internal TextRecognizer(string? rootOverride = null, TimeSpan? idleEviction = null)
    { this.rootOverride = rootOverride; this.idleEviction = idleEviction ?? TimeSpan.FromMinutes(2); }

    /// <summary>Tesseract language codes joined with '+', e.g. "isl+eng". Each must be an installed pack.</summary>
    internal Task<RecognitionResult> RecognizeAsync(BitmapSource snapshot, System.Windows.Point selectionOrigin, string languages, CancellationToken cancel = default)
        => RecognizeAsync(snapshot, selectionOrigin, languages, Tesseract.PageSegMode.Auto, cancel);

    /// <summary>Grab & Translate quality, Stage B: <paramref name="mode"/> (the whole page, or one line of text for a
    /// second reading of a line) is the engine's own page segmentation mode.</summary>
    internal Task<RecognitionResult> RecognizeAsync(BitmapSource snapshot, System.Windows.Point selectionOrigin, string languages, Tesseract.PageSegMode mode, CancellationToken cancel = default)
    {
        var frozen = snapshot.Format == PixelFormats.Bgra32 || snapshot.Format == PixelFormats.Bgr32 ? snapshot : new FormatConvertedBitmap(snapshot, PixelFormats.Bgra32, null, 0);
        var width = frozen.PixelWidth; var height = frozen.PixelHeight;
        var pixels = new byte[width * height * 4];
        frozen.CopyPixels(pixels, width * 4, 0);
        return Task.Run(async () =>
        {
            await busy.WaitAsync(cancel).ConfigureAwait(false);
            try { return Recognize(pixels, width, height, selectionOrigin, languages, mode, cancel); }
            finally { busy.Release(); }
        }, cancel);
    }

    private RecognitionResult Recognize(byte[] bgra, int width, int height, System.Windows.Point origin, string languages, Tesseract.PageSegMode mode, CancellationToken cancel)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var requested = languages.Split('+', StringSplitOptions.RemoveEmptyEntries);
        if (requested.Length == 0 || requested.Any(l => !l.All(c => char.IsAsciiLetterLower(c) || c == '_'))) throw new ArgumentException("Invalid OCR language list.", nameof(languages));
        evictTimer?.Dispose(); evictTimer = null;
        var load = System.Diagnostics.Stopwatch.StartNew();
        var data = OcrRuntime.EnsureLoaded(rootOverride);
        var missing = requested.Where(l => !File.Exists(Path.Combine(data, l + ".traineddata"))).ToArray();
        if (missing.Length > 0) throw new InvalidOperationException("OCR language pack not installed: " + string.Join(", ", missing));
        if (engine is null || engineLanguages != languages)
        {
            engine?.Dispose(); engine = null;
            engine = new Tesseract.TesseractEngine(data, languages, Tesseract.EngineMode.LstmOnly);
            engineLanguages = languages;
        }
        load.Stop();
        cancel.ThrowIfCancellationRequested();
        var run = System.Diagnostics.Stopwatch.StartNew();
        using var pix = ToPix(bgra, width, height);
        using var page = engine.Process(pix, mode);
        var text = page.GetText() ?? "";
        var blocks = ReadBlocks(page, requested.Length > 1);
        float? mean = blocks.Count == 0 ? null : page.GetMeanConfidence() * 100f;
        run.Stop();
        evictTimer = new Timer(_ => Evict(), null, idleEviction, Timeout.InfiniteTimeSpan);
        return new RecognitionResult(width, height, origin, languages, text, mean, blocks, [], load.Elapsed, run.Elapsed);
    }

    /// <summary>Copies BGRA pixels into a 32-bit Leptonica image (one word per pixel, red in the top byte).</summary>
    private static Tesseract.Pix ToPix(byte[] bgra, int width, int height)
    {
        var pix = Tesseract.Pix.Create(width, height, 32);
        try
        {
            var data = pix.GetData();
            var row = new int[data.WordsPerLine];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var i = (y * width + x) * 4;
                    row[x] = (bgra[i + 2] << 24) | (bgra[i + 1] << 16) | (bgra[i] << 8) | 0xFF;
                }
                Marshal.Copy(row, 0, data.Data + y * data.WordsPerLine * 4, data.WordsPerLine);
            }
            return pix;
        }
        catch { pix.Dispose(); throw; }
    }

    private static List<RecognizedBlock> ReadBlocks(Tesseract.Page page, bool several)
    {
        var blocks = new List<RecognizedBlock>();
        using var it = page.GetIterator();
        it.Begin();
        int blockId = 0, lineId = 0;
        List<RecognizedLine>? lines = null; List<RecognizedWord>? words = null;
        System.Windows.Int32Rect blockBounds = default, lineBounds = default;
        var paragraph = false;
        static System.Windows.Int32Rect Box(Tesseract.ResultIterator it, Tesseract.PageIteratorLevel level)
            => it.TryGetBoundingBox(level, out var r) ? new(r.X1, r.Y1, r.Width, r.Height) : default;
        void EndLine() { if (words is { Count: > 0 }) { lines!.Add(new(lineId++, string.Join(' ', words.Select(w => w.Text)), lineBounds, words, paragraph)); paragraph = false; } words = null; }
        void EndBlock() { EndLine(); if (lines is { Count: > 0 }) blocks.Add(new(blockId++, blocks.Count, blockBounds, lines)); lines = null; }
        do
        {
            if (it.IsAtBeginningOf(Tesseract.PageIteratorLevel.Block)) { EndBlock(); lines = []; blockBounds = Box(it, Tesseract.PageIteratorLevel.Block); }
            if (it.IsAtBeginningOf(Tesseract.PageIteratorLevel.TextLine)) { EndLine(); words = []; lineBounds = Box(it, Tesseract.PageIteratorLevel.TextLine); }
            if (it.IsAtBeginningOf(Tesseract.PageIteratorLevel.Para)) paragraph = true;

            var word = it.GetText(Tesseract.PageIteratorLevel.Word);
            if (string.IsNullOrWhiteSpace(word)) continue;
            lines ??= []; words ??= [];
            words.Add(new(word.Trim(), Box(it, Tesseract.PageIteratorLevel.Word), it.GetConfidence(Tesseract.PageIteratorLevel.Word), several ? it.GetWordRecognitionLanguage() : null));
        } while (it.Next(Tesseract.PageIteratorLevel.Word));
        EndBlock();
        return blocks;
    }

    private void Evict()
    {
        if (!busy.Wait(0)) return;
        try { engine?.Dispose(); engine = null; engineLanguages = null; }
        finally { busy.Release(); }
    }

    internal bool EngineLoaded => engine is not null;

    public void Dispose()
    {
        if (disposed) return;
        busy.Wait();
        try { disposed = true; evictTimer?.Dispose(); engine?.Dispose(); engine = null; }
        finally { busy.Release(); }
    }
}
