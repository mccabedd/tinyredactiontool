using System.IO;
using System.Text.RegularExpressions;

namespace TinyRedaction.Desktop.Translation;

// 3.6.0 (specs/03 M3): offline translation, the default. Uses installed OPUS-MT models only: a direct model, or through
// English when both halves are installed (shown as such). A pair with no model is unavailable: TRT says so and offers
// the download; it never switches to an online service. The source language must be chosen (or known from OCR):
// offline translation doesn't guess it. Loaded models are kept for a few minutes, then let go.
internal sealed class OfflineProvider(string root) : ITranslationProvider
{
    public string Id => ProviderIds.Offline;
    public string Name => ProviderIds.Name(Id);
    public bool UsesNetwork => false;
    public Uri? Endpoint => null;
    public void Dispose() { }

    /// <summary>The models a pair needs, in order: one direct, two through English, or none.</summary>
    public static IReadOnlyList<TranslationModel>? Route(string source, string target, Func<TranslationModel, bool> installed)
    {
        if (TranslationCatalog.Find(source, target) is { } direct && installed(direct)) return [direct];
        if (source != "en" && target != "en" && TranslationCatalog.Find(source, "en") is { } first && TranslationCatalog.Find("en", target) is { } second && installed(first) && installed(second)) return [first, second];
        return null;
    }
    /// <summary>Whether the catalogue has a way to do the pair at all (installed or not).</summary>
    public static bool Offered(string source, string target) => Route(source, target, _ => true) != null;

    public async Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken token)
    {
        if (request.Source == TranslationLanguages.Automatic) throw new TranslationException("Offline translation needs to know the language of the text. Choose it instead of Automatic.");
        var route = Route(request.Source, request.Target, m => ComponentStore.IsInstalled(root, m))
            ?? throw new TranslationException(Offered(request.Source, request.Target)
                ? $"The offline model for {TranslationLanguages.Name(request.Source)} to {TranslationLanguages.Name(request.Target)} isn't installed. Install it in Settings › Components."
                : $"Offline translation from {TranslationLanguages.Name(request.Source)} to {TranslationLanguages.Name(request.Target)} isn't available.");
        var translators = new List<MarianTranslator>();
        foreach (var model in route) translators.Add(await Task.Run(() => OfflineEngine.Get(root, model), token));
        return await Task.Run(() =>
        {
            var blocks = new List<TranslatedBlock>();
            foreach (var block in request.Blocks)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var text = block.Text;
                    foreach (var translator in translators) text = TranslateBlock(translator, text, token);
                    blocks.Add(new(block.Id, block.Text, text, BlockStatus.Translated));
                }
                catch (TranslationException ex) { blocks.Add(new(block.Id, block.Text, null, BlockStatus.Failed, ex.Message)); }
            }
            return new TranslationResult(blocks, null, Id);
        }, token);
    }
    private static readonly Regex SentenceEnd = new(@"(?<=[.!?…])\s+(?=\S)|(?<=[。！？])", RegexOptions.CultureInvariant);
    // Line by line (keeping the lines), sentence by sentence within a line, as the models were trained.
    internal static string TranslateBlock(MarianTranslator translator, string text, CancellationToken token) =>
        string.Join("\n", text.Split('\n').Select(line => string.IsNullOrWhiteSpace(line) ? line
            : string.Join(" ", SentenceEnd.Split(line.Trim()).Where(s => s.Length > 0).Select(s => translator.Translate(s, token)))));
}

// Loaded models, checked against their pinned hashes as they load, let go after five idle minutes.
internal static class OfflineEngine
{
    private static readonly Dictionary<string, (MarianTranslator Translator, DateTime Used)> loaded = [];
    private static readonly object gate = new();
    private static Timer? sweeper;
    public static TimeSpan Idle { get; set; } = TimeSpan.FromMinutes(5);
    public static MarianTranslator Get(string root, TranslationModel model)
    {
        var folder = ComponentStore.ModelFolder(root, model);
        var key = Path.GetFullPath(folder);
        lock (gate)
        {
            if (loaded.TryGetValue(key, out var entry)) { loaded[key] = (entry.Translator, DateTime.UtcNow); return entry.Translator; }
            try { ComponentInstaller.Verify(folder, model); }
            catch (IOException ex) { throw new TranslationException(ex.Message); }
            MarianTranslator translator;
            try { translator = new MarianTranslator(folder); }
            catch (InvalidDataException ex) { throw new TranslationException($"The {model.Title} model can't be used: {ex.Message}"); }
            loaded[key] = (translator, DateTime.UtcNow);
            sweeper ??= new Timer(_ => Sweep(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
            return translator;
        }
    }
    public static int LoadedCount { get { lock (gate) return loaded.Count; } }
    public static void Sweep(bool all = false)
    {
        lock (gate)
        {
            foreach (var key in loaded.Where(p => all || DateTime.UtcNow - p.Value.Used > Idle).Select(p => p.Key).ToList()) loaded.Remove(key);
            if (loaded.Count == 0) { sweeper?.Dispose(); sweeper = null; }
        }
    }
}
