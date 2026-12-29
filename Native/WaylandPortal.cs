using Microsoft.Win32.SafeHandles;
using System.Collections.Concurrent;
using Tmds.DBus.Protocol;
using V = Tmds.DBus.Protocol.VariantValue;
using Values = System.Collections.Generic.Dictionary<string, Tmds.DBus.Protocol.VariantValue>;

namespace GlideDesk;

internal record PortalEvent(string Signal, uint Activation = 0, uint Barrier = 0, double? X = null, double? Y = null);

/// Each connection owns exactly one desktop portal session. Losing the bus
/// or revoking permission must terminate the corresponding input session.
internal sealed class WaylandPortal(bool host) : IDisposable
{
    const string Service = "org.freedesktop.portal.Desktop", Path = "/org/freedesktop/portal/desktop";
    const string Capture = "org.freedesktop.portal.InputCapture", Remote = "org.freedesktop.portal.RemoteDesktop";
    const string RequestApi = "org.freedesktop.portal.Request", SessionApi = "org.freedesktop.portal.Session";
    readonly string api = host ? Capture : Remote;
    readonly Connection bus = new(Address.Session ?? throw new IOException("No desktop session bus. Start GlideDesk in your Wayland session."));
    readonly List<IDisposable> subscriptions = [];
    readonly CancellationTokenSource closed = new();
    public CancellationToken Closed => closed.Token;
    public readonly ConcurrentQueue<PortalEvent> Events = new();
    public uint ZoneSet { get; private set; }
    public ScreenRect[] Zones { get; private set; } = [];
    string session = "";
    volatile bool disposed;
    bool enabled;
    static string Token() => "glide_" + Guid.NewGuid().ToString("N");

