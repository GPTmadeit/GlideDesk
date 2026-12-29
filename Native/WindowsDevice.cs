using System.Runtime.InteropServices;
using System.ComponentModel;

namespace GlideDesk;

public sealed class WindowsDevice : IDevice
{
    const string User = "user32.dll";
    [StructLayout(LayoutKind.Sequential)] struct Pt { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct Message { public nint hwnd; public uint id; public nuint w; public nint l; public uint time; public Pt pt; public uint priv; }
    [StructLayout(LayoutKind.Sequential)] struct Mouse { public Pt pt; public uint data, flags, time; public nuint extra; }
    [StructLayout(LayoutKind.Sequential)] struct Key { public uint vk, scan, flags, time; public nuint extra; }
    // All Windows targets are 64-bit. INPUT's union starts at byte eight.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct Input
    {
        [FieldOffset(0)] public uint kind;
        [FieldOffset(10)] public ushort scan;
        [FieldOffset(12)] public uint keyFlags;
        [FieldOffset(16)] public int data;
        [FieldOffset(20)] public uint mouseFlags;
    }
    delegate nint Hook(int code, nuint message, nint ptr);
    [DllImport(User, SetLastError = true)] static extern nint SetWindowsHookExW(int type, Hook hook, nint module, uint thread);
    [DllImport(User)] static extern bool UnhookWindowsHookEx(nint handle);
    [DllImport(User)] static extern nint CallNextHookEx(nint handle, int code, nuint msg, nint ptr);
    [DllImport(User)] static extern bool PeekMessageW(out Message m, nint hwnd, uint min, uint max, uint remove);
    [DllImport(User)] static extern nint DispatchMessageW(ref Message m);
    [DllImport(User)] static extern uint MsgWaitForMultipleObjectsEx(uint count, nint handles, uint ms, uint mask, uint flags);
    [DllImport(User)] static extern int GetSystemMetrics(int index);
    [DllImport(User)] static extern bool GetCursorPos(out Pt pt);
    [DllImport(User)] static extern bool SetCursorPos(int x, int y);
    [DllImport(User)] static extern short GetAsyncKeyState(int key);
    [DllImport(User, SetLastError = true)] static extern uint SendInput(uint count, ref Input input, int size);
    [DllImport("kernel32.dll")] static extern nint GetModuleHandleW(nint name);
    [DllImport(User)] static extern nint SetThreadDpiAwarenessContext(nint context);

    nint mouse, keyboard;
    readonly Hook onMouse, onKey;
    Router? router;
    PointI anchor;
    public WindowsDevice()
    {
        if (IntPtr.Size != 8) throw new PlatformNotSupportedException("64-bit Windows required.");
        onMouse = MouseProc; onKey = KeyProc;
    }
    public ScreenRect Bounds => new(GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));
    static bool Down(int key) => GetAsyncKeyState(key) < 0;
    public bool PanicPressed() => Down(17) && Down(18) && Down(27);

