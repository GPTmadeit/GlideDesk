using System.Buffers.Binary;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace GlideDesk;

public record Request(string Name, string Address, string Code, bool Hosting)
{
    public bool Remember { get; set; } = true;
    public bool Launch { get; set; } = true;
}

public static class Wire
{
    public const int Port = 41873;
    public const int MaxText = 65536;
    public static byte[] CreateIdentity()
    {
        using var rsa = RSA.Create(3072);
        var request = new CertificateRequest("CN=GlideDesk", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-10), DateTimeOffset.UtcNow.AddYears(10));
        return cert.Export(X509ContentType.Pfx);
    }
    public static X509Certificate2 Identity()
    {
        var pfx = CreateIdentity();
        try { return X509CertificateLoader.LoadPkcs12(pfx, null); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    // Both self-signed endpoint certificates must be proven in the TLS handshake.
    // They are untrusted until BOTH humans approve their joint fingerprint.
    public static async Task<string> Authenticate(SslStream stream, bool host, X509Certificate2 me, CancellationToken ct)
    {
        static bool Present(object obj, X509Certificate? cert, X509Chain? chain, SslPolicyErrors errors)
            => cert != null && (errors & SslPolicyErrors.RemoteCertificateNotAvailable) == 0;
        var protocols = OperatingSystem.IsMacOS() ? SslProtocols.Tls12 : SslProtocols.Tls12 | SslProtocols.Tls13;
        if (host) await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = me,
            ClientCertificateRequired = true,
            RemoteCertificateValidationCallback = Present,
            EnabledSslProtocols = protocols,
            AllowRenegotiation = false,
            AllowTlsResume = false
        }, ct);
        else await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "GlideDesk",
            ClientCertificates = new X509CertificateCollection { me },
            LocalCertificateSelectionCallback = (_, _, _, _, _) => me,
            RemoteCertificateValidationCallback = Present,
            EnabledSslProtocols = protocols,
            AllowRenegotiation = false,
            AllowTlsResume = false
        }, ct);
        if (!stream.IsMutuallyAuthenticated || !stream.IsEncrypted || stream.RemoteCertificate == null)
            throw new AuthenticationException("Mutual TLS required.");
        var a = me.GetCertHash(HashAlgorithmName.SHA256);
        var b = stream.RemoteCertificate.GetCertHash(HashAlgorithmName.SHA256);
        var hash = SHA256.HashData(host ? [.. a, .. b] : [.. b, .. a]);
        return string.Join(" ", Enumerable.Range(0, 8).Select(i => Convert.ToHexString(hash, i * 2, 2)));
    }

    public static async Task Write(Stream s, Frame f, CancellationToken ct)
    {
        var len = f.Text == null ? 0 : Encoding.UTF8.GetByteCount(f.Text);
        if (len > MaxText) throw new InvalidDataException();
        byte[] buf = new byte[13 + len];
        buf[0] = (byte)f.Op;
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(1), f.A);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(5), f.B);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(9), len);
        if (len > 0) Encoding.UTF8.GetBytes(f.Text!, buf.AsSpan(13));
        await s.WriteAsync(buf, ct);
    }
    public static async Task<Frame> Read(Stream s, CancellationToken ct)
    {
        byte[] head = new byte[13];
        await s.ReadExactlyAsync(head, ct);
        var op = (Op)head[0];
        int len = BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(9));
        if (!Enum.IsDefined(op) || len < 0 || len > (op switch { Op.Hello => 128, Op.Text => MaxText, _ => 0 }))
            throw new InvalidDataException("Invalid message.");
        string? text = null;
        if (len != 0)
        {
            byte[] bytes = new byte[len];
            await s.ReadExactlyAsync(bytes, ct);
            text = new UTF8Encoding(false, true).GetString(bytes);
        }
        return new(op, BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(1)),
            BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(5)), text);
    }
    public static string Name(string value)
    {
        string name = new(value.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.').Take(32).ToArray());
        return name.Length == 0 ? "Computer" : name;
    }
}

public sealed class Peer(string name, string address, ScreenRect screen, Stream stream, CancellationToken parent)
    : ITarget, IDisposable
{
    readonly CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(parent);
    readonly SemaphoreSlim signal = new(0);
    readonly LinkedList<Frame> pending = [];
    public string Pin { get; init; } = "";
    public string Name => name;
    public string Address => address;
    public ScreenRect Screen => screen;
    public volatile bool Share;
    public volatile int Latency = -1;
    public bool Alive => !stop.IsCancellationRequested;
    public void Close() => stop.Cancel();
    long textDeadline;
    public void ArmText() => Interlocked.Exchange(ref textDeadline, Environment.TickCount64 + 2500);
    public bool CanReceiveText() => Interlocked.Exchange(ref textDeadline, 0) > Environment.TickCount64;
    public bool Send(Frame f)
    {
        lock (pending)
        {
            if (!Alive) return false;
            if (f.Op == Op.Leave && Share) ArmText();
            // Never reorder a move relative to a click or keystroke.
            if (f.Op == Op.Move && pending.Last is { Value.Op: Op.Move } last) { last.Value = f; return true; }
            if (pending.Count >= 512) { Close(); return false; }
            pending.AddLast(f);
            signal.Release();
            return true;
        }
    }
    async Task WriteLoop(CancellationToken ct)
    {
        while (true)
        {
            await signal.WaitAsync(ct);
            Frame f;
            lock (pending) { f = pending.First!.Value; pending.RemoveFirst(); }
            await Wire.Write(stream, f, ct);
        }
    }
    long lastPong = Environment.TickCount64;
    async Task Watch(CancellationToken ct)
    {
        while (true)
        {
            if (Environment.TickCount64 - Interlocked.Read(ref lastPong) > 3500)
                throw new IOException("Connection timed out.");
            Send(new(Op.Ping, Environment.TickCount));
            await Task.Delay(700, ct);
        }
    }
    async Task ReadLoop(Action<Frame> handle, CancellationToken ct)
    {
        while (true)
        {
            var f = await Wire.Read(stream, ct);
            ct.ThrowIfCancellationRequested();
            switch (f.Op)
            {
                case Op.Ping: Send(new(Op.Pong, f.A)); break;
                case Op.Pong:
                    Latency = Math.Max(0, unchecked(Environment.TickCount - f.A));
                    Interlocked.Exchange(ref lastPong, Environment.TickCount64); break;
                case Op.Share: Share = f.A == 1; break;
                case Op.Stop: return;
                default: handle(f); break;
            }
        }
    }
    public async Task Run(Action<Frame> handle)
    {
        Interlocked.Exchange(ref lastPong, Environment.TickCount64);
        var ct = stop.Token;
        var tasks = new[] { WriteLoop(ct), Watch(ct), ReadLoop(handle, ct) };
        try { await await Task.WhenAny(tasks); }
        finally
        {
            Close();
            try { await Task.WhenAll(tasks); } catch { }
        }
    }
    public void Dispose() => Close();
}
