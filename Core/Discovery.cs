using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;

namespace GlideDesk;

public sealed record Nearby(string Name, string Address);
public sealed record Lan(IPAddress Local, IPAddress Mask)
{
    public IPAddress Broadcast => new(Local.GetAddressBytes().Zip(Mask.GetAddressBytes(), (a, m) => (byte)(a | ~m)).ToArray());
    public bool Contains(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var a = Local.GetAddressBytes(); var b = ip.GetAddressBytes(); var m = Mask.GetAddressBytes();
        for (int i = 0; i < 4; i++) if ((a[i] & m[i]) != (b[i] & m[i])) return false;
        return true;
    }
}

// Discovery carries only a name and a query nonce. It never grants access.
// Always connect to the responding address. No addresses in a reply are trusted.
public static class Discovery
{
    const string Query = "GlideDesk/1/find/", Reply = "GlideDesk/1/here/";
    public static Lan[] Networks() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Count)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork && u.PrefixLength is > 0 and <= 30)
        .Select(u => new Lan(u.Address, u.IPv4Mask)).Distinct().ToArray();

    public static async Task Respond(Lan lan, Func<bool> available, CancellationToken ct)
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Any, Wire.Port));

        var name = Wire.Name(Environment.MachineName);
        long window = 0;
        int count = 0;
        while (!ct.IsCancellationRequested)
        {
            var msg = await socket.ReceiveAsync(ct);
            if (!lan.Contains(msg.RemoteEndPoint.Address) || msg.Buffer.Length != 96) continue;
            var text = Encoding.ASCII.GetString(msg.Buffer);
            if (!text.StartsWith(Query, StringComparison.Ordinal)) continue;
            var nonce = text.Substring(Query.Length, 32);
            if (!nonce.All(char.IsAsciiHexDigit)) continue;
            if (Environment.TickCount64 - window > 1000) { window = Environment.TickCount64; count = 0; }
            if (++count > 24 || !available()) continue;
            var bytes = Encoding.ASCII.GetBytes(Reply + nonce + "/" + name);
            try { await socket.SendAsync(bytes, msg.RemoteEndPoint, ct); } catch (SocketException) { }
        }
    }
    public static async Task<Nearby[]> Find(CancellationToken ct, Lan[]? testNetworks = null)
    {
        var networks = testNetworks ?? Networks();
        var found = await Task.WhenAll(networks.Select(n => Probe(n, ct)));
        return found.SelectMany(x => x)
            .Where(p => testNetworks != null || !networks.Any(n => n.Local.ToString() == p.Address))
            .DistinctBy(p => p.Address).OrderBy(p => p.Name).ToArray();
    }
    static async Task<List<Nearby>> Probe(Lan lan, CancellationToken ct)
    {
        var result = new List<Nearby>();
        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var bytes = Encoding.ASCII.GetBytes((Query + nonce).PadRight(96));
        var prefix = Reply + nonce + "/";
        try
        {
            using var udp = new UdpClient(new IPEndPoint(lan.Local, 0)) { EnableBroadcast = true };
            var dest = new IPEndPoint(lan.Broadcast, Wire.Port);
            for (int attempt = 0; attempt < 2 && !ct.IsCancellationRequested; attempt++)
            {
                await udp.SendAsync(bytes, dest, ct);
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                wait.CancelAfter(675);
                try
                {
                    while (result.Count < 64 && !wait.IsCancellationRequested)
                    {
                        var reply = await udp.ReceiveAsync(wait.Token);
                        var ip = reply.RemoteEndPoint.Address;
                        if (!lan.Contains(ip) || reply.Buffer.Length > 96) continue;
                        var s = Encoding.ASCII.GetString(reply.Buffer);
                        if (!s.StartsWith(prefix, StringComparison.Ordinal)) continue;
                        var name = s[prefix.Length..];
                        if (Wire.Name(name) == name) result.Add(new(name, ip.ToString()));
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            }
        }
        catch (SocketException) { }
        return result;
    }
}
