using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Net.NetworkInformation;

namespace GlideDesk;

// Hosting is always the role of this computer. Trust in one direction
// never gives the other desktop permission to control this one.
public sealed record SavedPeer(string Pin, string Name, string Address, bool Hosting, Edge Side);
public sealed record Profile(SavedPeer[] Devices, bool Hosting = true, string? LastHost = null,
    string? Adapter = null, bool Resume = false, bool Launch = true);

public sealed class PairStore
{
    readonly object gate = new();
    readonly string folder;
    readonly string settings;
    Profile profile;
    public Profile Current { get { lock (gate) return profile; } }
    public PairStore(string folder)
    {
        this.folder = folder;
        settings = Path.Combine(folder, "devices.json");
        profile = new([]);
        if (!File.Exists(settings)) return;
        var state = JsonSerializer.Deserialize<Profile>(File.ReadAllBytes(settings));
        if (state?.Devices == null || state.Devices.Any(p => p.Pin.Length != 64 || !p.Pin.All(char.IsAsciiHexDigit) ||
            !Enum.IsDefined(p.Side) || !System.Net.IPAddress.TryParse(p.Address, out _)))
            throw new InvalidDataException("Invalid saved computers.");
        profile = state;
    }
    const UnixFileMode Owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    void Write(string path, byte[] data, bool replace)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
        else
        {
            Directory.CreateDirectory(folder, Owner | UnixFileMode.UserExecute);
            File.SetUnixFileMode(folder, Owner | UnixFileMode.UserExecute);
        }
        var tmp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = Owner;
            using (var f = new FileStream(tmp, options)) { f.Write(data); f.Flush(true); }
            File.Move(tmp, path, replace);
        }
        finally { File.Delete(tmp); }
    }
    string PermissionFile(bool host) => Path.Combine(folder, host ? "capture.token" : "remote.token");
    internal string? PortalToken(bool host)
    {
        string path = PermissionFile(host);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }
    internal void SavePortalToken(bool host, string token) => Write(PermissionFile(host), System.Text.Encoding.UTF8.GetBytes(token), true);
    public X509Certificate2 Identity()
    {
        lock (gate)
        {
            var file = Path.Combine(folder, "identity.bin");
            if (!File.Exists(file))
            {
                if (profile.Devices.Length != 0)
                    throw new IOException("The local identity is missing. Forget previous pairings and pair again.");
                byte[] raw = Wire.CreateIdentity();
                try
                {
                    Write(file, OperatingSystem.IsWindows() ? ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser) : raw, false);
                }
                finally { CryptographicOperations.ZeroMemory(raw); }
            }
            if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(file) & ~Owner) != 0)
                throw new IOException("The local identity needs owner-only permissions.");
            byte[] key = File.ReadAllBytes(file);
            if (OperatingSystem.IsWindows()) key = ProtectedData.Unprotect(key, null, DataProtectionScope.CurrentUser);
            try { return X509CertificateLoader.LoadPkcs12(key, null); }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
    }
    public static string? Adapter(string address) => NetworkInterface.GetAllNetworkInterfaces()
        .FirstOrDefault(n => n.GetIPProperties().UnicastAddresses.Any(u => u.Address.ToString() == address))?.Id;

    public SavedPeer? Get(string pin, bool hosting) => Current.Devices.FirstOrDefault(p => p.Hosting == hosting && p.Pin == pin);
    void Change(Func<Profile, Profile> update)
    {
        lock (gate)
        {
            var state = update(profile);
            Write(settings, JsonSerializer.SerializeToUtf8Bytes(state), true);
            profile = state;
        }
    }
    public void Remember(SavedPeer device, string? adapter, bool? launch)
    {
        Change(p => p with
        {
            Devices = [.. p.Devices.Where(x => x.Pin != device.Pin || x.Hosting != device.Hosting), device],
            Hosting = device.Hosting,
            Adapter = device.Hosting ? adapter : p.Adapter,
            LastHost = device.Hosting ? p.LastHost : device.Pin,
            Resume = true,
            Launch = launch ?? p.Launch
        });
    }
    public void Layout(Dictionary<Edge, Peer> layout)
    {
        var byPin = layout.ToDictionary(x => x.Value.Pin, x => x.Key);
        Change(p => p with { Devices = p.Devices.Select(x => x.Hosting && byPin.TryGetValue(x.Pin, out var side) ? x with { Side = side } : x).ToArray() });
    }
    public void SetLaunch(bool on) => Change(p => p with { Launch = on });
    public void Suspend() => Change(p => p with { Resume = false });
    public void Forget(SavedPeer device)
    {
        Change(p =>
        {
            var keep = p.Devices.Where(x => x.Pin != device.Pin || x.Hosting != device.Hosting).ToArray();
            return p with { Devices = keep, Resume = p.Resume && keep.Any(x => x.Hosting == p.Hosting && (p.Hosting || x.Pin == p.LastHost)) };
        });
    }
}
