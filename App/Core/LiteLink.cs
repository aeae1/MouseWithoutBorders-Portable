// Licensed under the MIT license.
using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

internal sealed class LiteLink
{
    // The legacy receiver consumes Hi without changing state. The three
    // integers in its spare payload are a versioned probe, echo and UDP port.
    internal const int Ping = 0x4C495431, Pong = 0x4C495432;
    private readonly SocketStuff owner;
    private readonly TcpSk tcp;
    private readonly InputQueue queue = new();
    private int stopped;
    private long lastReply, lastPing = -10000, maxDelay;
    private readonly long[] outstanding = new long[12];
    private int probeIndex;
    private int remotePort, txEpoch, rxEpoch, buttons;
    private volatile bool capable;
    private volatile int rtt = -1, jitter;
    private volatile LiteMotion motion;
    private long lastCheckpoint, latestAt;
    private DATA latest;
    private long sent, received;
    internal bool Alive => Volatile.Read(ref stopped) == 0 && tcp.Status == SocketStatus.Connected;
    internal string Name => tcp.MachineName;
    internal ID Peer { get; }
    internal PacketWindow Received { get; }
    internal int Reconnects { get; }
    internal int Rtt => rtt;
    internal int Jitter => jitter;
    internal int Delay => (int)Math.Max(queue.Age, Interlocked.Read(ref maxDelay));
    internal long Combined => queue.Combined;
    internal long UdpSent => Interlocked.Read(ref sent);
    internal long UdpReceived => Interlocked.Read(ref received);
    internal bool UdpReady => motion?.Ready == true;
    internal bool Lite => capable;
    internal volatile bool SentInput;
    private bool udpFailed, udpEnabled;

    internal LiteLink(SocketStuff owner, TcpSk tcp, PacketWindow receivedWindow, int reconnects)
    {
        this.owner = owner;
        this.tcp = tcp;
        Peer = (ID)tcp.MachineId;
        Received = receivedWindow;
        Reconnects = reconnects;
    }

    internal void Start() => new System.Threading.Thread(Run) { IsBackground = true, Name = "MWB sender " + Peer }.Start();

    internal bool Post(DATA data)
    {
        if (!Alive) return false;
        if (data.Type is PackageType.Mouse or PackageType.Keyboard) SentInput = true;
        if (queue.Push(data.Snapshot())) return true;
        // Never quietly lose an up event or grow an unlimited backlog.
        Fail();
        return false;
    }

    internal void Stop()
    {
        if (Interlocked.Exchange(ref stopped, 1) != 0) return;
        queue.Stop();
        owner.Hub.Detach(this);
        lock (Received.Gate)
        {
            if (Received.Held.OwnedBy(tcp)) Release();
        }
    }

    private void Fail()
    {
        if (Interlocked.Exchange(ref failing, 1) == 0)
            _ = Task.Run(() =>
            {
                Stop();
                try { tcp.BackingSocket?.Dispose(); }
                catch (Exception e) { Logger.Log(e); }
            });
    }
    private int failing;

    private void Release()
    {
        try
        {
            Received.Held.Release(InputSimulation.SendKey, m => { _ = InputSimulation.SendMouse(m); DragDrop.DragDropStep01(m.dwFlags); });
        }
        catch (Exception error) { Logger.Log(error); }
    }

    // Only authenticated control frames on this exact stream affect its health.
    internal void Control(DATA packet)
    {
        if (packet.Src != Peer || packet.Des != Common.MachineID) return;
        var data = packet.Md;
        if (data.dwFlags == Ping)
        {
            Volatile.Write(ref remotePort, data.Y);
            Post(new DATA { Des = Peer, Type = PackageType.Hi, Md = new MOUSEDATA { dwFlags = Pong, X = data.X } });
        }
        else if (data.dwFlags == Pong)
        {
            long now = Environment.TickCount64;
            // Several probes may be in flight over a high-latency connection.
            // Only count a matching, previously unacknowledged timestamp.
            int sample = -1;
            for (int i = 0; i < outstanding.Length; ++i)
            {
                long stamp = Interlocked.Read(ref outstanding[i]);
                if (stamp <= 0 || unchecked((int)stamp) != data.X) continue;
                if (Interlocked.CompareExchange(ref outstanding[i], 0, stamp) != stamp) continue;
                if (now - stamp <= 3200) sample = (int)(now - stamp);
                break;
            }
            if (sample < 0) return;
            if (rtt >= 0) jitter = (jitter * 3 + Math.Abs(sample - rtt) + 2) / 4;
            rtt = sample;
            Interlocked.Exchange(ref lastReply, now);
            capable = true;
        }
    }

    internal static bool Barrier(PackageType type) => type is PackageType.Mouse or PackageType.Keyboard or PackageType.HideMouse
        or PackageType.MachineSwitched or PackageType.NextMachine or PackageType.ByeBye;

    internal void Receive(DATA packet)
    {
        lock (Received.Gate)
        {
            if (!Alive || !Received.Accept(packet.Id, true)) return;
            rxEpoch = packet.Id;
            if (packet.Type is PackageType.Mouse or PackageType.Keyboard)
            {
                if (packet.Des != Common.MachineID && packet.Des != ID.ALL) return;
                LinkMetrics.Input(packet.Type);
                Received.Held.Track(packet, tcp);
            }
            if (packet.Type is PackageType.HideMouse or PackageType.ByeBye) Release();
            Receiver.Deliver(packet, tcp);
        }
    }

    private void ReceiveMotion(int epoch, MOUSEDATA point)
    {
        lock (Received.Gate)
        {
            if (!Alive || epoch != rxEpoch || !UdpReady || !InputQueue.Absolute(point)) return;
            Interlocked.Increment(ref received);
            LinkMetrics.Input(PackageType.Mouse);
            Receiver.Deliver(new DATA { Type = PackageType.Mouse, Des = Common.MachineID, Src = Peer, Md = point }, tcp);
        }
    }

