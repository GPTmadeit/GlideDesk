namespace GlideDesk;

public enum Edge { Left, Right, Top, Bottom }
public enum Op { Hello, Accept, Enter, Move, Button, Key, Wheel, Leave, Text, Ping, Pong, Stop, Share, Trust }
public readonly record struct Frame(Op Op, int A = 0, int B = 0, string? Text = null);
public readonly record struct PointI(int X, int Y);
public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width - 1;
    public int Bottom => Y + Height - 1;
    public PointI Center => new(X + Width / 2, Y + Height / 2);
    public bool Valid => Width is >= 100 and <= 65536 && Height is >= 100 and <= 65536;
    public PointI Clamp(int x, int y) => new(Math.Clamp(x, X, Right), Math.Clamp(y, Y, Bottom));
}

public interface IDevice : IDisposable
{
    ScreenRect Bounds { get; }
    // Runs on one dedicated input thread. The network never blocks it.
    void Run(Router router, CancellationToken stop);
    bool Grab();
    void Ungrab(PointI point);
    void Inject(Frame f);
    bool PanicPressed();
    void EndInput() { }
}

public interface ITarget
{
    ScreenRect Screen { get; }
    bool Alive { get; }
    bool Send(Frame f);
}

public sealed class Options
{
    public volatile int Dwell = 140;
    public volatile int Speed = 100;
    public volatile bool Corners = true;
    public volatile bool Clipboard;
    public volatile bool Paused;
}

public sealed class Router(IDevice device, Options options, Func<Edge, ITarget?> locate, Action<ITarget?> changed)
{
    public ITarget? Active { get; private set; }
    Edge? waiting;
    Edge side;
    long since, cooldown;
    double x, y;
    ScreenRect screen;
    readonly HashSet<int> keys = [], buttons = [];
    bool release;
    internal bool Armed(Edge edge) => !options.Paused && locate(edge) is { Alive: true };
    internal bool ProtectCorners => options.Corners;
    internal int Dwell => options.Dwell;
    internal void CancelDwell() => waiting = null;
    public void Tick(PointI local, bool busy, long now, Edge? barrier = null)
    {
        if (Active is { } target)
        {
            if (release || options.Paused || !target.Alive || screen != target.Screen)
                Return(now);
            return;
        }
        var b = device.Bounds;
        Edge? edge = local.X <= b.X ? Edge.Left : local.X >= b.Right ? Edge.Right :
                     local.Y <= b.Y ? Edge.Top : local.Y >= b.Bottom ? Edge.Bottom : null;
        if (barrier.HasValue) edge = barrier;
        var inCorner = (local.X < b.X + 40 || local.X > b.Right - 40) &&
                       (local.Y < b.Y + 40 || local.Y > b.Bottom - 40);
        if (busy || options.Paused || now < cooldown || edge == null || (options.Corners && inCorner)
            || locate(edge.Value) is not { Alive: true } peer)
        { waiting = null; return; }
        if (waiting != edge) { waiting = edge; since = now; }
        if (now - since < options.Dwell) return;
        waiting = null;
        screen = peer.Screen;
        if (!screen.Valid || !device.Grab()) { cooldown = now + 1000; return; }
        Active = peer;
        side = edge.Value;
        x = side == Edge.Left ? screen.Width - 5 : side == Edge.Right ? 4 :
            (local.X - b.X) * (screen.Width - 1d) / (b.Width - 1);
        y = side == Edge.Top ? screen.Height - 5 : side == Edge.Bottom ? 4 :
            (local.Y - b.Y) * (screen.Height - 1d) / (b.Height - 1);
        release = !peer.Send(new(Op.Enter, (int)x, (int)y));
        changed(Active);
    }

    public void Move(int dx, int dy)
    {
        if (Active == null || release) return;
        x += dx * options.Speed / 100d;
        y += dy * options.Speed / 100d;
        bool back = side switch
        {
            Edge.Left => x >= screen.Width,
            Edge.Right => x < 0,
            Edge.Top => y >= screen.Height,
            _ => y < 0
        };
        x = Math.Clamp(x, 0, screen.Width - 1);
        y = Math.Clamp(y, 0, screen.Height - 1);
        if (back && keys.Count == 0 && buttons.Count == 0) { release = true; return; }
        release = !Active.Send(new(Op.Move, (int)x, (int)y));
    }

    // Codes are physical PC scan positions. Extended keys set bit 8.
    public void Input(Op op, int value, int state)
    {
        if (Active == null || release) return;
        if (op is Op.Key or Op.Button)
        {
            var set = op == Op.Key ? keys : buttons;
            if (state == 1) set.Add(value);
            else if (!set.Remove(value)) return;
            if (keys.Contains(1) && (keys.Contains(29) || keys.Contains(285))
                && (keys.Contains(56) || keys.Contains(312))) { release = true; return; }
        }
        release = !Active.Send(new(op, value, state));
    }
    public void Return(long now)
    {
        if (Active == null) return;
        var b = device.Bounds;
        var p = b.Clamp(side == Edge.Left ? b.X + 8 : side == Edge.Right ? b.Right - 8 :
                b.X + (int)Math.Round(x * (b.Width - 1) / (screen.Width - 1)),
            side == Edge.Top ? b.Y + 8 : side == Edge.Bottom ? b.Bottom - 8 :
                b.Y + (int)Math.Round(y * (b.Height - 1) / (screen.Height - 1)));
        var old = Active;
        Active = null;
        keys.Clear(); buttons.Clear(); release = false;
        cooldown = now + 320;
        device.Ungrab(p);
        old.Send(new(Op.Leave));
        changed(null);
    }
}

// Only this class can pass received input into a native desktop.
public sealed class Receiver(IDevice device)
{
    readonly HashSet<int> keys = [], buttons = [];
    public bool Entered { get; private set; }
    public void Apply(Frame f)
    {
        if (f.Op == Op.Enter) { Reset(); Entered = true; f = f with { Op = Op.Move }; }
        if (!Entered) throw new InvalidDataException("Input without focus.");
        switch (f.Op)
        {
            case Op.Leave: Reset(); return;
            case Op.Move:
                var b = device.Bounds;
                if (f.A < 0 || f.B < 0 || f.A >= b.Width || f.B >= b.Height)
                    throw new InvalidDataException("Invalid cursor position.");
                f = f with { A = b.X + f.A, B = b.Y + f.B };
                break;
            case Op.Key when KeyMap.Known(f.A) && f.B is 0 or 1:
            case Op.Button when f.A is >= 1 and <= 5 && f.B is 0 or 1:
                var set = f.Op == Op.Key ? keys : buttons;
                if (f.B == 1) set.Add(f.A);
                else if (!set.Contains(f.A)) return;
                break;
            case Op.Wheel when f.A is >= -12000 and <= 12000 && f.B is 0 or 1: break;
            default: throw new InvalidDataException("Unknown input.");
        }
        device.Inject(f);
        if (f.B == 0 && f.Op is Op.Key or Op.Button) (f.Op == Op.Key ? keys : buttons).Remove(f.A);
    }
    public void Reset()
    {
        Entered = false;
        foreach (var key in keys) try { device.Inject(new(Op.Key, key, 0)); } catch { }
        foreach (var button in buttons) try { device.Inject(new(Op.Button, button, 0)); } catch { }
        keys.Clear(); buttons.Clear();
        device.EndInput();
    }
}
