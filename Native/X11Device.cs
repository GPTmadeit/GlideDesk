using System.Runtime.InteropServices;

namespace GlideDesk;

public sealed class X11Device : IDevice
{
    const string X = "libX11.so.6", Test = "libXtst.so.6";
    [StructLayout(LayoutKind.Explicit, Size = 192)]
    struct Event
    {
        [FieldOffset(0)] public int type;
        [FieldOffset(72)] public int rootX;
        [FieldOffset(76)] public int rootY;
        [FieldOffset(84)] public uint detail;
    }
    [DllImport(X)] static extern nint XOpenDisplay(nint name);
    [DllImport(X)] static extern int XCloseDisplay(nint d);
    [DllImport(X)] static extern nuint XDefaultRootWindow(nint d);
    [DllImport(X)] static extern int XDefaultScreen(nint d);
    [DllImport(X)] static extern int XDisplayWidth(nint d, int screen);
    [DllImport(X)] static extern int XDisplayHeight(nint d, int screen);
    [DllImport(X)] static extern int XPending(nint d);
    [DllImport(X)] static extern int XNextEvent(nint d, out Event e);
    [DllImport(X)] static extern int XFlush(nint d);
    [DllImport(X)] static extern int XQueryPointer(nint d, nuint root, out nuint r, out nuint c, out int x, out int y, out int wx, out int wy, out uint mask);
    [DllImport(X)] static extern int XQueryKeymap(nint d, [Out] byte[] map);
    [DllImport(X)] static extern int XGrabKeyboard(nint d, nuint root, int owner, int pointerMode, int keyboardMode, nuint time);
    [DllImport(X)] static extern int XGrabPointer(nint d, nuint root, int owner, uint mask, int pointerMode, int keyboardMode, nuint confine, nuint cursor, nuint time);
    [DllImport(X)] static extern int XUngrabKeyboard(nint d, nuint t);
    [DllImport(X)] static extern int XUngrabPointer(nint d, nuint t);
    [DllImport(X)] static extern int XWarpPointer(nint d, nuint src, nuint dest, int sx, int sy, uint w, uint h, int x, int y);
    [DllImport(Test)] static extern int XTestQueryExtension(nint d, out int e, out int err, out int maj, out int min);
    [DllImport(Test)] static extern int XTestFakeButtonEvent(nint d, uint button, int press, nuint delay);
    [DllImport(Test)] static extern int XTestFakeMotionEvent(nint d, int screen, int x, int y, nuint delay);
    [DllImport(Test)] static extern int XTestFakeKeyEvent(nint d, uint key, int press, nuint delay);
    readonly nint d;
    readonly int index;
    readonly nuint root;
    readonly byte[] map = new byte[32];
    PointI anchor, previous;
    public X11Device()
    {
        if (Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") == "wayland" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            throw new PlatformNotSupportedException("Sign in to a Linux X11 session. Wayland does not allow this X11 input backend.");
        d = XOpenDisplay(0);
        if (d == 0) throw new IOException("Cannot open the X display.");
        root = XDefaultRootWindow(d);
        index = XDefaultScreen(d);
        if (XTestQueryExtension(d, out _, out _, out _, out _) == 0)
        { XCloseDisplay(d); throw new IOException("Enable XTEST on this display."); }
    }
    public ScreenRect Bounds => new(0, 0, XDisplayWidth(d, index), XDisplayHeight(d, index));
    bool Held(int key) => (map[key >> 3] & (1 << (key & 7))) != 0;
    public bool PanicPressed()
    {
        XQueryKeymap(d, map);
        return Held(9) && (Held(37) || Held(105)) && (Held(64) || Held(108));
    }
    public void Run(Router r, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (r.Active == null)
                {
                    XQueryPointer(d, root, out _, out _, out var x, out var y, out _, out _, out var mask);
                    var b = Bounds;
                    bool edge = x == 0 || y == 0 || x == b.Right || y == b.Bottom;
                    if (edge) XQueryKeymap(d, map);
                    r.Tick(new(x, y), (mask & 0x1f00) != 0 || (edge && map.Any(v => v != 0)), Environment.TickCount64);
                }
                else
                {
                    int count = Math.Min(512, XPending(d));
                    for (int i = 0; i < count; i++)
                    {
                        XNextEvent(d, out var e);
                        int detail = (int)e.detail;
                        switch (e.type)
                        {
                            case 6:
                                var p = new PointI(e.rootX, e.rootY);
                                if (p != anchor) r.Move(p.X - previous.X, p.Y - previous.Y);
                                previous = p; break;
                            case 2:
                            case 3:
                                int code = KeyMap.FromX(detail);
                                if (code != 0) r.Input(Op.Key, code, e.type == 2 ? 1 : 0);
                                break;
                            case 4:
                            case 5:
                                if (detail is >= 4 and <= 7)
                                {
                                    if (e.type == 4) r.Input(Op.Wheel, detail is 4 or 7 ? 120 : -120, detail > 5 ? 1 : 0);
                                }
                                else if (detail is 1 or 2 or 3 or 8 or 9)
                                    r.Input(Op.Button, detail switch { 2 => 3, 3 => 2, 8 => 4, 9 => 5, _ => 1 }, e.type == 4 ? 1 : 0);
                                break;
                        }
                    }
                    if (previous != anchor)
                    {
                        XWarpPointer(d, 0, root, 0, 0, 0, 0, anchor.X, anchor.Y);
                        XFlush(d);
                    }
                    r.Tick(default, false, Environment.TickCount64);
                }
                Thread.Sleep(r.Active == null ? 8 : 3);
            }
        }
        finally { r.Return(Environment.TickCount64); }
    }
    public bool Grab()
    {
        while (XPending(d) > 0) XNextEvent(d, out _);
        if (XGrabPointer(d, root, 0, 4 | 8 | 64, 1, 1, 0, 0, 0) != 0) return false;
        if (XGrabKeyboard(d, root, 0, 1, 1, 0) != 0) { XUngrabPointer(d, 0); XFlush(d); return false; }
        anchor = previous = Bounds.Center;
        XWarpPointer(d, 0, root, 0, 0, 0, 0, anchor.X, anchor.Y); XFlush(d);
        return true;
    }
    public void Ungrab(PointI p)
    {
        XUngrabKeyboard(d, 0); XUngrabPointer(d, 0);
        XWarpPointer(d, 0, root, 0, 0, 0, 0, p.X, p.Y); XFlush(d);
    }
    readonly int[] wheel = new int[2];
    public void Inject(Frame f)
    {
        switch (f.Op)
        {
            case Op.Move: XTestFakeMotionEvent(d, index, f.A, f.B, 0); break;
            case Op.Key: XTestFakeKeyEvent(d, (uint)KeyMap.ToX(f.A), f.B, 0); break;
            case Op.Button: XTestFakeButtonEvent(d, f.A switch { 2 => 3u, 3 => 2u, 4 => 8u, 5 => 9u, _ => 1u }, f.B, 0); break;
            case Op.Wheel:
                wheel[f.B] += f.A;
                while (Math.Abs(wheel[f.B]) >= 120)
                {
                    uint btn = f.B == 0 ? (wheel[0] > 0 ? 4u : 5u) : (wheel[1] > 0 ? 7u : 6u);
                    XTestFakeButtonEvent(d, btn, 1, 0);
                    XTestFakeButtonEvent(d, btn, 0, 0);
                    wheel[f.B] -= Math.Sign(wheel[f.B]) * 120;
                }
                break;
        }
        XFlush(d);
    }
    public void Dispose() => XCloseDisplay(d);
}