    MessageBuffer Method(string member, Values options, Barrier[]? barriers = null)
    {
        using var w = bus.GetMessageWriter();
        bool create = member is "CreateSession" or "CreateSession2";
        bool parent = member == "Start" || host && member == "CreateSession";
        string signature = (create ? "" : "o") + (parent ? "s" : "") + "a{sv}" + (barriers != null ? "aa{sv}u" : "");
        w.WriteMethodCallHeader(Service, Path, api, member, signature);
        if (!create) w.WriteObjectPath(session);
        if (parent) w.WriteString("");
        w.WriteDictionary(options);
        if (barriers != null)
        {
            var list = w.WriteArrayStart(DBusType.Array);
            foreach (var b in barriers)
                w.WriteDictionary(new Values { { "barrier_id", b.Id }, { "position", V.Struct(b.X1, b.Y1, b.X2, b.Y2) } });
            w.WriteArrayEnd(list);
            w.WriteUInt32(ZoneSet);
        }
        return w.CreateMessage();
    }
    MessageBuffer VersionRequest()
    {
        using var w = bus.GetMessageWriter();
        w.WriteMethodCallHeader(Service, Path, "org.freedesktop.DBus.Properties", "Get", "ss");
        w.WriteString(api); w.WriteString("version");
        return w.CreateMessage();
    }
    MessageBuffer CloseRequest(string path, string iface)
    {
        using var w = bus.GetMessageWriter();
        w.WriteMethodCallHeader(Service, path, iface, "Close");
        return w.CreateMessage();
    }
    // Subscribe before calling the portal. An immediate response is legal.
    async Task<Values> Request(string member, Values options, CancellationToken ct, Barrier[]? barriers = null)
    {
        string token = Token();
        options["handle_token"] = token;
        string expected = Path + "/request/" + bus.UniqueName![1..].Replace('.', '_') + "/" + token;
        var done = new TaskCompletionSource<Values>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var match = await bus.AddMatchAsync(new MatchRule
        {
            Sender = Service,
            Type = MessageType.Signal,
            Interface = RequestApi,
            Member = "Response",
            Path = expected
        }, static (msg, _) =>
        {
            var r = msg.GetBodyReader();
            return (Code: r.ReadUInt32(), Data: r.ReadDictionaryOfStringToVariantValue());
        }, (err, result, _, _) =>
        {
            if (err != null) done.TrySetException(err);
            else if (result.Code == 0) done.TrySetResult(result.Data);
            else done.TrySetException(new IOException(result.Code == 1 ? "Wayland permission was declined." : $"The Wayland portal refused {member}."));
        }, flags: ObserverFlags.None, emitOnCapturedContext: false);
        string handle = await bus.CallMethodAsync(Method(member, options, barriers),
            static (m, _) => m.GetBodyReader().ReadObjectPathAsString()).WaitAsync(TimeSpan.FromSeconds(8), ct);
        if (handle != expected) throw new IOException("Unexpected Wayland portal request handle.");
        try { return await done.Task.WaitAsync(TimeSpan.FromSeconds(barriers == null ? 120 : 8), ct); }
        finally
        {
            if (!done.Task.IsCompleted) bus.TrySendMessage(CloseRequest(handle, RequestApi));
        }
    }
    static string SessionPath(Values reply)
    {
        var value = reply["session_handle"];
        return value.Type == VariantValueType.ObjectPath ? value.GetObjectPathAsString() : value.GetString();
    }
    public async Task<SafeFileHandle> Open(PairStore? store, CancellationToken ct)
    {
        await bus.ConnectAsync().AsTask().WaitAsync(ct);
        _ = WatchBus();
        var version = await bus.CallMethodAsync(VersionRequest(), static (m, _) => m.GetBodyReader().ReadVariantValue().GetUInt32()).WaitAsync(ct);
        if (!host && version < 2) throw new IOException("The Wayland RemoteDesktop portal needs version 2 with EIS support.");
        Values create = new() { { "session_handle_token", Token() } };
        Values result;
        if (host && version >= 2)
            result = await bus.CallMethodAsync(Method("CreateSession2", create), static (m, _) => m.GetBodyReader().ReadDictionaryOfStringToVariantValue()).WaitAsync(ct);
        else
        {
            if (host) create["capabilities"] = 3u;
            result = await Request("CreateSession", create, ct);
        }
        session = SessionPath(result);
        subscriptions.Add(await bus.AddMatchAsync(new MatchRule
        {
            Sender = Service,
            Type = MessageType.Signal,
            Interface = SessionApi,
            Path = session,
            Member = "Closed"
        }, static (_, _) => true, (_, _, _, _) => Revoke(), flags: ObserverFlags.None, emitOnCapturedContext: false));
        using var life = CancellationTokenSource.CreateLinkedTokenSource(ct, Closed);
        var token = life.Token;
        if (version >= 2)
        {
            var selection = new Values { { host ? "capabilities" : "types", 3u } };
            if (store != null)
            {
                selection["persist_mode"] = 2u;
                if (store.PortalToken(host) is { Length: > 0 } prior) selection["restore_token"] = prior;
            }
            if (!host) await Request("SelectDevices", selection, token);
            result = await Request("Start", host ? selection : new(), token);
            if (store != null) store.SavePortalToken(host, result.TryGetValue("restore_token", out var restore) ? restore.GetString() : "");
        }
        if (!result.TryGetValue(host ? "capabilities" : "devices", out var granted) || (granted.GetUInt32() & 3) != 3)
            throw new IOException("Allow both keyboard and pointer access in the Wayland permission dialog.");
        if (host)
        {
            subscriptions.Add(await bus.AddMatchAsync(new MatchRule
            {
                Sender = Service,
                Type = MessageType.Signal,
                Interface = Capture,
                Path = Path
            }, static (msg, _) =>
            {
                var r = msg.GetBodyReader();
                return (Session: r.ReadObjectPathAsString(), Signal: msg.MemberAsString ?? "", Options: r.ReadDictionaryOfStringToVariantValue());
            }, (err, e, _, _) =>
            {
                if (err != null) { Revoke(); return; }
                if (e.Session != session) return;
                try
                {
                    uint Number(string k) => e.Options.TryGetValue(k, out var n) ? n.GetUInt32() : 0;
                    bool point = e.Options.TryGetValue("cursor_position", out var pos);
                    Events.Enqueue(new(e.Signal, Number("activation_id"), Number("barrier_id"),
                        point ? pos.GetItem(0).GetDouble() : null, point ? pos.GetItem(1).GetDouble() : null));
                }
                catch { Revoke(); }
            }, flags: ObserverFlags.None, emitOnCapturedContext: false));
            await RefreshZones(token);
        }
        return await bus.CallMethodAsync(Method("ConnectToEIS", new()),
            static (m, _) => m.GetBodyReader().ReadHandle<SafeFileHandle>()).WaitAsync(token)
            ?? throw new IOException("The desktop portal returned an invalid EIS connection.");
    }
    public async Task RefreshZones(CancellationToken ct)
    {
        var info = await Request("GetZones", new(), ct);
        ZoneSet = info["zone_set"].GetUInt32();
        var items = info["zones"];
        Zones = Enumerable.Range(0, items.Count).Select(i =>
        {
            var z = items.GetItem(i);
            return new ScreenRect(z.GetItem(2).GetInt32(), z.GetItem(3).GetInt32(),
                checked((int)z.GetItem(0).GetUInt32()), checked((int)z.GetItem(1).GetUInt32()));
        }).ToArray();
        if (Zones.Length == 0 || Zones.Any(z => !z.Valid)) throw new IOException("Wayland reported no usable screen zones.");
    }
    public async Task SetEdges(Barrier[] barriers, CancellationToken ct)
    {
        // GNOME 46 keeps the session enabled even after an empty barrier set.
        // Disable explicitly before changing the layout or pausing.
        if (enabled)
        {
            await bus.CallMethodAsync(Method("Disable", new())).WaitAsync(TimeSpan.FromSeconds(4), ct);
            enabled = false;
        }
        var result = await Request("SetPointerBarriers", new(), ct, barriers);
        if (result.TryGetValue("failed_barriers", out var failed) && failed.Count > 0)
            throw new IOException("Wayland rejected a screen edge. Reconnect after checking your display layout.");
        if (barriers.Length > 0)
        {
            await bus.CallMethodAsync(Method("Enable", new())).WaitAsync(TimeSpan.FromSeconds(4), ct);
            enabled = true;
        }
    }
    public void Release(uint id, PointI point)
    {
        if (Closed.IsCancellationRequested) return;
        var args = new Values { { "activation_id", id }, { "cursor_position", V.Struct((double)point.X, (double)point.Y) } };
        bus.CallMethodAsync(Method("Release", args)).WaitAsync(TimeSpan.FromSeconds(2), Closed).GetAwaiter().GetResult();
    }
    async Task WatchBus() { try { await bus.DisconnectedAsync(); } catch { } finally { Revoke(); } }
    void Revoke() { if (!disposed) closed.Cancel(); }
    public void Dispose()
    {
        disposed = true;
        try
        {
            if (session.Length > 0 && !Closed.IsCancellationRequested) bus.TrySendMessage(CloseRequest(session, SessionApi));
        }
        catch (Exception) { }
        foreach (var item in subscriptions) item.Dispose();
        bus.Dispose();
    }
}
internal readonly record struct Barrier(uint Id, Edge Side, int X1, int Y1, int X2, int Y2)
{
    // Give each newly installed barrier a fresh id. A queued activation for
    // the old layout cannot then be mistaken for a different peer.
    public static readonly IEqualityComparer<Barrier> Geometry = EqualityComparer<Barrier>.Create(
        (a, b) => (a with { Id = 0 }) == (b with { Id = 0 }), b => (b with { Id = 0 }).GetHashCode());
}
