using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;

namespace TinyRedaction.Desktop.Translation;

// 3.6.0 (specs/03 M3, specs/04): every translation request goes through here. HTTPS with Windows' normal certificate
// checks (TRT never overrides them); plain HTTP only to this PC (loopback) and only when the user allowed it. No
// redirects at all, so text and keys never reach another host; no cookies, no stored credentials. Answers are read up
// to a limit; time limits, and retries only for a busy or failing service (408, 429, 5xx), at most a few, waiting as
// it asks (Retry-After) within a cap. A refused key or exhausted quota (401, 402, 403) is reported, never retried.
// Errors say what happened by status code only: never the text, the key or what the server said.
internal sealed class SafeHttp : IDisposable
{
    private readonly HttpClient client;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);
    public int MaxAttempts { get; init; } = 3;
    public TimeSpan MaxWait { get; init; } = TimeSpan.FromSeconds(30);
    // Checks shorten the waits.
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    public SafeHttp(HttpMessageHandler? handler = null)
    {
        client = new HttpClient(handler ?? CreateHandler(), disposeHandler: true) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("TinyRedactionTool");
    }
    internal static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false, UseCookies = false, Credentials = null, PreAuthenticate = false,
        AutomaticDecompression = DecompressionMethods.None, MaxConnectionsPerServer = 2,
        ConnectTimeout = TimeSpan.FromSeconds(20), MaxResponseHeadersLength = 64,
    };
    public void Dispose() => client.Dispose();

    /// <summary>An endpoint the user typed, made safe to send to: absolute HTTPS (or HTTP to this PC when allowed), no
    /// user name or password in it, no query or fragment. Throws with a plain reason otherwise.</summary>
    public static Uri CheckEndpoint(string? text, bool allowLoopbackHttp)
    {
        if (string.IsNullOrWhiteSpace(text) || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)) throw new TranslationException("Enter the server's address, starting https://.");
        if (uri.UserInfo.Length > 0) throw new TranslationException("The server's address can't hold a user name or password. Enter the key in its own box.");
        if (uri.Query.Length > 0 || uri.Fragment.Length > 0) throw new TranslationException("The server's address can't hold a query (?…) or fragment (#…).");
        if (uri.Scheme == Uri.UriSchemeHttps) return uri;
        if (uri.Scheme == Uri.UriSchemeHttp)
        {
            if (!IsLoopback(uri)) throw new TranslationException("TRT only sends text over HTTPS. Plain HTTP is allowed only to a server on this PC.");
            if (!allowLoopbackHttp) throw new TranslationException("Plain HTTP to a server on this PC is off. Turn it on in Settings › Translation, or use https://.");
            return uri;
        }
        throw new TranslationException("TRT only sends text over HTTPS.");
    }
    public static bool IsLoopback(Uri uri) => uri.IsLoopback || IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip);
    /// <summary>A base address with a path added ("https://host/v1" + "chat/completions").</summary>
    public static Uri Combine(Uri root, string path) => new(root.AbsoluteUri.TrimEnd('/') + "/" + path.TrimStart('/'));

    /// <summary>Sends the request (made afresh for each attempt) and returns the answer as text.</summary>
    public async Task<string> SendAsync(Func<HttpRequestMessage> make, int maxBytes, CancellationToken token)
    {
        for (var attempt = 1; ; attempt++)
        {
            TimeSpan? wait = null;
            using var request = make();
            if (request.RequestUri is not { } address || address.Scheme is not ("https" or "http")) throw new TranslationException("TRT only sends text over HTTPS.");
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(Timeout);
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                var code = (int)response.StatusCode;
                if (code is >= 300 and < 400) throw new TranslationException($"The translation service tried to send TRT to another address ({code}). TRT doesn't follow that, so nothing more was sent.");
                if (response.IsSuccessStatusCode) return await ReadAsync(response, maxBytes, limit.Token);
                if (code is 401 or 403) throw new TranslationException($"The translation service refused the key or the request ({code}). Check the key in Settings › Translation.");
                if (code == 402) throw new TranslationException("The translation service says payment or quota is needed (402). TRT won't retry.");
                if (code is not (408 or 429) && code < 500) throw new TranslationException($"The translation service couldn't handle the request ({code}).");
                if (attempt >= MaxAttempts) throw new TranslationException(code == 429 ? "The translation service is limiting requests (429). Try again later." : $"The translation service didn't answer properly ({code}). Try again later.", retry: true);
                wait = RetryAfter(response);
                if (wait > MaxWait) throw new TranslationException($"The translation service asks TRT to wait {Math.Ceiling(wait.Value.TotalMinutes)} minutes. Try again later.", retry: true);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                if (attempt >= MaxAttempts) throw new TranslationException("The translation service took too long to answer.", retry: true);
            }
            catch (HttpRequestException ex)
            {
                // Certificate problems, refused connections, unknown hosts: say which kind, never details.
                var kind = ex.InnerException is System.Security.Authentication.AuthenticationException ? "its security certificate isn't valid"
                    : ex.InnerException is SocketException ? "it couldn't be reached" : "the connection failed";
                if (ex.InnerException is System.Security.Authentication.AuthenticationException || attempt >= MaxAttempts) throw new TranslationException($"TRT couldn't use the translation service: {kind}.");
            }
            await Delay(wait ?? TimeSpan.FromSeconds(Math.Min(8, 1 << (attempt - 1))), token);
        }
    }
    private TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter is not { } after) return null;
        if (after.Delta is { } delta) return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        if (after.Date is { } date) { var d = date - DateTimeOffset.UtcNow; return d < TimeSpan.Zero ? TimeSpan.Zero : d; }
        return null;
    }
    private static async Task<string> ReadAsync(HttpResponseMessage response, int maxBytes, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength > maxBytes) throw new TranslationException("The translation service's answer was too large, so TRT ignored it.");
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var memory = new MemoryStream();
        var buffer = new byte[16384]; int read;
        while ((read = await stream.ReadAsync(buffer, token)) > 0)
        {
            if (memory.Length + read > maxBytes) throw new TranslationException("The translation service's answer was too large, so TRT ignored it.");
            memory.Write(buffer, 0, read);
        }
        try { return TranslationText.Utf8.GetString(memory.GetBuffer(), 0, (int)memory.Length); }
        catch (DecoderFallbackException) { throw new TranslationException("The translation service's answer wasn't text TRT could read."); }
    }
    public static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");
}
