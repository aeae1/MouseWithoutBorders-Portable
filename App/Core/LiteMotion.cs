// Licensed under the MIT license.
using System;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace MouseWithoutBorders.Core;

// A fresh pair of directional secrets for every authenticated TCP socket.
// Neither the TCP encryption key nor a key from a previous session is used for GCM.
internal sealed class MotionCodec : IDisposable
{
    internal const int Size = 44;
    internal const int Probe = 1, Echo = 2, Position = 3;
    private readonly AesGcm cipher;
    private ulong counter;
    private static ReadOnlySpan<byte> Context => "MWB Lite motion v1"u8;

    internal MotionCodec(byte[] direction, byte[] reverse)
    {
        byte[] key = HKDF.DeriveKey(HashAlgorithmName.SHA256, direction, 32, reverse, Context.ToArray());
        cipher = new AesGcm(key, 16);
        CryptographicOperations.ZeroMemory(key);
    }

    // This instance has one writer, or one reader, never both.
    internal void Seal(Span<byte> bytes, int kind, int epoch, int x, int y)
    {
        Span<byte> plain = stackalloc byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(plain, kind);
        BinaryPrimitives.WriteInt32LittleEndian(plain[4..], epoch);
        BinaryPrimitives.WriteInt32LittleEndian(plain[8..], x);
        BinaryPrimitives.WriteInt32LittleEndian(plain[12..], y);
        bytes[..4].Clear();
        BinaryPrimitives.WriteUInt64BigEndian(bytes[4..], checked(++counter));
        cipher.Encrypt(bytes[..12], plain, bytes.Slice(12, 16), bytes[28..], Context);
    }

    internal bool Open(ReadOnlySpan<byte> bytes, out int kind, out int epoch, out MOUSEDATA point)
    {
        kind = epoch = 0;
        point = default;
        if (bytes.Length != Size || BinaryPrimitives.ReadInt32LittleEndian(bytes) != 0) return false;
        ulong next = BinaryPrimitives.ReadUInt64BigEndian(bytes[4..]);
        if (next <= counter) return false;
        Span<byte> plain = stackalloc byte[16];
        try { cipher.Decrypt(bytes[..12], bytes.Slice(12, 16), bytes[28..], plain, Context); }
        catch (CryptographicException) { return false; }
        counter = next;
        kind = BinaryPrimitives.ReadInt32LittleEndian(plain);
        epoch = BinaryPrimitives.ReadInt32LittleEndian(plain[4..]);
        point.X = BinaryPrimitives.ReadInt32LittleEndian(plain[8..]);
        point.Y = BinaryPrimitives.ReadInt32LittleEndian(plain[12..]);
        point.dwFlags = WM.WM_MOUSEMOVE;
        return kind is Probe or Echo || (kind == Position && InputQueue.Absolute(point));
    }
    public void Dispose() => cipher.Dispose();
}

internal sealed class LiteMotion : IDisposable
{
    private readonly Socket udp;
    private readonly MotionCodec sender, receiver;
    private readonly Action<int, MOUSEDATA> deliver;
    private readonly LiteLink link;
    private readonly IPEndPoint peer;
    private long lastEcho = -5000;
    private readonly ProbeHistory probes = new(750);
    internal ProbeHistory TransferFeedback => CanReceive ? probes : null;
    internal ProbeHistory.Snapshot Checks(double now) => probes.Read(now);
    private long lastProbe = -5000;
    private volatile bool stopped, connected;
    private int enabled;
    internal bool CanReceive => !stopped && connected && Volatile.Read(ref enabled) != 0;
    internal bool Ready => CanReceive && Environment.TickCount64 - Interlocked.Read(ref lastEcho) < 950;
    internal int Port { get; }
    internal int RemotePort { get; private set; }
    internal LiteMotion(Socket tcp, byte[] outbound, byte[] inbound, Action<int, MOUSEDATA> deliver, LiteLink link = null)
    {
        this.deliver = deliver;
        this.link = link;
        // A dual-mode TCP client can report ::ffff:127.0.0.1 while the
        // accepted endpoint is IPv4. Bind UDP in the effective family.
        static IPEndPoint Normalize(IPEndPoint ip) => ip.Address.IsIPv4MappedToIPv6
            ? new IPEndPoint(ip.Address.MapToIPv4(), ip.Port) : ip;
        peer = Normalize((IPEndPoint)tcp.RemoteEndPoint);
        var local = Normalize((IPEndPoint)tcp.LocalEndPoint);
        sender = new(outbound, inbound);
        receiver = new(inbound, outbound);
        udp = new Socket(local.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            udp.Bind(new IPEndPoint(local.Address, 0));
            Port = ((IPEndPoint)udp.LocalEndPoint).Port;
        }
        catch { udp.Dispose(); sender.Dispose(); receiver.Dispose(); throw; }
    }

