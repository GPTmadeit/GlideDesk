using GlideDesk;
using System.Collections.Concurrent;

static void Expect(bool test, string name)
{
    if (!test) throw new Exception("FAILED " + name);
    Console.WriteLine("OK " + name);
}
static async Task Until(Func<bool> cond, string name)
{
    for (int i = 0; i < 200 && !cond(); i++) await Task.Delay(40);
    Expect(cond(), name);
}
if (args is ["verify", var source]) { await UpdateChecks.Run(source); return; }
if (args.Contains("x11"))
{
    await LinuxCheck.Run();
    return;
}
if (OperatingSystem.IsWindows())
{
    using var win = new WindowsDevice();
    Expect(win.Bounds.Valid, "Windows reports desktop bounds");
}
WaylandChecks.Run(Expect);
var device = new Fake();
var options = new Options();
var target = new Target();
var r = new Router(device, options, _ => target, _ => { });
foreach (var side in Enum.GetValues<Edge>())
{
    long start = Environment.TickCount64 + 20000 * (1 + (int)side);
    var pt = side switch { Edge.Right => new PointI(1599, 450), Edge.Left => new(0, 450), Edge.Top => new(800, 0), _ => new(800, 899) };
    r.Tick(pt, false, start);
    r.Tick(pt, false, start + 139);
    Expect(r.Active == null, "delay " + side);
    r.Tick(pt, false, start + 141);
    Expect(r.Active == target && target.Events.Last().Op == Op.Enter, "enter " + side);
    var back = side switch { Edge.Right => new PointI(-20, 0), Edge.Left => new(20, 0), Edge.Top => new(0, 20), _ => new(0, -20) };
    r.Input(Op.Button, 1, 1);
    r.Move(back.X, back.Y);
    r.Tick(default, false, start + 150);
    Expect(r.Active != null, "drag guard " + side);
    r.Input(Op.Button, 1, 0);
    r.Move(back.X, back.Y);
    r.Tick(default, false, start + 170);
    Expect(r.Active == null && target.Events.Last().Op == Op.Leave, "return " + side);
}
long time = Environment.TickCount64 + 100000;
r.Tick(new(0, 0), false, time); r.Tick(new(0, 0), false, time + 400);
Expect(r.Active == null, "corner guard");
r.Tick(new(0, 500), true, time + 500); r.Tick(new(0, 500), true, time + 900);
Expect(r.Active == null, "held input guard");
r.Tick(new(0, 500), false, time + 1000); r.Tick(new(0, 500), false, time + 1200);
r.Input(Op.Key, 285, 1); r.Input(Op.Key, 56, 1); r.Input(Op.Key, 1, 1);
r.Tick(default, false, time + 1230);
Expect(r.Active == null, "emergency shortcut");
Expect(Enumerable.Range(1, 350).Where(KeyMap.Known).All(k => KeyMap.FromX(KeyMap.ToX(k)) == k), "X11 key round trips");
Expect(KeyMap.MacToPc.All(x => KeyMap.PcToMac[x.Value] == x.Key && KeyMap.Known(x.Value)), "macOS key round trips");
var receiver = new Receiver(device);
try { receiver.Apply(new(Op.Key, 1, 1)); throw new Exception("unfocused key accepted"); }
catch (InvalidDataException) { Console.WriteLine("OK unfocused input denied"); }
receiver.Apply(new(Op.Enter, 25, 41));
receiver.Apply(new(Op.Key, 30, 1));
receiver.Apply(new(Op.Button, 1, 1));
receiver.Reset();
Expect(device.Events.Contains(new(Op.Key, 30, 0)) && device.Events.Contains(new(Op.Button, 1, 0)), "releases held keys and buttons");
var s = new MemoryStream();
await Wire.Write(s, new(Op.Text, Text: "Aß♥"), default); s.Position = 0;
Expect((await Wire.Read(s, default)).Text == "Aß♥", "UTF-8 round trip");
var bad = new byte[13]; bad[0] = (byte)Op.Text; bad[9] = 255;
try { await Wire.Read(new MemoryStream(bad), default); throw new Exception("bad length accepted"); }
catch (InvalidDataException) { Console.WriteLine("OK invalid length denied"); }

