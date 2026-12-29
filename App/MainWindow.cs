using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using System.Net;
using System.Text.Json;

namespace GlideDesk;

public partial class MainWindow : Window
{
    sealed record NetworkChoice(string Ip)
    {
        public override string ToString()
        {
            try
            {
                var name = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                    .FirstOrDefault(n => n.GetIPProperties().UnicastAddresses.Any(a => a.Address.ToString() == Ip))?.Name;
                return string.IsNullOrEmpty(name) ? Ip : (name.Length > 16 ? name[..15] + "…" : name) + "  ·  " + Ip;
            }
            catch { return Ip; }
        }
    }
    bool host = true, closing, pendingClose;
    Session? session;
    Task? work;
    TaskCompletionSource<bool>? answer;
    readonly Options options = new();
    readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromMilliseconds(230) };
    sealed record Settings(int Delay, int Speed, bool Corners);
    static readonly string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "GlideDesk");
    static readonly string file = Path.Combine(folder, "settings.json");
    public MainWindow()
    {
        InitializeComponent();
        InitPreferences();
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<Settings>(File.ReadAllText(file)) is { } p)
            { Dwell.Value = Math.Clamp(p.Delay, 0, 500); Speed.Value = Math.Clamp(p.Speed, 25, 200); Corners.IsChecked = p.Corners; }
        }
        catch { }
        if (OperatingSystem.IsMacOS()) { ControlKey.Text = "Control"; AltKey.Text = "Option"; }
        HostTab.Click += (_, _) => Choose(true);
        JoinTab.Click += (_, _) => Choose(false);
        Rescan.Click += (_, _) => Search();
        Machines.SelectionChanged += (_, _) => Refresh();
        Manual.Click += (_, _) =>
        {
            manual = !manual; SetMessage(""); Refresh();
            if (manual) { CancelSearch(); Destination.Focus(); } else Search();
        };
        Help.Click += (_, _) => ShowHelp();
        Primary.Click += (_, _) => StartOrStop();
        if (WaylandDevice.IsWayland)
        {
            KeyDown += (_, e) =>
            {
                if (session != null && !host && e.Key == Avalonia.Input.Key.Escape &&
                    e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control | Avalonia.Input.KeyModifiers.Alt))
                {
                    e.Handled = true;
                    StartOrStop();
                }
            };
        }
        Pause.Click += (_, _) => { options.Paused = !options.Paused; Refresh(); };
        Dwell.ValueChanged += (_, _) => UpdateOptions();
        Speed.ValueChanged += (_, _) => UpdateOptions();
        Corners.IsCheckedChanged += (_, _) => UpdateOptions();
        ShareText.IsCheckedChanged += (_, _) =>
        {
            options.Clipboard = ShareText.IsChecked == true;
            session?.SetSharing(options.Clipboard);
            Refresh();
        };
        Confirm.Click += (_, _) => CloseModal(true);
        Decline.Click += (_, _) => CloseModal(false);
        RemovePeer.Click += (_, _) => { if (picked != null) session?.Disconnect(picked); picked = null; Refresh(); };
        Closing += async (_, e) =>
        {
            if (closing) return;
            if (session != null && work is { IsCompleted: false } task)
            {
                e.Cancel = true; if (pendingClose) return; pendingClose = true; session.Stop(); CloseModal(false);
                await task;
                closing = true; Close();
            }
        };
        Closed += (_, _) =>
        {
            poll.Stop(); CancelSearch(); badge?.Close();
            try
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(file, JsonSerializer.Serialize(new Settings(options.Dwell, options.Speed, options.Corners)));
            }
            catch { }
        };
        UpdateOptions();
        Choose(true);
        poll.Tick += (_, _) =>
        {
            Refresh();
            if (!host && !manual && session == null && IsActive && scan == null && !Machines.IsVisible
                && Environment.TickCount64 > nextSearch && !Overlay.IsVisible) Search();
        };
        poll.Start();
    }
    void UpdateOptions()
    {
        options.Dwell = (int)Dwell.Value; options.Speed = (int)Speed.Value;
        options.Corners = Corners.IsChecked == true;
        DelayValue.Text = options.Dwell + " ms";
        SpeedValue.Text = options.Speed + "%";
    }
    void Choose(bool main)
    {
        host = main; manual = false; CancelSearch();
        preferred = null; picked = null;
        if (host)
        {
            try { Addresses.ItemsSource = Session.Addresses().Select(a => new NetworkChoice(a.ToString())).ToArray(); Addresses.SelectedIndex = 0; }
            catch { SetMessage("No network interface available."); }
        }
        HostTab.Classes.Set("current", main);
        JoinTab.Classes.Set("current", !main);
        Addresses.IsVisible = main; Destination.IsVisible = !main;
        SwitchControls.IsVisible = main;
        AddressTitle.Text = main ? "Network interface" : "Host address";
        EscapeLabel.Text = main ? "Return to this computer" :
            WaylandDevice.IsWayland ? "Disconnect with this window focused" : "Disconnect from the host";
        SetMessage(""); Refresh(); if (!main) Search();
    }
    void SetMessage(string text)
    {
        Message.Text = text;
        Message.IsVisible = !string.IsNullOrEmpty(text);
    }
    void Refresh()
    {
        SyncStartup();
        bool running = session != null;
        Dictionary<Edge, Peer> peers = session?.Snapshot() ?? [];
        RolePicker.IsEnabled = !running;
        Addresses.IsEnabled = Destination.IsEnabled = !running;
        Manual.IsVisible = !host && !running;
        AddressTitle.IsVisible = host || manual;
        Destination.IsVisible = !host && manual;
        Browse.IsVisible = !host && !manual;
        Machines.IsEnabled = !running;
        Rescan.IsVisible = !running;
        Manual.Content = manual ? "Find nearby computers" : "Enter an IP address instead";
        Primary.IsEnabled = host || manual || running || Machines.SelectedItem != null;
        UpdateBadge(host ? session?.Focus : null);
        Primary.Content = running ? (host ? "Stop sharing" : "Disconnect") : (host ? "Start sharing" : "Connect");
        Primary.Classes.Set("primary", !running); Primary.Classes.Set("stop", running);
        Pause.IsVisible = host && running; Pause.Content = options.Paused ? "Resume" : "Pause";
        RoleText.Text = host ?
            running ? "Visible as " + Wire.Name(Environment.MachineName) + ". Choose this name on the other computer." : "Share this keyboard and mouse as " + Wire.Name(Environment.MachineName) + "." :
            "Let a trusted host control this computer’s mouse and keyboard.";
        if (!running) StateLabel.Text = "Sharing off";
        else if (options.Paused) StateLabel.Text = "Paused";
        else if (session!.Focus is { } focus) StateLabel.Text = host ? "Controlling " + focus.Name : "Controlled by " + focus.Name;
        else if (peers.Count > 0) StateLabel.Text = "Connected";
        else StateLabel.Text = host && session.Status.StartsWith("Listening") ? "Ready to pair" : session.Status;
        if (host && session?.Status is string status && status.StartsWith("Listening on ") && Addresses.SelectedItem?.ToString()?.EndsWith(status[13..]) != true)
        {
            var active = new NetworkChoice(status[13..]);
            Addresses.ItemsSource = new[] { active }; Addresses.SelectedItem = active;
        }
        StatusDot.Fill = ColorOf(!running ? "#84939E" : options.Paused ? "#E9BC7B" : "#69E5C3");
        ClipDetail.Text = !options.Clipboard ? "Both computers must allow sharing." :
            peers.Count == 0 ? "Text will be sent on switch, including sensitive text." : peers.Values.Count(p => p.Share) + " of " + peers.Count + " also enabled sharing.";
        if (session != null) SetMessage(startupError ?? session.Notice);
        if (!host && running && peers.Values.FirstOrDefault() is { } current && Machines.SelectedItem is Nearby prev && prev.Address != current.Address)
        {
            Machines.ItemsSource = new[] { new Nearby(current.Name, current.Address) };
            Machines.SelectedIndex = 0;
        }
        DrawLayout(peers);
    }
    async void StartOrStop(bool restore = false)
    {
        if (session != null)
        {
            session.Stop();
            try { store?.Suspend(); } catch (Exception ex) { SetMessage(ex.Message); }
            return;
        }
        if (restore && host && store?.Current.Adapter is string id)
        {
            if (Addresses.ItemsSource is IEnumerable<NetworkChoice> choices)
                Addresses.SelectedItem = choices.FirstOrDefault(a => PairStore.Adapter(a.Ip) == id);
        }
        var address = host ? (Addresses.SelectedItem as NetworkChoice)?.Ip : manual ? Destination.Text?.Trim() : (Machines.SelectedItem as Nearby)?.Address;
        if (!restore && (!IPAddress.TryParse(address, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
            || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.Broadcast)))
        {
            SetMessage(host ? "Connect to a local network and select Host again." : "Enter the host’s IPv4 address, such as 192.168.1.25.");
            return;
        }
        SetMessage("");
        CancelSearch(); options.Paused = false;
        if (restore && !host && store?.Current.LastHost is string pin && store.Get(pin, false) is { } known)
        {
            Machines.ItemsSource = new[] { new Nearby(known.Name, known.Address) };
            Machines.SelectedIndex = 0;
            Machines.IsVisible = true; Searching.IsVisible = false;
        }
        var live = new Session(host, options, Approve, ReadClipboard, WriteClipboard, store: store);
        live.NextEdge = preferred; session = live; Refresh();
        work = Task.Run(() => live.Run(address ?? "", restore));
        await work;
        session = null; options.Paused = false; CloseModal(false);
        if (host && !closing && !pendingClose) Choose(true);
        ShareText.IsChecked = false;
        Refresh(); SetMessage(live.Notice);
        if (!host && !manual && !closing && !pendingClose) Search();
    }
    async Task<string?> ReadClipboard() => await Dispatcher.UIThread.InvokeAsync(async () =>
        Clipboard == null ? null : await Clipboard.TryGetTextAsync());
    async Task WriteClipboard(string t) => await Dispatcher.UIThread.InvokeAsync(async () =>
    {
        if (Clipboard != null && options.Clipboard && session?.Running == true) await Clipboard.SetTextAsync(t);
    });
    async Task<bool> Approve(Request req, CancellationToken ct)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = ct.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (answer == result) CloseModal(false); else result.TrySetResult(false);
        }));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (ct.IsCancellationRequested || closing) { result.TrySetResult(false); return; }
            answer = result;
            pending = req;
            RememberChoices.IsVisible = store != null;
            Remember.IsChecked = req.Remember;
            LoginChoice.IsChecked = req.Launch;
            ModalTitle.Text = "Pair with " + req.Name + "?";
            Body.Text = (req.Hosting ? "This computer will control " : "Allow mouse and keyboard control from ") +
                req.Name + " (" + req.Address + "). Compare all eight groups on both screens.";
            Code.Text = req.Code[..19] + "\n" + req.Code[20..];
            Note.Text = "Only approve if both codes match and you trust the other computer. The request expires in 90 seconds.";
            Confirm.Content = "Codes match"; Decline.IsVisible = CodePanel.IsVisible = true;
            Overlay.IsVisible = true;
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate(); Decline.Focus();
        });
        return await result.Task;
    }
    void ShowHelp()
    {
        RememberChoices.IsVisible = false;
        ModalTitle.Text = "Connect your computers";
        Body.Text = "1. On the computer with your keyboard and mouse, select Host. Choose your local network address and start sharing.\n\n" +
            "2. On the other computer, choose Join. Select the host by name and click Connect. Check that every group in the code matches on both screens before approving.\n\n" +
            "3. Select a connected computer on the host, then select its new edge. Hold the cursor against that edge to switch. Cross back to return.";
        Note.Text = WaylandDevice.IsWayland ?
            "Allow keyboard and pointer access when Wayland asks. On the host, Ctrl + Alt + Esc returns control. On the receiving desktop, click Disconnect or use the shortcut with GlideDesk focused." :
            "Use Ctrl + Alt + Esc to return immediately, or press it on the receiving computer to disconnect. On a Mac, use Control + Option + Esc. Closing GlideDesk ends sharing.";
        CodePanel.IsVisible = Decline.IsVisible = false; Confirm.Content = "Got it"; Overlay.IsVisible = true; Confirm.Focus();
    }
    void CloseModal(bool accept)
    {
        Overlay.IsVisible = false;
        if (pending != null)
        {
            pending.Remember = Remember.IsChecked == true && store != null;
            pending.Launch = LoginChoice.IsChecked == true;
            pending = null;
        }
        answer?.TrySetResult(accept); answer = null;
    }
}