    // No UDP traffic until an encrypted TCP capability exchange with a paired Lite peer.
    internal void Configure(int port)
    {
        if (stopped) return;
        if (port == 0 || (connected && port != RemotePort))
        {
            if (Interlocked.Exchange(ref enabled, 0) != 0) probes.Reset();
            Interlocked.Exchange(ref lastEcho, -5000);
            return;
        }
        if (port is < 1024 or > 65535) return;
        if (!connected)
        {
            udp.Connect(new IPEndPoint(peer.Address, port));
            RemotePort = port;
            connected = true;
            _ = Task.Run(Listen);
        }
        Volatile.Write(ref enabled, 1);
    }

    internal void Tick()
    {
        long now = Environment.TickCount64;
        if (!connected || Volatile.Read(ref enabled) == 0 || now - lastProbe < (Ready ? 300 : 750)) return;
        lastProbe = now;
        Send(MotionCodec.Probe, probes.Begin(ProbeHistory.Clock), default);
    }

    internal bool Move(int epoch, MOUSEDATA m) => Ready && Send(MotionCodec.Position, epoch, m);

    // Diagnostic probes use the existing encrypted UDP connection and unused
    // probe coordinates. They never enter the normal readiness calculations.
    internal void ProbeTransfer(int session, int sequence)
    {
        if (Ready) Send(MotionCodec.Probe, sequence,
            new MOUSEDATA { X = TransferProbes.Request, Y = session }, diagnostic: true);
    }

    private bool Send(int kind, int epoch, MOUSEDATA point, bool diagnostic = false)
    {
        lock (sender)
        {
            if (stopped) return false;
            Span<byte> bytes = stackalloc byte[MotionCodec.Size];
            sender.Seal(bytes, kind, epoch, point.X, point.Y);
            try { return udp.Send(bytes) == bytes.Length; }
            catch (SocketException) { if (!diagnostic) Interlocked.Exchange(ref lastEcho, -5000); return false; }
            catch (ObjectDisposedException) { return false; }
        }
    }

    private async Task Listen()
    {
        byte[] buffer = new byte[MotionCodec.Size + 1];
        try
        {
            while (!stopped)
            {
                int size;
                try { size = await udp.ReceiveAsync(buffer.AsMemory(), SocketFlags.None).ConfigureAwait(false); }
                catch (SocketException) when (!stopped) { await Task.Delay(100).ConfigureAwait(false); continue; }
                if (Volatile.Read(ref enabled) == 0 || !receiver.Open(buffer.AsSpan(0, size), out int kind, out int epoch, out var point)) continue;
                if (kind != MotionCodec.Position && point.X == TransferProbes.Request)
                {
                    if (TransferProbes.Datagram(link, point.Y, epoch, kind == MotionCodec.Echo))
                        Send(MotionCodec.Echo, epoch, point, diagnostic: true);
                }
                else if (kind == MotionCodec.Probe) Send(MotionCodec.Echo, epoch, default);
                else if (kind == MotionCodec.Echo)
                {
                    if (probes.Reply(epoch, ProbeHistory.Clock, out _))
                        Interlocked.Exchange(ref lastEcho, Environment.TickCount64);
                }
                // An authenticated position does not depend on replies to our
                // own probes. Only the sender needs proof of its outbound path.
                else if (CanReceive) deliver(epoch, point);
            }
        }
        catch (Exception e) when (stopped || e is SocketException or ObjectDisposedException) { }
        catch (Exception e) { Logger.Log("UDP disabled for this session: " + e.Message); }
        finally { Interlocked.Exchange(ref lastEcho, -5000); receiver.Dispose(); }
    }

    public void Dispose()
    {
        lock (sender)
        {
            if (stopped) return;
            stopped = true;
            udp.Dispose();
            sender.Dispose();
            if (!connected) receiver.Dispose();
        }
    }
}
