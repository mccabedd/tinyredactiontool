using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace TinyRedaction.Desktop.Translation;

// 3.6.0 (specs/04): API keys for translation services, protected by Windows (DPAPI, this Windows user only) in
// %LocalAppData%\TinyRedactionTool\credentials, one file per service. Never in settings.json (which travels with a
// portable copy), exported settings, projects or logs; copied to another user or PC the file is useless. A saved key is
// never shown again: Settings can only replace or remove it.
internal static class CredentialStore
{
    internal static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TinyRedactionTool", "credentials");
    private static string FileFor(string provider) => ProviderIds.All.Contains(provider) ? Path.Combine(Folder, provider + ".key") : throw new ArgumentException("Unknown provider.");
    private static byte[] Entropy(string provider) => Encoding.UTF8.GetBytes("TinyRedactionTool translation key: " + provider);

    public static bool Has(string provider) => File.Exists(FileFor(provider));
    public static void Save(string provider, string secret)
    {
        secret = secret.Trim();
        if (secret.Length is 0 or > 4096 || secret.Any(char.IsControl)) throw new TranslationException("That doesn't look like a key.");
        Directory.CreateDirectory(Folder);
        var plain = Encoding.UTF8.GetBytes(secret);
        try
        {
            var sealedBytes = Protect(plain, Entropy(provider));
            var temp = FileFor(provider) + ".new";
            File.WriteAllBytes(temp, sealedBytes);
            File.Move(temp, FileFor(provider), true);
        }
        finally { Array.Clear(plain); }
    }
    public static string? Load(string provider)
    {
        var path = FileFor(provider);
        if (!File.Exists(path)) return null;
        try
        {
            var plain = Unprotect(File.ReadAllBytes(path), Entropy(provider));
            try { return Encoding.UTF8.GetString(plain); } finally { Array.Clear(plain); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicFailure) { return null; }
    }
    public static void Remove(string provider) { var path = FileFor(provider); if (File.Exists(path)) File.Delete(path); }

    internal sealed class CryptographicFailure() : Exception("Windows couldn't unlock the saved key.");
    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Size; public IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError = true)] private static extern bool CryptProtectData(ref Blob input, string? description, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true)] private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
    private const int UiForbidden = 0x1;
    internal static byte[] Protect(byte[] data, byte[] entropy) => Run(data, entropy, true);
    internal static byte[] Unprotect(byte[] data, byte[] entropy) => Run(data, entropy, false);
    private static byte[] Run(byte[] data, byte[] entropy, bool protect)
    {
        var input = GCHandle.Alloc(data, GCHandleType.Pinned); var extra = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        try
        {
            var inBlob = new Blob { Size = data.Length, Data = input.AddrOfPinnedObject() };
            var entropyBlob = new Blob { Size = entropy.Length, Data = extra.AddrOfPinnedObject() };
            var ok = protect ? CryptProtectData(ref inBlob, "TRT", ref entropyBlob, IntPtr.Zero, IntPtr.Zero, UiForbidden, out var output)
                             : CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output);
            if (!ok) throw new CryptographicFailure();
            try { var result = new byte[output.Size]; Marshal.Copy(output.Data, result, 0, output.Size); return result; }
            finally { if (!protect) ZeroMemory(output.Data, output.Size); LocalFree(output.Data); }
        }
        finally { input.Free(); extra.Free(); }
    }
    private static void ZeroMemory(IntPtr data, int size) { for (var i = 0; i < size; i++) Marshal.WriteByte(data, i, 0); }
}
