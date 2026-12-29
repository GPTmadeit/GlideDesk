using System.Runtime.InteropServices;

namespace GlideDesk;

public sealed class MacDevice : IDevice
{
    const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [StructLayout(LayoutKind.Sequential)] readonly record struct Pos(double X, double Y);
    [StructLayout(LayoutKind.Sequential)] struct Rect { public double x, y, w, h; }
    delegate nint Tap(nint proxy, uint type, nint e, nint data);
    [DllImport(CG)] static extern int CGGetActiveDisplayList(uint max, [Out] uint[] screens, out uint count);
    [DllImport(CG)] static extern Rect CGDisplayBounds(uint screen);
    [DllImport(CG)] static extern nint CGEventCreate(nint source);
    [DllImport(CG)] static extern Pos CGEventGetLocation(nint e);
    [DllImport(CG)] static extern nint CGEventTapCreate(uint tap, uint place, uint options, ulong mask, Tap cb, nint data);
    [DllImport(CG)] static extern void CGEventTapEnable(nint tap, byte enable);
    [DllImport(CG)] static extern long CGEventGetIntegerValueField(nint evt, int field);
    [DllImport(CG)] static extern void CGEventSetIntegerValueField(nint evt, int field, long value);
    [DllImport(CG)] static extern byte CGEventSourceKeyState(int state, ushort key);
    [DllImport(CG)] static extern byte CGEventSourceButtonState(int state, uint button);
    [DllImport(CG)] static extern int CGWarpMouseCursorPosition(Pos p);
    [DllImport(CG)] static extern nint CGEventCreateMouseEvent(nint source, uint type, Pos p, uint button);
    [DllImport(CG)] static extern nint CGEventCreateKeyboardEvent(nint source, ushort code, byte down);
    [DllImport(CG)] static extern nint CGEventCreateScrollWheelEvent2(nint source, uint units, uint count, int v, int h, int extra);
    [DllImport(CG)] static extern void CGEventPost(uint tap, nint e);
    [DllImport(CG)] static extern void CGEventSetFlags(nint e, ulong flags);
    [DllImport(CG)] static extern byte CGPreflightPostEventAccess();
    [DllImport(CG)] static extern byte CGPreflightListenEventAccess();
    [DllImport(CF)] static extern nint CFMachPortCreateRunLoopSource(nint alloc, nint tap, nint order);
    [DllImport(CF)] static extern nint CFRunLoopGetCurrent();
    [DllImport(CF)] static extern void CFRunLoopAddSource(nint loop, nint source, nint mode);
    [DllImport(CF)] static extern void CFRunLoopRemoveSource(nint loop, nint source, nint mode);
    [DllImport(CF)] static extern int CFRunLoopRunInMode(nint mode, double seconds, byte early);
    [DllImport(CF)] static extern void CFRelease(nint obj);
    [DllImport(CF)] static extern void CFMachPortInvalidate(nint tap);

