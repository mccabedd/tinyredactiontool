using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using TinyRedaction.Core;

namespace TinyRedaction.Desktop.Translation;

// 3.6.0 (specs/03 M3, specs/04): optional components. Offline translation models are OPUS-MT (Helsinki-NLP, Apache-2.0),
// listed in a catalogue built into TRT (dependencies/translation-catalog.json, made by tools/Make-TranslationCatalog.py):
// each file's address pinned to a commit, its size and SHA-256. TRT downloads one only when the user asks (and policy
// allows), from Hugging Face over HTTPS, checks size and hash as it goes, and puts it in place in one step, keeping the
// earlier copy until the new one is in. Nothing is ever run from a component: models are data, read by TRT's own code.
internal sealed record ComponentFile(string Name, string Url, string Sha256, long Size);
internal sealed record TranslationModel(string Id, string Source, string Target, string Repository, string Revision, string Licence, IReadOnlyList<ComponentFile> Files, long Size)
{
    public string Title => $"{TranslationLanguages.Name(Source)} to {TranslationLanguages.Name(Target)}";
}

internal static class TranslationCatalog
{
    private static readonly Regex FileName = new(@"\A[a-z0-9][a-z0-9._-]{0,63}\z");
    private static readonly Lazy<IReadOnlyList<TranslationModel>> models = new(() => Parse(ReadEmbedded()));
    public static IReadOnlyList<TranslationModel> Models => models.Value;
    public static TranslationModel? Find(string source, string target) => Models.FirstOrDefault(m => m.Source == source && m.Target == target);
    private static string ReadEmbedded()
    {
        using var stream = typeof(TranslationCatalog).Assembly.GetManifestResourceStream("translation-catalog.json") ?? throw new InvalidDataException("The translation catalogue is missing.");
        using var reader = new StreamReader(stream); return reader.ReadToEnd();
    }
    internal static IReadOnlyList<TranslationModel> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.GetProperty("version").GetInt32() != 1) throw new InvalidDataException("Unknown translation catalogue.");
        var list = new List<TranslationModel>();
        foreach (var m in doc.RootElement.GetProperty("models").EnumerateArray())
        {
            var files = m.GetProperty("files").EnumerateArray().Select(f => new ComponentFile(f.GetProperty("name").GetString()!, f.GetProperty("url").GetString()!, f.GetProperty("sha256").GetString()!, f.GetProperty("size").GetInt64())).ToList();
            var model = new TranslationModel(m.GetProperty("id").GetString()!, m.GetProperty("source").GetString()!, m.GetProperty("target").GetString()!, m.GetProperty("repository").GetString()!,
                m.GetProperty("revision").GetString()!, m.GetProperty("licence").GetString()!, files, m.GetProperty("size").GetInt64());
            if (!FileName.IsMatch(model.Id) || !TranslationLanguages.IsTarget(model.Source) || !TranslationLanguages.IsTarget(model.Target) || files.Count != 5 ||
                files.Any(f => !FileName.IsMatch(f.Name) || f.Sha256.Length != 64 || !f.Sha256.All(Uri.IsHexDigit) || f.Size is <= 0 or > 1L << 30) ||
                !files.Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal).SequenceEqual(["config.json", "model.safetensors", "source.spm", "target.spm", "vocab.json"]) ||
                files.Sum(f => f.Size) != model.Size)
                throw new InvalidDataException("The translation catalogue has an invalid entry.");
            foreach (var f in files) ComponentInstaller.CheckAddress(new Uri(f.Url));
            list.Add(model);
        }
        return list;
    }
}

