using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace GlideDesk;

public sealed class Session(bool host, Options options, Func<Request, CancellationToken, Task<bool>> approve,
    Func<Task<string?>> readText, Func<string, Task> writeText, Func<IDevice>? factory = null)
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
    public async Task Run(string address)
    {
        try
        {
            using var device = factory != null ? factory() : OperatingSystem.IsWindows() ? new WindowsDevice() :
                OperatingSystem.IsLinux() ? new X11Device() : (IDevice)new MacDevice();
            using var certificate = Wire.Identity();
            stop.Token.ThrowIfCancellationRequested();
            if (host) await Serve(device, certificate, IPAddress.Parse(address));
            else
            {
                Status = "Connecting to " + address + "…";
                using var socket = new TcpClient(AddressFamily.InterNetwork);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                timeout.CancelAfter(8000);
                await socket.ConnectAsync(address, Wire.Port, timeout.Token);
                await Connect(socket, device, certificate);
            }
        }
        catch (Exception ex) when (!Running) { _ = ex; }
        catch (OperationCanceledException) { Notice = "Connection or approval timed out."; }
        catch (EndOfStreamException) { Notice = "The other computer closed the connection."; }
        catch (Exception ex) { Notice = ex.Message; }
        finally { Stop(); Status = "Stopped"; }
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
        var advertise = Advertise();
        async Task Advertise()
        {
            try
            {
                var lan = Discovery.Networks().FirstOrDefault(n => n.Local.Equals(ip));
                if (lan != null) await Discovery.Respond(lan, () => Running && Snapshot().Count < 4, stop.Token);
            }
            catch (OperationCanceledException) { }
            catch { if (Running) Notice = "Discovery unavailable. Other computers can still enter your IP manually."; }
        }
        var input = Task.Factory.StartNew(() =>
        {
            try { device.Run(router, stop.Token); }
            catch (Exception ex) { Notice = ex.Message; Stop(); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var jobs = new List<Task>();
        Status = "Listening on " + ip;
        try
        {
            while (Running)
            {
                var tcp = await server.AcceptTcpClientAsync(stop.Token);
                jobs.RemoveAll(j => j.IsCompleted);
                if (jobs.Count >= 6 || Snapshot().Count >= 4) { tcp.Dispose(); continue; }
                jobs.Add(Handle(tcp));
            }
        }
        finally
        {
            server.Stop(); Stop(); await input; await advertise; await Task.WhenAll(jobs);
        }
        async Task Handle(TcpClient tcp)
        {
            using (tcp)
                try { await Connect(tcp, device, certificate); }
                catch (OperationCanceledException) { }
                catch (EndOfStreamException) { }
                catch (IOException) { }
                catch (Exception ex) { if (Running) Notice = ex.Message; }
        }
    }
    async Task Connect(TcpClient socket, IDevice device, X509Certificate2 identity)
    {
        socket.NoDelay = true;
        var address = ((IPEndPoint)socket.Client.RemoteEndPoint!).Address.ToString();
        using var stream = new SslStream(socket.GetStream());
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        timeout.CancelAfter(12000);
        var ct = timeout.Token;
        var code = await Wire.Authenticate(stream, host, identity, ct);
        var b = device.Bounds;
        await Wire.Write(stream, new(Op.Hello, b.Width, b.Height, "GD1/" + Wire.Name(Environment.MachineName)), ct);
        var hello = await Wire.Read(stream, ct);
        var remote = new ScreenRect(0, 0, hello.A, hello.B);
        if (hello.Op != Op.Hello || !remote.Valid || hello.Text?.StartsWith("GD1/") != true)
            throw new InvalidDataException("Incompatible computer.");
        string name = Wire.Name(hello.Text[4..]);
        if (!await requests.WaitAsync(0, ct)) throw new IOException("Finish the current request first.");
        using var p = new Peer(name, address, remote, stream, stop.Token);
        try
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            if (!host) Status = "Compare the pairing codes";
            var remoteApproval = WaitForApproval();
            try
            {
                var localApproval = approve(new(name, address, code, host), ct);
                if (await Task.WhenAny(remoteApproval, localApproval) == remoteApproval) await remoteApproval;
                if (!await localApproval.WaitAsync(ct)) throw new IOException("Pairing declined.");
                if (!host) Status = "Waiting for the other computer";
                await Wire.Write(stream, new(Op.Accept), ct);
                await remoteApproval;
            }
            finally
            {
                timeout.Cancel();
                try { await remoteApproval; } catch { }
            }
            async Task WaitForApproval()
            {
                if ((await Wire.Read(stream, ct)).Op != Op.Accept) throw new IOException("Pairing declined.");
            }
            lock (gate)
            {
                Edge[] order = [Edge.Right, Edge.Left, Edge.Top, Edge.Bottom];
                if (peers.Count >= 4) throw new IOException("All four edges are occupied.");
                var next = NextEdge is Edge preferred && !peers.ContainsKey(preferred)
                    ? preferred : order.First(e => !peers.ContainsKey(e));
                peers.Add(next, p);
                NextEdge = null;
            }
            Notice = "";
        }
        finally { requests.Release(); }
        var receiver = host ? null : new Receiver(device);
        using var panic = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var watch = host ? Task.CompletedTask : Task.Run(async () =>
        {
            try
            {
                while (!panic.IsCancellationRequested)
                {
                    if (device.PanicPressed()) { Notice = "Local emergency stop."; p.Close(); break; }
                    await Task.Delay(30, panic.Token);
                }
            }
            catch (OperationCanceledException) { }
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