    static readonly nint Mode = Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(CF), "kCFRunLoopDefaultMode"));
    readonly Tap callback;
    Router? router;
    nint tap;
    public ScreenRect Bounds { get; }
    const string Denied = "Allow GlideDesk in System Settings → Privacy & Security → Accessibility and Input Monitoring, then reopen it.";
    public MacDevice()
    {
        if (CGPreflightPostEventAccess() == 0) throw new IOException(Denied);
        callback = Handle;
        uint[] ids = new uint[32];
        if (CGGetActiveDisplayList(32, ids, out var n) != 0 || n == 0) throw new IOException("No active display.");
        int l = 0, t = 0, r = 0, b = 0;
        foreach (var id in ids.Take((int)n))
        {
            var rect = CGDisplayBounds(id);
            l = Math.Min(l, (int)rect.x); t = Math.Min(t, (int)rect.y);
            r = Math.Max(r, (int)(rect.x + rect.w)); b = Math.Max(b, (int)(rect.y + rect.h));
        }
        Bounds = new(l, t, r - l, b - t);
    }
    static Pos Cursor()
    {
        var e = CGEventCreate(0);
        if (e == 0) throw new IOException("No cursor available.");
        try { return CGEventGetLocation(e); } finally { CFRelease(e); }
    }
    static bool Down(ushort key) => CGEventSourceKeyState(1, key) != 0;
    public bool PanicPressed() => Down(53) && (Down(59) || Down(62)) && (Down(58) || Down(61));
    public void Run(Router r, CancellationToken stop)
    {
        if (CGPreflightListenEventAccess() == 0) throw new IOException(Denied);
        router = r;
        ulong mask = 0;
        foreach (var i in new[] { 1, 2, 3, 4, 5, 6, 7, 10, 11, 12, 22, 25, 26, 27 }) mask |= 1UL << i;
        tap = CGEventTapCreate(1, 0, 0, mask, callback, 0);
        if (tap == 0) throw new IOException(Denied);
        CGEventTapEnable(tap, 0);
        var source = CFMachPortCreateRunLoopSource(0, tap, 0);
        var loop = CFRunLoopGetCurrent();
        CFRunLoopAddSource(loop, source, Mode);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                CFRunLoopRunInMode(Mode, 0.008, 1);
                if (r.Active != null) { r.Tick(default, false, Environment.TickCount64); continue; }
                var p = Cursor();
                bool held = false;
                if (p.X <= Bounds.X || p.X >= Bounds.Right || p.Y <= Bounds.Y || p.Y >= Bounds.Bottom)
                {
                    for (uint i = 0; i < 5; i++) held |= CGEventSourceButtonState(1, i) != 0;
                    for (ushort i = 0; i < 128; i++) if (Down(i)) { held = true; break; }
                }
                r.Tick(new((int)p.X, (int)p.Y), held, Environment.TickCount64);
                Thread.Sleep(3);
            }
        }
        finally
        {
            r.Return(Environment.TickCount64);
            CFRunLoopRemoveSource(loop, source, Mode); CFMachPortInvalidate(tap); CFRelease(source); CFRelease(tap);
            router = null;
        }
    }
    public bool Grab() { CGEventTapEnable(tap, 1); return true; }
    public void Ungrab(PointI p) { CGEventTapEnable(tap, 0); CGWarpMouseCursorPosition(new(p.X, p.Y)); }
    nint Handle(nint proxy, uint type, nint e, nint data)
    {
        if (type >= 0xfffffffe) { router?.Return(Environment.TickCount64); return e; }
        if (router?.Active == null) return e;
        int Num(int i) => (int)CGEventGetIntegerValueField(e, i);
        switch (type)
        {
            case 5: case 6: case 7: case 27: router.Move(Num(4), Num(5)); break;
            case 1:
            case 2:
            case 3:
            case 4:
            case 25:
            case 26:
                if (Num(3) is >= 0 and <= 4) router.Input(Op.Button, Num(3) + 1, (int)(type & 1));
                break;
            case 10:
            case 11:
            case 12:
                int vk = Num(9);
                if (KeyMap.MacToPc.TryGetValue(vk, out var pc))
                    router.Input(Op.Key, pc, type == 10 || type == 12 && Down((ushort)vk) ? 1 : 0);
                break;
            case 22:
                for (int h = 0; h < 2; h++)
                {
                    int delta = Num(11 + h);
                    if (delta != 0) router.Input(Op.Wheel, Math.Clamp(delta, -100, 100) * (h == 0 ? 120 : -120), h);
                }
                break;
        }
        return 0;
    }
    readonly HashSet<int> modifiers = [];
    readonly HashSet<int> pressed = [];
    Pos pos;
    long lastClick;
    int clickCount, lastBtn;
    Pos lastPos;
    static ulong Flag(int k) => k switch
    {
        42 or 54 => 1UL << 17,
        29 or 285 => 1UL << 18,
        56 or 312 => 1UL << 19,
        347 or 348 => 1UL << 20,
        _ => 0
    };
    public void Inject(Frame f)
    {
        nint e;
        switch (f.Op)
        {
            case Op.Move:
                pos = new(f.A, f.B);
                int btn = pressed.FirstOrDefault();
                e = CGEventCreateMouseEvent(0, btn switch { 0 => 5u, 1 => 6u, 2 => 7u, _ => 27u }, pos, (uint)Math.Max(0, btn - 1));
                break;
            case Op.Button:
                if (f.B == 1)
                {
                    pressed.Add(f.A);
                    long now = Environment.TickCount64;
                    clickCount = now - lastClick < 450 && f.A == lastBtn && Math.Abs(lastPos.X - pos.X) < 4 &&
                        Math.Abs(lastPos.Y - pos.Y) < 4 ? clickCount + 1 : 1;
                    lastClick = now; lastBtn = f.A; lastPos = pos;
                }
                else pressed.Remove(f.A);
                uint kind = f.A switch { 1 => 1u, 2 => 3u, _ => 25u };
                e = CGEventCreateMouseEvent(0, kind + (uint)(1 - f.B), pos, (uint)(f.A - 1));
                if (e != 0) CGEventSetIntegerValueField(e, 1, clickCount);
                break;
            case Op.Key:
                if (!KeyMap.PcToMac.TryGetValue(f.A, out int key)) return;
                if (Flag(f.A) != 0) { if (f.B == 1) modifiers.Add(f.A); else modifiers.Remove(f.A); }
                e = CGEventCreateKeyboardEvent(0, (ushort)key, (byte)f.B);
                break;
            case Op.Wheel:
                int delta = (int)Math.Round(f.A / 12d);
                e = CGEventCreateScrollWheelEvent2(0, 0, 2, f.B == 0 ? delta : 0, f.B == 1 ? -delta : 0, 0);
                break;
            default: return;
        }
        if (e == 0) throw new IOException("macOS could not create an input event.");
        ulong flags = 0; foreach (var k in modifiers) flags |= Flag(k);
        CGEventSetFlags(e, flags);
        CGEventPost(0, e); CFRelease(e);
    }
    public void Dispose() { }
}
