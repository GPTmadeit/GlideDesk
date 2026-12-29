using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace GlideDesk;

// The host receives captured events. The joining computer sends emulated
// events. Each context is used by only one thread at a time.
internal sealed class EiConnection : IDisposable
{
    const string Lib = "libei.so.1";
    enum Cap { Pointer = 1, Absolute = 2, Keyboard = 4, Scroll = 16, Button = 32 }
    enum Event
    {
        Connect = 1, Disconnect, SeatAdded, SeatRemoved, Added, Removed, Paused, Resumed, Modifiers,
        Frame = 100, Start = 200, Stop, Motion = 300, Button = 500, Delta = 600, ScrollStop, ScrollCancel, Discrete, Key = 700
    }
    [DllImport(Lib)] static extern nint ei_new_sender(nint data);
    [DllImport(Lib)] static extern nint ei_new_receiver(nint data);
    [DllImport(Lib)] static extern void ei_configure_name(nint ei, string name);
    [DllImport(Lib)] static extern int ei_setup_backend_fd(nint ei, int fd);
    [DllImport(Lib)] static extern nint ei_unref(nint ei);
    [DllImport(Lib)] static extern void ei_dispatch(nint ei);
    [DllImport(Lib)] static extern nint ei_get_event(nint ei);
    [DllImport(Lib)] static extern nint ei_event_unref(nint ev);
    [DllImport(Lib)] static extern Event ei_event_get_type(nint ev);
    [DllImport(Lib)] static extern nint ei_event_get_seat(nint ev);
    [DllImport(Lib)] static extern nint ei_event_get_device(nint ev);
    // This is the fixed set of arguments we pass to the C variadic function
    // on Linux x64. The last argument must be a pointer-sized null sentinel.
    [DllImport(Lib)] static extern void ei_seat_bind_capabilities(nint seat, Cap pointer, Cap absolute, Cap keyboard, Cap scroll, Cap button, nint sentinel);
    [DllImport(Lib)] static extern byte ei_device_has_capability(nint device, Cap capability);
    [DllImport(Lib)] static extern nint ei_device_ref(nint device);
    [DllImport(Lib)] static extern nint ei_device_unref(nint device);
    [DllImport(Lib)] static extern nint ei_device_get_region(nint device, nuint index);
    [DllImport(Lib)] static extern uint ei_region_get_x(nint region);
    [DllImport(Lib)] static extern uint ei_region_get_y(nint region);
    [DllImport(Lib)] static extern uint ei_region_get_width(nint region);
    [DllImport(Lib)] static extern uint ei_region_get_height(nint region);
    [DllImport(Lib)] static extern void ei_device_start_emulating(nint device, uint sequence);
    [DllImport(Lib)] static extern void ei_device_stop_emulating(nint device);
    [DllImport(Lib)] static extern ulong ei_now(nint ei);
    [DllImport(Lib)] static extern void ei_device_frame(nint device, ulong time);
    [DllImport(Lib)] static extern void ei_device_pointer_motion_absolute(nint device, double x, double y);
    [DllImport(Lib)] static extern void ei_device_keyboard_key(nint device, uint key, byte down);
    [DllImport(Lib)] static extern void ei_device_button_button(nint device, uint button, byte down);
    [DllImport(Lib)] static extern void ei_device_scroll_discrete(nint device, int x, int y);
    [DllImport(Lib)] static extern uint ei_event_emulating_get_sequence(nint ev);
    [DllImport(Lib)] static extern double ei_event_pointer_get_dx(nint ev);
    [DllImport(Lib)] static extern double ei_event_pointer_get_dy(nint ev);
    [DllImport(Lib)] static extern uint ei_event_keyboard_get_key(nint ev);
    [DllImport(Lib)] static extern byte ei_event_keyboard_get_key_is_press(nint ev);
    [DllImport(Lib)] static extern uint ei_event_button_get_button(nint ev);
    [DllImport(Lib)] static extern byte ei_event_button_get_is_press(nint ev);
    [DllImport(Lib)] static extern double ei_event_scroll_get_dx(nint ev);
    [DllImport(Lib)] static extern double ei_event_scroll_get_dy(nint ev);
    [DllImport(Lib)] static extern int ei_event_scroll_get_discrete_dx(nint ev);
    [DllImport(Lib)] static extern int ei_event_scroll_get_discrete_dy(nint ev);