    public void Run(Router r, CancellationToken stop)
    {
        SetThreadDpiAwarenessContext(-4);
        router = r;
        try
        {
            long last = 0;
            while (!stop.IsCancellationRequested)
            {
                while (PeekMessageW(out var m, 0, 0, 0, 1)) DispatchMessageW(ref m);
                var now = Environment.TickCount64;
                if (now - last >= 5 || r.Active != null)
                {
                    last = now;
                    if (GetCursorPos(out var p))
                    {
                        var b = Bounds;
                        bool edge = p.x <= b.X || p.y <= b.Y || p.x >= b.Right || p.y >= b.Bottom;
                        bool held = false;
                        if (r.Active == null && edge)
                            for (int i = 1; i < 255; i++) if (Down(i)) { held = true; break; }
                        r.Tick(new(p.x, p.y), held, now);
                    }
                    else r.Return(now);
                }
                MsgWaitForMultipleObjectsEx(0, 0, 8, 0x04FF, 4);
            }
        }
        finally { r.Return(Environment.TickCount64); router = null; }
    }
    public bool Grab()
    {
        if (!GetCursorPos(out var p)) return false;
        anchor = Bounds.Center;
        if (!SetCursorPos(anchor.X, anchor.Y)) return false;
        GetCursorPos(out var actual); anchor = new(actual.x, actual.y);
        var module = GetModuleHandleW(0);
        mouse = SetWindowsHookExW(14, onMouse, module, 0);
        keyboard = SetWindowsHookExW(13, onKey, module, 0);
        if (mouse != 0 && keyboard != 0) return true;
        int error = Marshal.GetLastWin32Error();
        Ungrab(new(p.x, p.y));
        throw new Win32Exception(error, "Windows could not capture input.");
    }
    public void Ungrab(PointI p)
    {
        if (keyboard != 0) UnhookWindowsHookEx(keyboard);
        if (mouse != 0) UnhookWindowsHookEx(mouse);
        mouse = keyboard = 0;
        SetCursorPos(p.X, p.Y);
    }
    nint MouseProc(int code, nuint m, nint ptr)
    {
        if (code < 0 || router?.Active == null) return CallNextHookEx(0, code, m, ptr);
        var e = Marshal.PtrToStructure<Mouse>(ptr);
        if ((e.flags & 1) != 0) return CallNextHookEx(0, code, m, ptr);
        switch (m)
        {
            case 0x200: router.Move(e.pt.x - anchor.X, e.pt.y - anchor.Y); break;
            case 0x20A: case 0x20E: router.Input(Op.Wheel, (short)(e.data >> 16), m == 0x20E ? 1 : 0); break;
            case 0x201: case 0x202: router.Input(Op.Button, 1, m == 0x201 ? 1 : 0); break;
            case 0x204: case 0x205: router.Input(Op.Button, 2, m == 0x204 ? 1 : 0); break;
            case 0x207: case 0x208: router.Input(Op.Button, 3, m == 0x207 ? 1 : 0); break;
            case 0x20B: case 0x20C: router.Input(Op.Button, (e.data >> 16) == 1 ? 4 : 5, m == 0x20B ? 1 : 0); break;
        }
        return 1;
    }
    nint KeyProc(int code, nuint m, nint ptr)
    {
        if (code < 0 || router?.Active == null) return CallNextHookEx(0, code, m, ptr);
        var e = Marshal.PtrToStructure<Key>(ptr);
        if ((e.flags & 16) != 0) return CallNextHookEx(0, code, m, ptr);
        int scan = (int)e.scan | ((e.flags & 1) == 0 ? 0 : 256);
        if (KeyMap.Known(scan)) router.Input(Op.Key, scan, (e.flags & 128) != 0 ? 0 : 1);
        return 1;
    }
    public void Inject(Frame f)
    {
        Input i = default;
        switch (f.Op)
        {
            case Op.Move:
                if (!SetCursorPos(f.A, f.B)) throw new IOException("Windows desktop is unavailable.");
                return;
            case Op.Button:
                i.mouseFlags = (f.A, f.B) switch
                {
                    (1, 1) => 2,
                    (1, 0) => 4,
                    (2, 1) => 8,
                    (2, 0) => 16,
                    (3, 1) => 32,
                    (3, 0) => 64,
                    (_, 1) => 128,
                    _ => 256
                };
                if (f.A >= 4) i.data = f.A - 3;
                break;
            case Op.Key:
                i.kind = 1; i.scan = (ushort)(f.A & 255);
                i.keyFlags = 8u | (f.A >= 256 ? 1u : 0u) | (f.B == 0 ? 2u : 0u);
                break;
            case Op.Wheel: i.mouseFlags = f.B == 0 ? 2048u : 4096u; i.data = f.A; break;
            default: return;
        }
        if (SendInput(1, ref i, 40) != 1) throw new IOException("Windows blocked input. Return to a standard desktop window.");
    }
    public void Dispose() { }
}