using (var stopDiscovery = new CancellationTokenSource())
{
    var loop = new Lan(System.Net.IPAddress.Loopback, System.Net.IPAddress.Broadcast);
    var responder = Discovery.Respond(loop, () => true, stopDiscovery.Token);
    var results = await Discovery.Find(stopDiscovery.Token, [loop]);
    Expect(results.Length == 1 && results[0].Address == "127.0.0.1" &&
        results[0].Name == Wire.Name(Environment.MachineName), "discovery name, address and deduplication");
    stopDiscovery.Cancel();
    try { await responder; } catch (OperationCanceledException) { }
}
var hd = new Fake(); var cd = new Fake();
string? hcode = null, ccode = null, clientBoard = null, hostBoard = null;
var ho = new Options { Dwell = 0 }; var co = new Options { Clipboard = true };
var h = new Session(true, ho, (req, ct) => { hcode = req.Code; return Task.FromResult(true); },
    () => Task.FromResult<string?>("from host"), t => { hostBoard = t; return Task.CompletedTask; }, () => hd);
var c = new Session(false, co, (req, ct) => { ccode = req.Code; return Task.FromResult(true); },
    () => Task.FromResult<string?>("from client"), t => { clientBoard = t; return Task.CompletedTask; }, () => cd);
var ht = Task.Run(() => h.Run("127.0.0.1"));
await Until(() => h.Status.StartsWith("Listening"), "listening on loopback");
var denied = new Session(false, co, (req, ct) => Task.FromResult(false), () => Task.FromResult<string?>(null), _ => Task.CompletedTask, () => new Fake());
await denied.Run("127.0.0.1");
Expect(h.Snapshot().Count == 0 && !denied.Running, "pairing rejection");
var ct = Task.Run(() => c.Run("127.0.0.1"));
try
{
    await Until(() => h.Snapshot().Count == 1 && c.Snapshot().Count == 1, "mutual TLS pairing");
    Expect(hcode?.Length == 39 && hcode == ccode, "same verification code");
    await Until(() => h.Snapshot().Values.First().Latency >= 0, "heartbeat");
    var peer = h.Snapshot().Values.First();
    h.Reposition(peer, Edge.Left);
    Expect(h.Snapshot().ContainsKey(Edge.Left), "live reposition");
    hd.Enqueue(router => router.Tick(new(0, 180), false, Environment.TickCount64));
    await Until(() => cd.Events.Any(f => f.Op == Op.Move), "cursor over TLS");
    Expect(clientBoard == null, "clipboard opt-out");
    hd.Enqueue(router => router.Move(20, 0));
    await Until(() => h.Focus == null, "return focus");
    h.SetSharing(true);
    await Task.Delay(450);
    hd.Enqueue(router => router.Tick(new(0, 450), false, Environment.TickCount64));
    await Until(() => clientBoard == "from host", "opt-in host to client text");
    hd.Enqueue(router => router.Move(20, 0));
    await Until(() => hostBoard == "from client", "opt-in client to host text");
    await Task.Delay(450);
    hd.Enqueue(router => { router.Tick(new(0, 450), false, Environment.TickCount64); router.Input(Op.Key, 44, 1); });
    await Until(() => cd.Events.Contains(new(Op.Key, 44, 1)), "key over TLS");
    h.Stop();
    await Until(() => cd.Events.Contains(new(Op.Key, 44, 0)), "connection loss releases key");
}
finally
{
    c.Stop(); h.Stop(); await Task.WhenAll(ht, ct).WaitAsync(TimeSpan.FromSeconds(6));
    Console.WriteLine("Host " + h.Notice + " / Client " + c.Notice);
}
await PairChecks.Run(Expect, Until);
Console.WriteLine("All checks passed.");

class Target : ITarget
{
    public ScreenRect Screen => new(0, 0, 1920, 1080);
    public bool Alive => true;
    public List<Frame> Events = [];
    public bool Send(Frame f) { Events.Add(f); return true; }
}
class Fake : IDevice
{
    public ScreenRect Bounds => new(0, 0, 1600, 900);
    public ConcurrentQueue<Frame> Events = new();
    readonly ConcurrentQueue<Action<Router>> actions = new();
    public void Enqueue(Action<Router> a) => actions.Enqueue(a);
    public bool Grab() => true;
    public void Ungrab(PointI p) { }
    public void Inject(Frame f) => Events.Enqueue(f);
    public bool PanicPressed() => false;
    public void Dispose() { }
    public void Run(Router r, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            while (actions.TryDequeue(out var action)) action(r);
            if (r.Active != null) r.Tick(default, false, Environment.TickCount64);
            Thread.Sleep(3);
        }
        r.Return(Environment.TickCount64);
    }
}
