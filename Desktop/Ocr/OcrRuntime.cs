// 3.6.0 (M1): the bundled OCR engine (Tesseract 5 through the charlesw .NET wrapper, Apache-2.0) and the
// 17 tessdata_fast language packs. Nothing here runs at startup: the first recognition verifies every
// file against the manifest compiled into TRT, keeps the files open so they cannot be swapped, loads the
// app-local Visual C++ runtime and the engine by full path, and only then hands the folder to the wrapper.
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace TinyRedaction.Desktop.Ocr;

internal static class OcrRuntime
{
    private static readonly object gate = new();
    private static readonly List<FileStream> leases = [];
    private static string? root;

    /// <summary>Load order matters: the runtime first, then Leptonica, then Tesseract, so each import is already resolved.</summary>
    private static readonly string[] LoadOrder = ["vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "leptonica-1.82.0.dll", "tesseract50.dll"];

    internal static string DefaultRoot => Path.Combine(AppContext.BaseDirectory, "ocr");

    /// <summary>The verified tessdata folder. Verifies and loads the engine on first use.</summary>
    internal static string EnsureLoaded(string? overrideRoot = null)
    {
        lock (gate)
        {
            if (root is not null) return Path.Combine(root, "tessdata");
            var folder = Path.GetFullPath(overrideRoot ?? DefaultRoot);
            using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("ocr-manifest.json") ?? throw new InvalidDataException("OCR manifest missing.");
            var manifest = JsonSerializer.Deserialize<Dictionary<string, string>>(resource) ?? throw new InvalidDataException("OCR manifest invalid.");
            if (!Directory.Exists(folder)) throw new InvalidDataException("The OCR engine is missing.");
            var actual = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(folder, p).Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!actual.SetEquals(manifest.Keys)) throw new InvalidDataException("Unexpected or missing OCR engine files. OCR blocked.");
            try
            {
                foreach (var (relative, hash) in manifest)
                {
                    var path = Path.GetFullPath(Path.Combine(folder, relative));
                    if (!path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Invalid OCR manifest path.");
                    var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); leases.Add(file);
                    if (!Convert.ToHexString(SHA256.HashData(file)).Equals(hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("OCR engine file hash mismatch. OCR blocked.");
                }
                foreach (var name in LoadOrder) NativeLibrary.Load(Path.Combine(folder, "x64", name));
                // The wrapper looks in <custom path>/x64 first; the modules are already loaded from there.
                Tesseract.TesseractEnviornment.CustomSearchPath = folder;
                root = folder;
                return Path.Combine(folder, "tessdata");
            }
            catch { foreach (var file in leases) file.Dispose(); leases.Clear(); throw; }
        }
    }

    internal static IReadOnlyList<string> InstalledLanguages(string? overrideRoot = null)
    {
        var data = Path.Combine(overrideRoot ?? root ?? DefaultRoot, "tessdata");
        return Directory.Exists(data) ? Directory.EnumerateFiles(data, "*.traineddata").Select(Path.GetFileNameWithoutExtension).OfType<string>().Order(StringComparer.Ordinal).ToArray() : [];
    }
}