    private void Run()
    {
        try
        {
            while (Alive)
            {
                long now = Environment.TickCount64;
                if (capable && now - Interlocked.Read(ref lastReply) > 3200) { Fail(); break; }
                if (now - Interlocked.Read(ref lastPing) >= (capable ? 450 : 2000))
                    Pulse(now);
                motion?.Tick();
                if (latest != null && (now - latestAt >= 32 || now - lastCheckpoint >= 120 || !UdpReady)) Checkpoint();
                if (!queue.Take(latest == null ? 100 : 25, out var item))
                {
                    Interlocked.Exchange(ref maxDelay, 0);
                    continue;
                }
                now = Environment.TickCount64;
                long age = now - item.Queued;
                Interlocked.Exchange(ref maxDelay, age);
                if (age >= 1500 && item.Packet.Type is PackageType.Mouse or PackageType.Keyboard) { Fail(); break; }
                if (item.Inline != null)
                {
                    if (!ReferenceEquals(item.Inline, Clipboard.Published?.Bytes) || !Setting.Values.ShareClipboard ||
                        (Common.RunWithNoAdminRight && Setting.Values.OneWayClipboardMode)) continue;
                    foreach (var frame in Clipboard.InlineFrames(item.Inline, item.Packet.Type == PackageType.ClipboardImage, Peer))
                    {
                        if (!Alive) return;
                        Send(frame, now);
                    }
                }
                else Send(item.Packet, now);
            }
        }
        catch (Exception e) { if (Alive) { Logger.Log("Input connection closed: " + e.Message); Fail(); } }
        finally { motion?.Dispose(); Stop(); }
    }

    private void Pulse(long now)
    {
        udpEnabled = Setting.Values.LiteUdp && capable;
        if (!udpEnabled)
        {
            // Preserve the nonce and replay counters through option changes.
            // The UDP socket stays silent until both sides opt in again.
            motion?.Configure(0);
        }
        else if (!udpFailed)
        {
            try
            {
                int port = Volatile.Read(ref remotePort);
                motion ??= new(tcp.BackingSocket, tcp.OutboundSeed, tcp.InboundSeed, ReceiveMotion);
                motion.Configure(port);
            }
            catch (Exception e)
            {
                motion?.Dispose();
                motion = null;
                udpFailed = true;
                Logger.Log("Using TCP for motion: " + e.Message);
            }
        }
        Interlocked.Exchange(ref lastPing, now);
        Interlocked.Exchange(ref outstanding[probeIndex], now);
        probeIndex = (probeIndex + 1) % outstanding.Length;
        owner.TcpSend(tcp, new DATA { Type = PackageType.Hi, Des = Peer,
            Md = new MOUSEDATA { dwFlags = Ping, X = unchecked((int)now), Y = udpEnabled ? motion?.Port ?? 0 : 0 } });
    }

    // A whole inline message occupies just one slot, even for the maximum
    // 65 wire frames. A clipboard burst cannot crowd key releases out.
    internal void PostCopy(byte[] bytes, bool image)
    {
        if (!Alive) return;
        var packet = new DATA { Type = image ? PackageType.ClipboardImage : PackageType.ClipboardText, Des = Peer };
        if (!queue.Push(packet, bytes) && Alive) Logger.Log("Skipped clipboard update while input queue was full.");
    }

    private readonly object clipboardGate = new();
    private (byte[] Bytes, bool Image) pendingClipboard;
    private bool sendingClipboard;

    // A slow previous copy can have only one pending successor.
    internal void QueueClipboard(byte[] bytes, bool image)
    {
        lock (clipboardGate)
        {
            pendingClipboard = (bytes, image);
            if (sendingClipboard) return;
            sendingClipboard = true;
        }
        _ = Task.Run(() =>
        {
            while (true)
            {
                (byte[] Bytes, bool Image) next;
                lock (clipboardGate)
                {
                    next = pendingClipboard;
                    pendingClipboard = default;
                    if (next.Bytes == null || !Alive) { sendingClipboard = false; return; }
                }
                try { Clipboard.PushClipboard(this, next.Bytes, next.Image); }
                catch (Exception e) { Logger.Log(e); }
            }
        });
    }

    private void Checkpoint()
    {
        if (latest == null) return;
        owner.TcpSend(tcp, latest);
        txEpoch = latest.Id;
        latest = null;
        lastCheckpoint = Environment.TickCount64;
    }

    private void Send(DATA packet, long now)
    {
        // Assign in dequeue order. Two simultaneous producers can enter the
        // queue in the reverse of the order in which they created their events.
        packet.Id = Interlocked.Increment(ref Package.PackageID);
        if (InputQueue.Move(packet) && packet.Des == Peer && buttons == 0 && InputQueue.Absolute(packet.Md)
            && motion?.Move(txEpoch, packet.Md) == true)
        {
            latest = packet;
            latestAt = now;
            Interlocked.Increment(ref sent);
            return;
        }
        // The last position precedes every click/key, even on total UDP loss.
        // A late datagram from the previous TCP epoch cannot move the cursor.
        if (Barrier(packet.Type))
        {
            Checkpoint();
            txEpoch = packet.Id;
            if (packet.Type == PackageType.Mouse)
            {
                int b = HeldInput.Button(packet.Md);
                if (b != 0)
                {
                    if (HeldInput.Down(packet.Md.dwFlags)) buttons |= 1 << b;
                    else buttons &= ~(1 << b);
                }
            }
            if (packet.Type == PackageType.HideMouse) buttons = 0;
        }
        owner.TcpSend(tcp, packet);
    }
}
