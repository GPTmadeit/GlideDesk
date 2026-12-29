using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace GlideDesk;

public sealed record UpdateInfo(Version Version, string FileName, string Digest);
public static class Updates
{
    const string Source = "https://github.com/GPTmadeit/GlideDesk/releases/";
    const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEpj6eIou2tHa4hl3eoPBjGaLbJ5cLpnVi9rMgXzhLW9vrKMQVDLC4+UKzbr8QG8cgLIJdhIo45ACLlPbg8rCGjQ==";
    sealed record Envelope(byte[] Payload, byte[] Signature);
    sealed record Manifest(string Version, Dictionary<string, string> Hashes);
    public static Version Current => Version.Parse(typeof(Updates).Assembly.GetName().Version!.ToString(3));
    public static string PlatformFile
    {
        get
        {
            var arch = RuntimeInformation.ProcessArchitecture;
            if (OperatingSystem.IsMacOS() && arch == Architecture.Arm64) return "GlideDesk-osx-arm64.zip";
            if (arch != Architecture.X64) throw new PlatformNotSupportedException("No release for this processor.");
            if (OperatingSystem.IsWindows()) return "GlideDesk-win-x64.zip";
            return OperatingSystem.IsLinux() ? "GlideDesk-linux-x64.tar.gz" : "GlideDesk-osx-x64.zip";
        }
    }
    public static UpdateInfo Parse(byte[] bytes)
    {
        var signed = JsonSerializer.Deserialize<Envelope>(bytes) ?? throw new InvalidDataException();
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PublicKey), out _);
        if (!key.VerifyData(signed.Payload, signed.Signature, HashAlgorithmName.SHA256))
            throw new InvalidDataException("Update signature failed. Nothing was installed.");
        var manifest = JsonSerializer.Deserialize<Manifest>(signed.Payload) ?? throw new InvalidDataException();
        var version = Version.Parse(manifest.Version);
        if (version.ToString(3) != manifest.Version || !manifest.Hashes.TryGetValue(PlatformFile, out var hash) ||
            hash.Length != 64 || !hash.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Missing or invalid update metadata.");
        return new(version, PlatformFile, hash);
    }
    static async Task<byte[]> Download(string path, int max, CancellationToken ct)
    {
        using var http = new HttpClient { MaxResponseContentBufferSize = max, Timeout = TimeSpan.FromMinutes(3) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GlideDesk/" + Current);
        http.DefaultRequestHeaders.CacheControl = new() { NoCache = true };
        return await http.GetByteArrayAsync(Source + path, ct);
    }
    public static async Task<UpdateInfo> Check(CancellationToken ct = default)
        => Parse(await Download("latest/download/update.json", 32768, ct));
    public static async Task<byte[]> Fetch(UpdateInfo info, CancellationToken ct = default)
    {
        byte[] bytes = await Download($"download/v{info.Version}/{info.FileName}", 180 * 1024 * 1024, ct);
        Verify(bytes, info);
        return bytes;
    }
    public static void Verify(byte[] bytes, UpdateInfo info)
    {
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(info.Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Download did not match the signed release. Nothing was installed.");
    }
    // Never run a downloaded binary. Update only the current portable install,
    // keeping the existing version as a backup until the user next starts it.
    [DllImport("/usr/lib/libSystem.B.dylib", SetLastError = true)]
    static extern int renamex_np(string existing, string replacement, uint flags);
    public static string Install(UpdateInfo info, byte[] bytes)
    {
        if (info.Version <= Current) throw new InvalidOperationException("Already up to date.");
        Verify(bytes, info);
        string exe = Environment.ProcessPath ?? throw new IOException("No application path.");
        if (Path.GetFileNameWithoutExtension(exe) != "GlideDesk" || File.Exists(Path.Combine(AppContext.BaseDirectory, "GlideDesk.deps.json")))
            throw new IOException("Use the packaged build for updates.");
        bool mac = OperatingSystem.IsMacOS();
        string target = mac ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(exe)!, "../..")) : exe;
        if (mac && (!target.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ||
            Path.Combine(target, "Contents", "MacOS", "GlideDesk") != exe))
            throw new IOException("Move GlideDesk.app into Applications before updating.");
        var parent = Path.GetDirectoryName(target)!;
        var stage = Path.Combine(parent, "GlideDesk-" + info.Version + "-" + Guid.NewGuid().ToString("N")[..8]);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(stage);
        else Directory.CreateDirectory(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string fresh = Extract(bytes, stage);
        if (mac) return renamex_np(target, fresh, 2) == 0 ? exe : fresh;
        try
        {
            File.Replace(fresh, exe, Path.Combine(stage, Path.GetFileName(exe) + ".previous"));
            return exe;
        }
        catch (IOException) { return fresh; }
        catch (UnauthorizedAccessException) { return fresh; }
    }
    internal static string Extract(byte[] bytes, string stage)
    {
        using var stream = new MemoryStream(bytes, false);
        if (OperatingSystem.IsLinux())
        {
            using var gz = new GZipStream(stream, CompressionMode.Decompress);
            using var tar = new TarReader(gz);
            while (tar.GetNextEntry() is { } entry)
            {
                if (entry.Name != "GlideDesk/GlideDesk" || entry.EntryType != TarEntryType.RegularFile) continue;
                var path = Path.Combine(stage, "GlideDesk");
                entry.ExtractToFile(path, false);
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                return path;
            }
            throw new InvalidDataException("Missing application.");
        }
        using var zip = new ZipArchive(stream);
        if (OperatingSystem.IsWindows())
        {
            var path = Path.Combine(stage, "GlideDesk.exe");
            (zip.GetEntry("GlideDesk.exe") ?? throw new InvalidDataException()).ExtractToFile(path);
            return path;
        }
        foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("GlideDesk.app/", StringComparison.Ordinal)))
        {
            var dest = Path.GetFullPath(entry.FullName, stage);
            if (!dest.StartsWith(stage + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new InvalidDataException();
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest);
            if (((entry.ExternalAttributes >> 16) & 64) != 0)
                File.SetUnixFileMode(dest, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return Path.Combine(stage, "GlideDesk.app");
    }
}
