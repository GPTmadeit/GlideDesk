using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace GlideDesk;

public sealed class Session(bool host, Options options, Func<Request, CancellationToken, Task<bool>> approve,
    Func<Task<string?>> readText, Func<string, Task> writeText, Func<IDevice>? factory = null, PairStore? store = null)
{
    Edge? nextEdge;
    public Edge? NextEdge { get { lock (gate) return nextEdge; } set { lock (gate) nextEdge = value; } }
    readonly CancellationTokenSource stop = new();
    readonly object gate = new();
    readonly Dictionary<Edge, Peer> peers = [];
    readonly SemaphoreSlim requests = new(1);
    volatile Peer? focus;
    public Peer? Focus => focus;
    public volatile string Status = "Starting…";
    public volatile string Notice = "";
    public bool Running => !stop.IsCancellationRequested;
    public static IPAddress[] Addresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Count)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(u => u.Address))
        .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !a.ToString().StartsWith("169.254."))
        .Distinct().ToArray();
    public Dictionary<Edge, Peer> Snapshot() { lock (gate) return new(peers); }
    Peer? At(Edge edge) { lock (gate) return peers.GetValueOrDefault(edge); }
    public void Reposition(Peer p, Edge to)
    {
        lock (gate)
        {
            if (focus != null || !peers.ContainsValue(p)) return;
            var from = peers.First(kv => kv.Value == p).Key;
            if (peers.TryGetValue(to, out var swap)) peers[from] = swap;
            else peers.Remove(from);
            peers[to] = p;
            try { store?.Layout(peers); } catch (IOException) { Notice = "Could not save the new layout."; }
        }
    }
    readonly HashSet<string> blocked = [];
    volatile SavedPeer? reconnect;
    string? adapter;
    public void Disconnect(Peer peer)
    {
        lock (gate) blocked.Add(peer.Pin);
        peer.Close();
    }
    public void Forget(SavedPeer peer)
    {
        lock (gate)
        {
            store?.Forget(peer);
            if (peer.Hosting != host) return;
            foreach (var p in peers.Values.Where(x => x.Pin == peer.Pin)) p.Close();
            if (!host && reconnect?.Pin == peer.Pin) Stop();
        }
    }
    public void Stop() => stop.Cancel();
    public void SetSharing(bool on)
    {
        options.Clipboard = on;
        foreach (var p in Snapshot().Values) p.Send(new(Op.Share, on ? 1 : 0));
    }
    async Task SendClipboard(Peer p)
    {
        if (!options.Clipboard || !p.Share || !p.Alive) return;
        try
        {
            var text = await readText();
            if (options.Clipboard && p.Share && p.Alive && !string.IsNullOrEmpty(text)
                && Encoding.UTF8.GetByteCount(text) <= Wire.MaxText)
                p.Send(new(Op.Text, Text: text));
        }
        catch { Notice = "Could not read the text clipboard."; }
    }
    async Task ReceiveClipboard(Peer p, string? t)
    {
        if (!options.Clipboard || !p.Share || !p.Alive || string.IsNullOrEmpty(t)) return;
        try { await writeText(t); } catch { Notice = "Could not update the text clipboard."; }
    }
    public async Task Run(string address, bool restore = false)
    {
        try
        {
            bool wayland = factory == null && WaylandDevice.IsWayland;
            if (wayland) Status = "Waiting for Wayland permission";
            using var device = factory != null ? factory() : OperatingSystem.IsWindows() ? new WindowsDevice() :
                wayland ? await WaylandDevice.Open(host, store, stop.Token) :
                OperatingSystem.IsLinux() ? new X11Device() : (IDevice)new MacDevice();
            using var revocation = device is WaylandDevice wl ? wl.Closed.Register(() =>
            {
                Notice = "Wayland permission ended. Start a new session to resume.";
                Stop();
            }) : default;
            using var certificate = store?.Identity() ?? Wire.Identity();
            var saved = store?.Current;
            if (restore && (saved == null || !saved.Resume || saved.Hosting != host))
                throw new InvalidOperationException("The previous session was stopped.");
            stop.Token.ThrowIfCancellationRequested();
            if (host)
            {
                adapter = restore ? saved!.Adapter : PairStore.Adapter(address);
                while (Running)
                {
                    var selected = adapter == null ? address : HostAddress();
                    if (selected == null)
                    {
                        Status = "Waiting for network";
                        await Task.Delay(2500, stop.Token); continue;
                    }
                    try { await Serve(device, certificate, IPAddress.Parse(selected)); }
                    catch (SocketException) when (Running && restore)
                    {
                        Status = "Waiting for host address";
                        await Task.Delay(3000, stop.Token);
                    }
                }
            }
            else
            {
                if (restore)
                    reconnect = store!.Get(saved!.LastHost ?? "", false) ?? throw new IOException("The host is no longer paired.");
                await Join(device, certificate, address);
            }
        }
        catch (Exception ex) when (!Running) { _ = ex; }
        catch (OperationCanceledException) { Notice = "Connection or approval timed out."; }
        catch (EndOfStreamException) { Notice = "The other computer closed the connection."; }
        catch (Exception ex) { Notice = ex.Message; }
        finally { Stop(); Status = "Stopped"; }
    }
    string? HostAddress() => NetworkInterface.GetAllNetworkInterfaces()
        .FirstOrDefault(n => n.Id == adapter && n.OperationalStatus == OperationalStatus.Up)?
        .GetIPProperties().UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();

    async Task Join(IDevice device, X509Certificate2 identity, string address)
    {
        int retry = 0;
        while (Running)
        {
            var saved = reconnect;
            var addresses = new List<string> { saved?.Address ?? address };
            if (saved != null)
            {
                if (store?.Get(saved.Pin, false) == null) return;
                Status = "Reconnecting to " + saved.Name + "…";
                if (retry > 0)
                {
                    var found = await Discovery.Find(stop.Token);
                    addresses.InsertRange(0, found.Where(x => x.Name == saved.Name).Select(x => x.Address));
                }
            }
            else Status = "Connecting…";
            foreach (var ip in addresses.Distinct().Take(6))
            {
                if (!Running) return;
                try
                {
                    using var socket = new TcpClient(AddressFamily.InterNetwork);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    timeout.CancelAfter(saved == null ? 8000 : 3000);
                    await socket.ConnectAsync(ip, Wire.Port, timeout.Token);
                    await Connect(socket, device, identity, saved?.Pin);
                    retry = 0; break;
                }
                catch (Exception ex) when (reconnect != null && Running && ex is IOException or SocketException
                    or System.Security.Authentication.AuthenticationException or OperationCanceledException)
                {
                    if (saved == null) break;
                }
            }
            if (reconnect == null || !Running) return;
            Status = "Waiting for " + reconnect.Name;
            await Task.Delay(Math.Min(12, 1 << Math.Min(retry++, 4)) * 1000, stop.Token);
        }
    }
    async Task Serve(IDevice device, X509Certificate2 certificate, IPAddress ip)
    {
        var router = new Router(device, options, At, p =>
        {
            focus = p as Peer;
            if (p is Peer target) _ = Task.Run(() => SendClipboard(target));
        });
        var server = new TcpListener(ip, Wire.Port);
        server.Start(8);
        using var life = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        async Task MonitorAdapter()
        {
            try
            {
                while (adapter != null && !life.IsCancellationRequested)
                {
                    await Task.Delay(3000, life.Token);
                    if (HostAddress() != ip.ToString()) { life.Cancel(); break; }
                }
            }
            catch (OperationCanceledException) { }
            catch (NetworkInformationException) { life.Cancel(); }
        }
        var monitor = MonitorAdapter();
        var advertise = Advertise();
        async Task Advertise()
        {
            try
            {
                var lan = Discovery.Networks().FirstOrDefault(n => n.Local.Equals(ip));
                if (lan != null) await Discovery.Respond(lan, () => Running && Snapshot().Count < 4, life.Token);
            }
            catch (OperationCanceledException) { }
            catch { if (Running) Notice = "Discovery unavailable. Other computers can still enter your IP manually."; }
        }
        var input = Task.Factory.StartNew(() =>
        {
            try { device.Run(router, life.Token); }
            catch (Exception ex) { Notice = ex.Message; Stop(); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var jobs = new List<Task>();
        Status = "Listening on " + ip;
        try
        {
            while (Running)
            {
                var tcp = await server.AcceptTcpClientAsync(life.Token);
                jobs.RemoveAll(j => j.IsCompleted);
                if (jobs.Count >= 6 || Snapshot().Count >= 4) { tcp.Dispose(); continue; }
                jobs.Add(Handle(tcp));
            }
        }
        catch (OperationCanceledException) when (life.IsCancellationRequested) { }
        finally
        {
            server.Stop(); life.Cancel(); await input; await advertise; await monitor; await Task.WhenAll(jobs);
        }
        async Task Handle(TcpClient tcp)
        {
            using (tcp)
                try { await Connect(tcp, device, certificate, null, life.Token); }
                catch (OperationCanceledException) { }
                catch (EndOfStreamException) { }
                catch (IOException) { }
                catch (Exception ex) { if (Running) Notice = ex.Message; }
        }
    }
    async Task Connect(TcpClient socket, IDevice device, X509Certificate2 identity, string? expected, CancellationToken serving = default)
    {
        socket.NoDelay = true;
        var address = ((IPEndPoint)socket.Client.RemoteEndPoint!).Address.ToString();
        using var stream = new SslStream(socket.GetStream());
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(serving, stop.Token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(connection.Token);
        timeout.CancelAfter(12000);
        var ct = timeout.Token;
        var code = await Wire.Authenticate(stream, host, identity, ct);
        var pin = stream.RemoteCertificate!.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);
        if (expected != null && expected != pin) throw new IOException("Unexpected host identity.");
        var b = device.Bounds;
        await Wire.Write(stream, new(Op.Hello, b.Width, b.Height, "GD2/" + Wire.Name(Environment.MachineName)), ct);
        var hello = await Wire.Read(stream, ct);
        var remote = new ScreenRect(0, 0, hello.A, hello.B);
        if (hello.Op != Op.Hello || !remote.Valid || hello.Text?.StartsWith("GD2/") != true)
            throw new IOException("Install GlideDesk 0.2 or newer on both computers.");
        string name = Wire.Name(hello.Text[4..]);
        var trusted = store?.Get(pin, host);
        lock (gate)
        {
            if (blocked.Contains(pin) || peers.Values.Any(p => p.Pin == pin)) throw new IOException("Connection unavailable.");
        }
        await Wire.Write(stream, new(Op.Trust, trusted != null ? 1 : 0, expected == null ? 0 : 1), ct);
        var offer = await Wire.Read(stream, ct);
        if (offer.Op != Op.Trust) throw new IOException("Pairing protocol mismatch.");
        bool automatic = trusted != null && offer.A == 1;
        if (!automatic && (expected != null || offer.B == 1))
            throw new IOException("Pair this computer again to enable reconnect.");
        if (!automatic && !await requests.WaitAsync(0, ct)) throw new IOException("Finish the current request first.");
        using var p = new Peer(name, address, remote, stream, connection.Token) { Pin = pin };
        var request = new Request(name, address, code, host) { Remember = store != null, Launch = store?.Current.Launch ?? false };
        try
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            var remoteApproval = Wire.Read(stream, ct);
            bool remember;
            try
            {
                if (!automatic)
                {
                    if (!host) Status = "Compare the pairing codes";
                    var localApproval = approve(request, ct);
                    if (await Task.WhenAny(remoteApproval, localApproval) == remoteApproval) await remoteApproval;
                    if (!await localApproval.WaitAsync(ct)) throw new IOException("Pairing declined.");
                    if (!host) Status = "Waiting for the other computer";
                }
                await Wire.Write(stream, new(Op.Accept, request.Remember ? 1 : 0), ct);
                var response = await remoteApproval;
                if (response.Op != Op.Accept) throw new IOException("Pairing declined.");
                remember = request.Remember && response.A == 1;
            }
            finally
            {
                timeout.Cancel();
                try { await remoteApproval; } catch { }
            }
            lock (gate)
            {
                connection.Token.ThrowIfCancellationRequested();
                if (automatic && store?.Get(pin, host) == null) throw new IOException("Pairing revoked.");
                if (peers.Count >= 4 || peers.Values.Any(x => x.Pin == pin) || blocked.Contains(pin))
                    throw new IOException("Connection unavailable.");
                Edge[] order = [Edge.Right, Edge.Left, Edge.Top, Edge.Bottom];
                var choice = automatic ? trusted?.Side : NextEdge;
                var next = choice is Edge preferred && !peers.ContainsKey(preferred)
                    ? preferred : order.First(e => !peers.ContainsKey(e));
                if (remember && store != null)
                {
                    var item = new SavedPeer(pin, name, address, host, next);
                    store.Remember(item, adapter, automatic ? null : request.Launch);
                    if (!host) reconnect = item;
                }
                peers.Add(next, p);
                if (!automatic) NextEdge = null;
            }
            Notice = "";
        }
        finally { if (!automatic) requests.Release(); }
        var receiver = host ? null : new Receiver(device);
        using var panic = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var watch = host ? Task.CompletedTask : Task.Run(async () =>
        {
            try
            {
                while (!panic.IsCancellationRequested)
                {
                    if (device.PanicPressed()) { Notice = "Local emergency stop."; Stop(); store?.Suspend(); break; }
                    await Task.Delay(30, panic.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (device is WaylandDevice)
            {
                Notice = ex.Message;
                Stop();
            }
            catch { p.Close(); }
        });

        try
        {
            if (!host) Status = "Connected to " + name;
            p.Send(new(Op.Share, options.Clipboard ? 1 : 0));
            await p.Run(f =>
            {
                if (f.Op == Op.Text)
                {
                    if ((host || receiver!.Entered) && p.CanReceiveText()) _ = ReceiveClipboard(p, f.Text);
                    return;
                }
                if (host)
                {

                    throw new InvalidDataException("Unexpected input from a secondary computer.");
                }
                receiver!.Apply(f);
                if (f.Op == Op.Enter) { focus = p; p.ArmText(); }
                if (f.Op == Op.Leave)
                {
                    focus = null;
                    if (options.Clipboard && p.Share)
                        _ = SendClipboard(p);
                }
            });
        }
        finally
        {
            panic.Cancel(); await watch;
            receiver?.Reset();
            if (!host) focus = null;
            lock (gate) { foreach (var edge in peers.Where(x => x.Value == p).Select(x => x.Key).ToArray()) peers.Remove(edge); }
        }
    }
}
