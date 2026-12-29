using Tmds.DBus.Protocol;

namespace GlideDesk;

internal sealed class WaylandDevice : IDevice
{
    public static bool IsWayland => OperatingSystem.IsLinux() && Detect(
        Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
    internal static bool Detect(string? type, string? display) =>
        string.Equals(type, "wayland", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(display);

    readonly WaylandPortal portal;
    readonly EiConnection ei;
    readonly object gate = new();
    public CancellationToken Closed => portal.Closed;
    public ScreenRect Bounds { get; private set; }
    uint? activation;
    PointI origin;
    Edge side;
    uint lastBarrierId;
    bool invalid;

    WaylandDevice(WaylandPortal portal, EiConnection ei, ScreenRect bounds)
    {
        this.portal = portal; this.ei = ei; Bounds = bounds;
    }
    public static async Task<WaylandDevice> Open(bool host, PairStore? store, CancellationToken ct)
    {
        var portal = new WaylandPortal(host);
        EiConnection? ei = null;
        try
        {
            using var fd = await portal.Open(store, ct);
            ei = new EiConnection(host, fd);
            if (!host)
            {
                using var life = CancellationTokenSource.CreateLinkedTokenSource(ct, portal.Closed);
                long deadline = Environment.TickCount64 + 5000;
                do
                {
                    await Task.Delay(10, life.Token);
                    ei.Pump();
                    if (ei.Ready) break;
                    if (Environment.TickCount64 > deadline)
                        throw new IOException("Wayland needs a keyboard and an absolute pointer with screen regions.");
                } while (true);
            }
            return new(portal, ei, Union(host ? portal.Zones : ei.Regions));
        }
        catch (Exception ex)
        {
            ei?.Dispose();
            portal.Dispose();
            if (ex is DllNotFoundException or EntryPointNotFoundException)
                throw new IOException("Install libei.so.1 (libei1 on Ubuntu) to use Wayland input.", ex);
            if (ex is DBusException or ConnectException)
                throw new IOException($"Wayland needs the {(host ? "InputCapture" : "RemoteDesktop v2")} desktop portal with EIS. Check your desktop’s portal backend.", ex);
            if (ex is OperationCanceledException && !ct.IsCancellationRequested)
                throw new IOException("Wayland permission ended. Start a new session to retry.", ex);
            throw;
        }
    }
    internal static ScreenRect Union(ScreenRect[] screens)
    {
        if (screens.Length == 0 || screens.Any(z => !z.Valid)) throw new IOException("Wayland did not report usable screens.");
        int left = screens.Min(z => z.X), top = screens.Min(z => z.Y);
        var b = new ScreenRect(left, top, checked(screens.Max(z => z.Right) - left + 1), checked(screens.Max(z => z.Bottom) - top + 1));
        return b.Valid ? b : throw new IOException("Unsupported Wayland screen size.");
    }

    // Barriers use inclusive endpoints but sit beyond the last pixel on
    // the right and bottom. Never span a gap or an internal monitor seam.
    internal static Barrier[] Edges(ScreenRect[] zones, Func<Edge, bool> armed, bool corners)
    {
        var b = Union(zones);
        int margin = corners ? 40 : 0;
        var result = new List<Barrier>();
        void Add(Edge side, int x, int y, int right, int bottom)
        {
            if (armed(side) && right >= x && bottom >= y)
                result.Add(new((uint)result.Count + 1, side, x, y, right, bottom));
        }
        foreach (var z in zones.Distinct())
        {
            int x1 = Math.Max(b.X + margin, z.X), x2 = Math.Min(b.Right - margin, z.Right);
            int y1 = Math.Max(b.Y + margin, z.Y), y2 = Math.Min(b.Bottom - margin, z.Bottom);
            if (z.X == b.X) Add(Edge.Left, z.X, y1, z.X, y2);
            if (z.Right == b.Right) Add(Edge.Right, z.Right + 1, y1, z.Right + 1, y2);
            if (z.Y == b.Y) Add(Edge.Top, x1, z.Y, x2, z.Y);
            if (z.Bottom == b.Bottom) Add(Edge.Bottom, x1, z.Bottom + 1, x2, z.Bottom + 1);
        }
        return result.ToArray();
    }
    public bool Grab() => activation.HasValue;
    public void Ungrab(PointI point)
    {
        if (activation is not uint id) return;
        activation = null;
        portal.Release(id, point);
    }
    PointI Inside() => side switch
    {
        Edge.Left => origin with { X = Bounds.X + 8 },
        Edge.Right => origin with { X = Bounds.Right - 8 },
        Edge.Top => origin with { Y = Bounds.Y + 8 },
        _ => origin with { Y = Bounds.Bottom - 8 }
    };
    bool Activate(PortalEvent e, Barrier[] barriers)
    {
        activation = e.Activation;
        foreach (var b in barriers)
        {
            int x = (int)(e.X ?? (b.X1 + b.X2) / 2), y = (int)(e.Y ?? (b.Y1 + b.Y2) / 2);
            if (e.Barrier != 0 ? b.Id != e.Barrier :
                e.X == null || e.Y == null || x < b.X1 - 1 || x > b.X2 + 1 || y < b.Y1 - 1 || y > b.Y2 + 1) continue;
            side = b.Side;
            origin = Bounds.Clamp(Math.Clamp(x, b.X1, b.X2), Math.Clamp(y, b.Y1, b.Y2));
            return true;
        }
        Ungrab(Bounds.Center);
        return false;
    }

    public void Run(Router router, CancellationToken stop)
    {
        using var life = CancellationTokenSource.CreateLinkedTokenSource(stop, Closed);
        var ct = life.Token;
        Barrier[] barriers = [];
        long layout = 0, started = 0;
        bool refresh = false;
        void CancelCapture(bool released)
        {
            if (released) activation = null;
            router.Return(Environment.TickCount64);
            if (activation != null) Ungrab(Inside());
            router.CancelDwell();
        }
        void Captured(uint sequence, Frame f)
        {
            // EIS and D-Bus arrive independently. Discard stale input, even
            // if a different capture began before this packet arrived.
            if (ct.IsCancellationRequested || activation != sequence) return;
            if (router.Active == null)
            {
                bool reverse = side switch { Edge.Left => f.A > 0, Edge.Right => f.A < 0, Edge.Top => f.B > 0, _ => f.B < 0 };
                if (f.Op != Op.Move || reverse) CancelCapture(false);
                return;
            }
            if (f.Op == Op.Move) router.Move(f.A, f.B);
            else router.Input(f.Op, f.A, f.B);
        }
        try
        {
            while (!ct.IsCancellationRequested)
            {
                long now = Environment.TickCount64;
                while (portal.Events.TryDequeue(out var e))
                {
                    switch (e.Signal)
                    {
                        case "Activated":
                            CancelCapture(true);
                            if (Activate(e, barriers)) started = now;
                            break;
                        case "Deactivated" when activation == e.Activation:
                            CancelCapture(true);
                            break;
                        case "ZonesChanged":
                            CancelCapture(true); refresh = true; layout = 0;
                            break;
                        case "Disabled":
                            CancelCapture(true);
                            if (!refresh) throw new IOException("Wayland disabled input sharing. Start a new session to resume.");
                            break;
                    }
                }
                if (now >= layout)
                {
                    if (refresh)
                    {
                        portal.RefreshZones(ct).GetAwaiter().GetResult();
                        Bounds = Union(portal.Zones);
                    }
                    var next = Edges(portal.Zones, router.Armed, router.ProtectCorners);
                    if (refresh || !next.SequenceEqual(barriers, Barrier.Geometry))
                    {
                        CancelCapture(false);
                        for (int i = 0; i < next.Length; i++)
                            next[i] = next[i] with { Id = ++lastBarrierId };
                        portal.SetEdges(next, ct).GetAwaiter().GetResult();
                        barriers = next;
                        refresh = false;
                    }
                    layout = now + 100;
                }
                if (activation != null)
                {
                    // A portal can grant both capabilities before libei has
                    // provided usable devices. Never hold the user at an edge.
                    if (!ei.Ready)
                    {
                        if (router.Active != null || now - started >= 500)
                        {
                            CancelCapture(false);
                            throw new IOException("Wayland capture requires a keyboard, buttons and a relative pointer.");
                        }
                    }
                    else router.Tick(origin, false, now, side);
                    if (activation != null && router.Active == null && (!router.Armed(side) || now - started > router.Dwell + 600))
                        CancelCapture(false);
                }
                ei.Pump(Captured);
                Thread.Sleep(activation != null ? 3 : 12);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            CancelCapture(!stop.IsCancellationRequested || Closed.IsCancellationRequested);
            if (stop.IsCancellationRequested && barriers.Length > 0 && !Closed.IsCancellationRequested)
            {
                using var limit = new CancellationTokenSource(1500);
                portal.SetEdges([], limit.Token).GetAwaiter().GetResult();
            }
        }
    }
    void CheckReceiver()
    {
        Closed.ThrowIfCancellationRequested();
        ei.Pump();
        if (ei.DevicesChanged) invalid |= !ei.Ready || Union(ei.Regions) != Bounds;
        if (invalid)
            throw new InvalidOperationException("Wayland devices changed. Reconnect to refresh the display layout.");
    }
    public void Inject(Frame frame)
    {
        lock (gate)
        {
            CheckReceiver();
            ei.Inject(frame);
        }
    }
    public void EndInput() { lock (gate) ei.Finish(); }
    public bool PanicPressed()
    {
        lock (gate) CheckReceiver();
        return Closed.IsCancellationRequested;
    }
    public void Dispose()
    {
        lock (gate) ei.Dispose();
        portal.Dispose();
    }
}
