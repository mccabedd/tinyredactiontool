using System.Net.Http;
using TinyRedaction.Core;

namespace TinyRedaction.Desktop.Translation;

// 3.6.0 (specs/03 M3): the one way in to translation. It builds the provider the user chose (never another), asks policy
// and the user's network switch first, checks the request, sends it, and checks the answer against the request.
internal static class TranslationService
{
    internal static HttpMessageHandler? TestHandler { get; set; } // Checks: a fake server; never set in TRT itself.
    internal static Func<TimeSpan, CancellationToken, Task>? TestDelay { get; set; }

    /// <summary>The chosen provider with its settings and stored key. Throws a TranslationException for a provider that
    /// isn't set up (no endpoint, an unsafe address).</summary>
    public static ITranslationProvider Create(AppSettings settings)
    {
        var id = ProviderIds.All.Contains(settings.TranslationProvider) ? settings.TranslationProvider : ProviderIds.Offline;
        if (id == ProviderIds.Offline) return new OfflineProvider(ComponentStore.Resolve(settings.ComponentFolder).Path);
        var http = new SafeHttp(TestHandler == null ? null : new NonDisposingHandler(TestHandler)) { Delay = TestDelay ?? Task.Delay };
        return id switch
        {
            ProviderIds.GoogleFree => new GoogleFreeProvider(http),
            ProviderIds.GoogleCloud => new GoogleCloudProvider(http, CredentialStore.Load(id) ?? ""),
            ProviderIds.LibreTranslate => new LibreTranslateProvider(http, SafeHttp.CheckEndpoint(settings.LibreTranslateEndpoint, settings.TranslationAllowLoopbackHttp), CredentialStore.Load(id)),
            _ => new OpenAiProvider(http, SafeHttp.CheckEndpoint(settings.OpenAiEndpoint, settings.TranslationAllowLoopbackHttp), settings.OpenAiModel ?? "", CredentialStore.Load(id)),
        };
    }

    /// <summary>Translates, policy first. Throws UnauthorizedAccessException (policy or the network switch) or
    /// TranslationException (the request can't be sent; nothing was translated); otherwise the checked result, which may
    /// be partial: failed blocks keep their original text.</summary>
    public static async Task<TranslationResult> TranslateAsync(ManagedPolicy policy, AppSettings settings, ITranslationProvider provider, TranslationRequest request, CancellationToken token)
    {
        TranslationAuthorization.Demand(policy, settings, provider);
        TranslationRules.Validate(request);
        TranslationResult result;
        try { result = await provider.TranslateAsync(request, token); }
        catch (TranslationException ex) { return TranslationResult.AllFailed(request, provider.Id, ex.Message); }
        // 3.6.1 DEF-13: any other failure inside a provider (a reply it couldn't take apart, a damaged model file) is
        // reported the same controlled way, nothing translated and no tab opened. Its own message is not shown: it may
        // quote the reply, the text sent or a key.
        catch (Exception ex) when (ex is not OperationCanceledException and not UnauthorizedAccessException and not OutOfMemoryException)
        { return TranslationResult.AllFailed(request, provider.Id, Unexpected(provider.Name)); }
        return TranslationRules.Check(request, result);
    }
    internal static string Unexpected(string provider) => $"{provider} failed in a way TRT doesn't recognise, so nothing was translated. The details aren't shown, as they could include the reply or the text sent.";

    /// <summary>Settings › Translation › Test Connection: one fixed English phrase, no user text.</summary>
    public static async Task<string> TestAsync(ManagedPolicy policy, AppSettings settings, CancellationToken token)
    {
        var provider = Create(settings);
        var request = new TranslationRequest([new("test", "Good morning")], "en", settings.TranslationTarget == "en" ? "is" : settings.TranslationTarget);
        var result = await TranslateAsync(policy, settings, provider, request, token);
        var block = result.Blocks[0];
        return block.Status == BlockStatus.Translated ? $"{provider.Name} works: “Good morning” in {TranslationLanguages.Name(request.Target)} is “{block.Text}”." : $"{provider.Name} didn't work: {block.Error}";
    }

    // The shared fake handler must outlive each SafeHttp that uses it.
    private sealed class NonDisposingHandler(HttpMessageHandler inner) : DelegatingHandler(inner) { protected override void Dispose(bool disposing) { } }
}