    readonly bool host;
    nint context;
    uint nextSequence;
    sealed class Device
    {
        public bool Ready, Sending;
        public uint? Capture;
        public double Dx, Dy, ScrollX, ScrollY;
        public bool Discrete;
        public List<ScreenRect> Regions = [];
    }
    readonly Dictionary<nint, Device> devices = [];
    public EiConnection(bool host, SafeFileHandle socket)
    {
        this.host = host;
        context = host ? ei_new_receiver(0) : ei_new_sender(0);
        if (context == 0) throw new IOException("Could not initialize libei.");
        try
        {
            ei_configure_name(context, "GlideDesk");
            int result = ei_setup_backend_fd(context, (int)socket.DangerousGetHandle());
            socket.SetHandleAsInvalid(); // libei owns the descriptor, including on failure.
            if (result != 0) throw new IOException("The Wayland desktop did not provide an input connection.");
        }
        catch { Dispose(); throw; }
    }
    nint Find(Cap cap)
    {
        foreach (var (ptr, device) in devices)
            if (device.Ready && ei_device_has_capability(ptr, cap) != 0) return ptr;
        return 0;
    }
    public ScreenRect[] Regions => devices.Values.Where(d => d.Ready).SelectMany(d => d.Regions).ToArray();
    public bool Ready => Find(Cap.Keyboard) != 0 && Find(Cap.Button) != 0 &&
        (host ? Find(Cap.Pointer) != 0 : devices.Values.Any(d => d.Ready && d.Regions.Count > 0));
    public bool DevicesChanged { get; private set; }
    public void Pump(Action<uint, Frame>? capture = null)
    {
        DevicesChanged = false;
        ei_dispatch(context);
        while (ei_get_event(context) is var ev && ev != 0)
        {
            try
            {
                var type = ei_event_get_type(ev);
                if (type == Event.Disconnect) throw new IOException("Wayland input disconnected. Start a new session.");
                if (type == Event.SeatAdded)
                    ei_seat_bind_capabilities(ei_event_get_seat(ev), Cap.Pointer, Cap.Absolute, Cap.Keyboard, Cap.Scroll, Cap.Button, 0);
                if (type <= Event.SeatRemoved) continue;
                var ptr = ei_event_get_device(ev);
                if (type is Event.Added or Event.Removed or Event.Paused or Event.Resumed) DevicesChanged = true;
                if (type == Event.Added)
                {
                    var d = devices[ei_device_ref(ptr)] = new();
                    if (!host && ei_device_has_capability(ptr, Cap.Absolute) != 0)
                    {
                        for (nuint i = 0; ei_device_get_region(ptr, i) is var region && region != 0; i++)
                            d.Regions.Add(new(checked((int)ei_region_get_x(region)), checked((int)ei_region_get_y(region)),
                                checked((int)ei_region_get_width(region)), checked((int)ei_region_get_height(region))));
                    }
                    continue;
                }
                if (!devices.TryGetValue(ptr, out var device)) continue;
                switch (type)
                {
                    case Event.Removed:
                        devices.Remove(ptr);
                        ei_device_unref(ptr);
                        break;
                    case Event.Resumed: device.Ready = true; break;
                    case Event.Paused:
                        device.Sending = device.Ready = false;
                        device.Capture = null;
                        break;
                    case Event.Start:
                        device.Capture = ei_event_emulating_get_sequence(ev);
                        device.Dx = device.Dy = device.ScrollX = device.ScrollY = 0;
                        device.Discrete = false;
                        break;
                    case Event.Stop: device.Capture = null; break;
                    default:
                        if (host && device.Capture is uint sequence && capture != null)
                            Receive(ev, type, device, sequence, capture);
                        break;
                }
            }
            finally { ei_event_unref(ev); }
        }
    }
    static void Receive(nint ev, Event type, Device d, uint seq, Action<uint, Frame> send)
    {
        switch (type)
        {
            case Event.Motion:
                d.Dx += ei_event_pointer_get_dx(ev); d.Dy += ei_event_pointer_get_dy(ev);
                int x = (int)d.Dx, y = (int)d.Dy;
                d.Dx -= x; d.Dy -= y;
                if (x != 0 || y != 0) send(seq, new(Op.Move, x, y));
                break;
            case Event.Key:
                var scan = KeyMap.FromX((int)ei_event_keyboard_get_key(ev) + 8);
                if (scan != 0) send(seq, new(Op.Key, scan, ei_event_keyboard_get_key_is_press(ev)));
                break;
            case Event.Button:
                int button = (int)ei_event_button_get_button(ev) - 271;
                if (button is >= 1 and <= 5) send(seq, new(Op.Button, button, ei_event_button_get_is_press(ev)));
                break;
            case Event.Delta:
                d.ScrollX += ei_event_scroll_get_dx(ev) * 12;
                d.ScrollY += ei_event_scroll_get_dy(ev) * 12;
                break;
            case Event.Discrete:
                d.Discrete = true;
                Scroll(ei_event_scroll_get_discrete_dx(ev), ei_event_scroll_get_discrete_dy(ev));
                break;
            case Event.Frame:
                // Some devices report both v120 and continuous scroll for one tick.
                if (!d.Discrete) Scroll((int)Math.Round(d.ScrollX), (int)Math.Round(d.ScrollY));
                d.Discrete = false; d.ScrollX = d.ScrollY = 0;
                break;
        }
        void Scroll(int dx, int dy)
        {
            if (dx != 0) send(seq, new(Op.Wheel, Math.Clamp(dx, -12000, 12000), 1));
            if (dy != 0) send(seq, new(Op.Wheel, -Math.Clamp(dy, -12000, 12000)));
        }
    }
    public void Inject(Frame f)
    {
        nint ptr = 0;
        PointI dest = default;
        if (f.Op == Op.Move)
        {
            long distance = long.MaxValue;
            foreach (var (id, dev) in devices)
            {
                if (!dev.Ready) continue;
                foreach (var region in dev.Regions)
                {
                    var p = region.Clamp(f.A, f.B);
                    long dx = p.X - f.A, dy = p.Y - f.B;
                    long squared = dx * dx + dy * dy;
                    if (squared < distance) { distance = squared; ptr = id; dest = p; }
                }
            }
        }
        else ptr = Find(f.Op switch { Op.Key => Cap.Keyboard, Op.Button => Cap.Button, Op.Wheel => Cap.Scroll, _ => throw new InvalidDataException() });
        if (ptr == 0)
        {
            if (f.Op == Op.Wheel) return;
            throw new IOException("Wayland input device unavailable.");
        }
        if (!devices[ptr].Sending)
        {
            ei_device_start_emulating(ptr, ++nextSequence);
            devices[ptr].Sending = true;
        }
        switch (f.Op)
        {
            case Op.Move: ei_device_pointer_motion_absolute(ptr, dest.X, dest.Y); break;
            case Op.Key: ei_device_keyboard_key(ptr, (uint)(KeyMap.ToX(f.A) - 8), (byte)f.B); break;
            case Op.Button: ei_device_button_button(ptr, (uint)(271 + f.A), (byte)f.B); break;
            case Op.Wheel: ei_device_scroll_discrete(ptr, f.B == 1 ? f.A : 0, f.B == 0 ? -f.A : 0); break;
        }
        ei_device_frame(ptr, ei_now(context));
    }
    public void Finish()
    {
        foreach (var (ptr, d) in devices)
        {
            if (!d.Sending) continue;
            ei_device_stop_emulating(ptr);
            d.Sending = false;
        }
    }
    public void Dispose()
    {
        Finish();
        foreach (var ptr in devices.Keys) ei_device_unref(ptr);
        devices.Clear();
        if (context != 0) ei_unref(context);
        context = 0;
    }
}