// Where components live (specs/03): a "components" folder beside a portable TRT when it can be written, otherwise
// %LocalAppData%\TinyRedactionTool\components, or a local folder the user chose. Never a network share, mapped drive or
// a folder that is a link (reparse point): those are refused, not quietly used.
internal static class ComponentStore
{
    internal static string? PortableOverride { get; set; } // Checks.
    internal static string AppDataRoot { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TinyRedactionTool", "components");
    public sealed record Location(string Path, string Kind, string? Problem);

    public static Location Resolve(string? custom)
    {
        if (!string.IsNullOrWhiteSpace(custom))
        {
            var problem = Unsuitable(custom);
            return new(SafeFull(custom), "Your Folder", problem);
        }
        var portable = PortableOverride ?? Path.Combine(AppSettings.ProgramFolder, "components");
        if (Unsuitable(portable) == null && Writable(portable)) return new(Path.GetFullPath(portable), "Beside TRT (Portable)", null);
        return new(AppDataRoot, "Your Windows Profile (Local AppData)", Unsuitable(AppDataRoot));
    }
    private static string SafeFull(string path) { try { return Path.GetFullPath(path); } catch (Exception) { return path; } }
    /// <summary>Why a folder can't hold components, or null when it can.</summary>
    public static string? Unsuitable(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path)) return "Choose a full folder path on this PC (for example C:\\TRT Components).";
            var full = Path.GetFullPath(path);
            if (ManagedPolicy.IsNetwork(full)) return "TRT keeps components only on this PC, not on a network share or mapped drive.";
            for (var dir = new DirectoryInfo(full); dir != null; dir = dir.Parent)
                if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0) return "TRT doesn't keep components in a folder that is a link to somewhere else.";
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException or System.Security.SecurityException)
        { return "That folder can't be used."; }
    }
    private static bool Writable(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            using (new FileStream(Path.Combine(folder, ".trt-probe-" + Guid.NewGuid().ToString("N")), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
    public static string ModelFolder(string root, TranslationModel model) => Path.Combine(root, "translation", model.Id);
    /// <summary>All the model's files are there at their exact sizes (their hashes are checked again when loaded).</summary>
    public static bool IsInstalled(string root, TranslationModel model)
    {
        var folder = ModelFolder(root, model);
        return model.Files.All(f => new FileInfo(Path.Combine(folder, f.Name)) is { Exists: true } info && info.Length == f.Size && (info.Attributes & FileAttributes.ReparsePoint) == 0);
    }
    public static void Remove(string root, TranslationModel model)
    {
        var folder = ModelFolder(root, model);
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
    }
    /// <summary>After an interrupted install: staging folders are deleted; an earlier copy set aside is put back if the
    /// new one never arrived.</summary>
    public static void CleanUp(string root)
    {
        var parent = Path.Combine(root, "translation");
        if (!Directory.Exists(parent)) return;
        foreach (var dir in Directory.GetDirectories(parent))
        {
            var name = Path.GetFileName(dir);
            try
            {
                if (name.StartsWith(".staging-", StringComparison.Ordinal)) Directory.Delete(dir, true);
                else if (name.StartsWith(".old-", StringComparison.Ordinal))
                {
                    var id = name[5..^33];
                    var final = Path.Combine(parent, id);
                    if (!Directory.Exists(final) && TranslationCatalog.Models.Any(m => m.Id == id)) Directory.Move(dir, final); else Directory.Delete(dir, true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) { }
        }
    }
}

internal sealed class ComponentInstaller(HttpMessageHandler? handler = null)
{
    internal sealed class InstallRefused(string message) : IOException(message);
    private const int MaxRedirects = 5;

    // Hugging Face and its download hosts (it sends large files to *.hf.co); HTTPS on the usual port only.
    internal static void CheckAddress(Uri address)
    {
        var host = address.IdnHost.ToLowerInvariant();
        if (address.Scheme != Uri.UriSchemeHttps || !address.IsDefaultPort) throw new InstallRefused("TRT only downloads components over HTTPS, so nothing was downloaded.");
        if (!(host == "huggingface.co" || host.EndsWith(".huggingface.co", StringComparison.Ordinal) || host.EndsWith(".hf.co", StringComparison.Ordinal)))
            throw new InstallRefused($"TRT only downloads translation models from Hugging Face. It was sent to {address.Host}, so nothing was downloaded.");
    }

    /// <summary>Downloads and installs the model into root. Policy is checked first; any failure leaves the earlier
    /// copy (if any) as it was and no partial files.</summary>
    public async Task InstallAsync(string root, TranslationModel model, ManagedPolicy policy, IProgress<double>? progress, CancellationToken token)
    {
        TranslationAuthorization.DemandDownload(policy);
        if (ComponentStore.Unsuitable(root) is { } problem) throw new InstallRefused(problem);
        var parent = Path.Combine(root, "translation");
        Directory.CreateDirectory(parent);
        ComponentStore.CleanUp(root);
        var staging = Path.Combine(parent, ".staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            using var client = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.None }, disposeHandler: handler == null)
            { Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("TinyRedactionTool");
            long done = 0;
            foreach (var file in model.Files)
            {
                await DownloadAsync(client, file, Path.Combine(staging, file.Name), bytes => progress?.Report((done + bytes) / (double)model.Size), token);
                done += file.Size;
            }
            token.ThrowIfCancellationRequested();
            var final = ComponentStore.ModelFolder(root, model);
            var old = Path.Combine(parent, ".old-" + model.Id + "-" + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(final)) Directory.Move(final, old);
            try { Directory.Move(staging, final); }
            catch { if (Directory.Exists(old)) Directory.Move(old, final); throw; }
            if (Directory.Exists(old)) try { Directory.Delete(old, true); } catch (IOException) { }
        }
        finally { if (Directory.Exists(staging)) try { Directory.Delete(staging, true); } catch (IOException) { } }
    }
    private static async Task DownloadAsync(HttpClient client, ComponentFile file, string destination, Action<long> progress, CancellationToken token)
    {
        var address = new Uri(file.Url);
        for (var hop = 0; ; hop++)
        {
            CheckAddress(address);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(30));
            using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, address), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
            {
                if (hop >= MaxRedirects) throw new InstallRefused("The download was sent round too many addresses, so it stopped.");
                address = next.IsAbsoluteUri ? next : new Uri(address, next);
                continue;
            }
            if (!response.IsSuccessStatusCode) throw new InstallRefused($"Hugging Face answered {(int)response.StatusCode}. Try again later.");
            if (response.Content.Headers.ContentLength is { } announced && announced != file.Size) throw new InstallRefused($"{file.Name} isn't the size TRT expects, so it was deleted.");
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, true);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1 << 16]; long total = 0; int read;
            while ((read = await input.ReadAsync(buffer, timeout.Token)) > 0)
            {
                total += read;
                if (total > file.Size) throw new InstallRefused($"{file.Name} is larger than TRT expects, so it was deleted.");
                hash.AppendData(buffer, 0, read); await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
                progress(total);
            }
            if (total != file.Size) throw new InstallRefused($"The download of {file.Name} stopped early. Try again.");
            if (!string.Equals(Convert.ToHexString(hash.GetHashAndReset()), file.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InstallRefused($"{file.Name} doesn't match its pinned SHA-256, so it was deleted.");
            return;
        }
    }
    /// <summary>Checks every file of an installed model against the catalogue's SHA-256 (before it is loaded).</summary>
    public static void Verify(string folder, TranslationModel model)
    {
        foreach (var f in model.Files)
        {
            var path = Path.Combine(folder, f.Name);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != f.Size || (info.Attributes & FileAttributes.ReparsePoint) != 0) throw new InstallRefused($"The {model.Title} model is incomplete. Install it again in Settings › Components.");
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(stream)), f.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InstallRefused($"The {model.Title} model has been changed or damaged. Install it again in Settings › Components.");
        }
    }
}
