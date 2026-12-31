// Licensed under the MIT license.
using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

internal sealed partial class LiteLink
{
    // The legacy receiver consumes Hi without changing state. The three
    // integers in its spare payload are a versioned probe, echo and UDP port.
    internal const int Ping = 0x4C495431, Pong = 0x4C495432;
    private readonly SocketStuff owner;
    private readonly TcpSk tcp;
    private readonly InputQueue queue = new();
    private readonly HeldInput outgoing = new();
    private readonly ClipboardInline inlineReader = new();
    private readonly ClipboardChannel channel = new();
    private readonly ClipboardProtocol protocol = new();
    private volatile bool clipboardV2;
    private bool advertisedOrder;
    internal volatile bool EdgeCapable;
    internal volatile bool EdgeSyncCapable;
    internal volatile bool EdgeKeysCapable;
    private int lastEdgeState = -1;
    internal bool OrderedCopies => AcceptsCopies && protocol.Ordered;
    private volatile bool peerSharing;
    internal bool ClipboardReady => Alive && clipboardV2;
    internal bool AcceptsCopies => ClipboardReady && peerSharing;
    internal bool Announce(int id, int token, bool image) => protocol.Announce(this, id, token, image);
    private int stopped;
    private long lastReply, lastPing = -10000, maxDelay;
    private readonly ProbeHistory timing = new(3200);
    private readonly FilePacing files = new();
    internal FilePacing Files => files;
    internal double ReserveFile(double now, int count, int delay) =>
        files.Reserve(now, count, delay, timing, motion?.TransferFeedback);
    internal ProbeHistory.Snapshot Timing(double now) => timing.Read(now);
    internal ProbeHistory.Snapshot UdpChecks(double now) => motion?.Checks(now);
    private int remotePort, txEpoch, buttons;
    private readonly QueuePeaks peaks = new();
    private long fallbacks, lastFallback = -60001;
    private bool hadUdp;
    private volatile bool capable;
    private volatile int rtt = -1, jitter;
    private volatile LiteMotion motion;
    private long lastCheckpoint, latestAt;
    private DATA latest;
    internal bool Alive => Volatile.Read(ref stopped) == 0 && tcp.Status == SocketStatus.Connected && !tcp.Revoked;
    internal string Name => tcp.MachineName;
    internal string ConnectedName { get; }
    internal ID Peer { get; }
    internal PacketWindow Received { get; }
    internal int Reconnects { get; }
    internal int Rtt => rtt;
    internal int Jitter => jitter;
    internal int Delay => (int)Math.Max(queue.Age, Interlocked.Read(ref maxDelay));
    internal long Combined => queue.Combined;
    internal long UdpSent => Interlocked.Read(ref Received.UdpSent);
    internal long UdpReceived => Interlocked.Read(ref Received.UdpReceived);
    internal bool UdpReady => motion is { Ready: true } path && path.RemotePort == Volatile.Read(ref remotePort) && Setting.Values.LiteUdp;
    private bool CanReceiveMotion => motion is { CanReceive: true } path && path.RemotePort == Volatile.Read(ref remotePort) && Setting.Values.LiteUdp;
    internal int RecentPeak => peaks.Read(Environment.TickCount64);
    internal long Fallbacks => Interlocked.Read(ref fallbacks);
    internal bool RecentFallback => Environment.TickCount64 - Interlocked.Read(ref lastFallback) < ProbeHistory.Window;
    internal bool Lite => capable;
    internal volatile bool SentInput;
    private bool udpFailed, udpEnabled;

    private readonly Action<DATA, TcpSk> deliver;
    private readonly Action<MOUSEDATA> releaseMouse;

    internal LiteLink(SocketStuff owner, TcpSk tcp, PacketWindow receivedWindow, int reconnects,
        Action<DATA, TcpSk> deliver = null, Action<MOUSEDATA> releaseMouse = null)
    {
        this.deliver = deliver ?? Receiver.Deliver;
        this.releaseMouse = releaseMouse ?? ReleaseMouse;
        this.owner = owner;
        this.tcp = tcp;
        Peer = (ID)tcp.MachineId;
        ConnectedName = tcp.MachineName; // Socket cleanup can replace the name before Detach.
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

    internal bool PostProbe(int type, int session, int sequence) => Alive && queue.Probe(new DATA
    {
        Des = Peer, Type = PackageType.Hi,
        Md = new MOUSEDATA { dwFlags = type, X = session, Y = sequence },
    });

    internal void PostModeNotice(MOUSEDATA notice)
    {
        if (Alive) queue.Probe(new DATA { Des = Peer, Type = PackageType.Hi, Md = notice });
    }

    // The existing single writer sends the current state before the first
    // move, even when the key was pressed before this PC took control.
    private void SendEdgeKeys(bool refresh)
    {
        if (!EdgeKeysCapable || Common.DesMachineID != Peer || Peer is ID.NONE or ID.ALL) return;
        int mode = Setting.Values.EasyMouse;
        int keys = InputHook.EdgeModifiers;
        int state = (mode << 2) | keys;
        if (!refresh && state == lastEdgeState) return;
        // The two PCs can independently choose their primary route.
        // Only this side's active writer may announce its current modifiers.
        if (Array.IndexOf(owner.Hub.Active, this) < 0) return;
        owner.TcpSend(tcp, new DATA { Type = PackageType.Hi, Des = Peer, Md = EdgeAccess.Snapshot(mode, keys) });
        lastEdgeState = state;
    }

    internal void ProbeMovement(int session, int sequence) => motion?.ProbeTransfer(session, sequence);

    internal void CancelInput(DATA cancel) => queue.CancelInput(cancel);

    internal void ReleaseInput()
    {
        if (Alive && !queue.QueueReleases()) Fail();
    }

    private void ReleaseRemote(DATA cancel, bool hide = true)
    {
        latest = null;
        lastEdgeState = -1;
        void Write(DATA frame)
        {
            frame.Id = Interlocked.Increment(ref Package.PackageID);
            frame.Des = Peer;
            owner.TcpSend(tcp, frame);
            txEpoch = frame.Id;
        }
        if (cancel != null) Write(cancel);
        // Portable 1.1.1 only clears modifiers on HideMouse. Explicitly
        // undo the exact keys and buttons already sent to that receiver.
        outgoing.Release(k => Write(new DATA { Type = PackageType.Keyboard, Kd = k }),
                         m => Write(new DATA { Type = PackageType.Mouse, Md = m }));
        buttons = 0;
        if (hide) Write(new DATA { Type = PackageType.HideMouse });
    }

    internal void Stop()
    {
        if (Interlocked.Exchange(ref stopped, 1) != 0) return;
        queue.Stop();
        protocol.Stop();
        channel.Dispose();
        SetupController.Current?.ForgetModeNotice(this);
        owner.Hub.Detach(this);
        lock (Received.Gate)
        {
            if (Received.EdgeKeys.Clear(tcp)) EdgeMotion.Recheck(Peer);
            Received.RelativePush.Cancel("Disconnected");
            if (Received.Held.OwnedBy(tcp)) Release();
            Received.Drag.Disconnect(tcp);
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

    private static void ReleaseMouse(MOUSEDATA mouse)
    {
        _ = InputSimulation.SendMouse(mouse);
        DragDrop.DragDropStep01(mouse.dwFlags);
    }

    private void Release()
    {
        Received.LastDragPosition = null;
        Received.RelativePush.Cancel("Input released");
        try
        {
            Received.Held.Release(InputSimulation.SendKey, releaseMouse);
        }
        catch (Exception error) { Logger.Log(error); }
    }

    // Only authenticated control frames on this exact stream affect its health.
    internal void Control(DATA packet)
    {
        if (packet.Md.dwFlags == ClipboardInline.Tag) { inlineReader.Receive(tcp, this, packet); return; }
        if (packet.Md.dwFlags == DragLabCompact.Tag)
        {
            DragLabCompact.Receive(tcp, this, packet, labCapable, DragLab.CompactReceived);
            return;
        }
        if (packet.Src != Peer || packet.Des != Common.MachineID) return;
        var data = packet.Md;
        if (data.dwFlags == DragLab.Tag) { ReadTest(data); return; }
        if (data.dwFlags == EdgeAccess.KeysTag)
        {
            if (data.X == -1 && data.Y == 1 && data.WheelDelta == 0) { EdgeKeysCapable = true; return; }
            if (!EdgeKeysCapable) return;
            lock (Received.Gate)
            {
                if (!Alive || !Received.EdgeKeys.Update(tcp, data, Environment.TickCount64)) return;
                if (!Received.EdgeKeys.Allows(Setting.Values.EasyMouse, Environment.TickCount64))
                    Received.RelativePush.Cancel("Modifier released");
            }
            EdgeMotion.Recheck(Peer);
            return;
        }
        if (data.dwFlags == EdgeAccess.EditTag)
        {
            if (EdgeKeysCapable) SetupController.Current?.ReceiveModeNotice(this, data);
            return;
        }
        if (data.dwFlags == EdgeCue.Tag)
        {
            if (data.X == -1 && data.Y == 1)
            {
                EdgeCapable = true;
                // Feedback is still v1. Sync v2 peers can acknowledge all six preferences.
                EdgeSyncCapable = data.WheelDelta == 2;
            }
            else if (EdgeCapable && EdgeLook.Current.Enabled &&
                EdgeCue.TryDecode(data.X, data.Y, EdgeLab.Now, out var cue))
                EdgeFeedback.Sink?.Invoke(Common.MachineID, cue);
            return;
        }
        if (TransferLab.Control(this, data)) return;
        if (TransferProbes.Control(this, data)) return;
        if (ClipboardReady && protocol.Control(this, data)) return;
        if (data.dwFlags == ClipboardTrial.Receipt)
        {
            ClipboardTrial.Confirm(data.X, data.Y, ConnectedName);
            return;
        }
        if (data.dwFlags == Ping)
        {
            if (data.WheelDelta is ClipboardProtocol.Enabled or ClipboardProtocol.Disabled)
            {
                peerSharing = data.WheelDelta == ClipboardProtocol.Enabled;
                clipboardV2 = true;
            }
            Volatile.Write(ref remotePort, data.Y);
            Post(new DATA { Des = Peer, Type = PackageType.Hi, Md = new MOUSEDATA { dwFlags = Pong, X = data.X } });
        }
        else if (data.dwFlags == Pong)
        {
            long now = Environment.TickCount64;
            // Use a high-resolution monotonic clock. TickCount is too coarse
            // for distinguishing sub-millisecond LAN round trips on Windows.
            if (!timing.Reply(data.X, ProbeHistory.Clock, out double ms)) return;
            int sample = (int)Math.Round(ms);
            if (rtt >= 0) jitter = (jitter * 3 + Math.Abs(sample - rtt) + 2) / 4;
            rtt = sample;
            Interlocked.Exchange(ref lastReply, now);
            capable = true;
        }
    }

    internal static bool Barrier(PackageType type) => type is PackageType.Mouse or PackageType.Keyboard or PackageType.HideMouse
        or PackageType.MachineSwitched or PackageType.NextMachine or PackageType.ByeBye;

    internal void RequestDrag(DATA packet)
    {
        if (packet.Des != Common.MachineID || packet.Src is ID.NONE or ID.ALL ||
            !Setting.Values.TransferFile || !Setting.Values.ShareClipboard ||
            Common.RunOnLogonDesktop || Common.RunOnScrSaverDesktop) return;
        lock (Received.Gate)
        {
            if (Alive && Received.Held.LeftDown && DragDrop.MouseDown)
                Received.Drag.Arm(packet, Environment.TickCount64, tcp);
        }
    }

    private void FinishDrag(bool hide)
    {
        try { InputSimulation.MouseUp(); }
        finally
        {
            DragDrop.DragDropStep01(WM.WM_LBUTTONUP);
            if (hide && Alive) Receiver.Deliver(new DATA { Type = PackageType.HideMouse, Src = Peer, Des = Common.MachineID }, tcp);
        }
    }

    internal void Receive(DATA packet, TcpDragReader reader = null)
    {
        var run = InputQueue.Move(packet) && packet.Src == Peer ? DragLab.For(Peer) : null;
        run?.Arrived(false);
        long wait = run == null ? 0 : DragLabMetrics.Now;
        ReadOnlySpan<DATA> following = default;
        if (reader != null && TcpDragReader.AbsoluteMove(packet) && packet.Src == Peer && packet.Des == Common.MachineID)
        {
            bool ready;
            lock (Received.Gate)
            {
                run?.Gate(wait);
                ready = Alive && Received.CanCombineDrag(tcp);
            }
            // Socket reads must never hold the input gate used by disconnect and UDP.
            if (ready) following = reader.TakeFollowing(packet);
            if (run != null)
            {
                foreach (var move in following) run.Arrived(false);
                wait = DragLabMetrics.Now;
            }
        }

        lock (Received.Gate)
        {
            if (!Alive) return;
            run?.Gate(wait);
            if (following.IsEmpty || !Received.CanCombineDrag(tcp))
            {
                // A standby stream may have changed the held state during read-ahead.
                if (Received.Accept(packet.Id, true)) DeliverAccepted(packet);
                foreach (var next in following)
                    if (Alive && Received.Accept(next.Id, true)) DeliverAccepted(next);
                return;
            }
            long combined = run == null ? 0 : Received.DragCombined;
            foreach (var move in Received.AcceptDrag(packet, following))
            {
                if (!Alive) break;
                DeliverAccepted(move);
            }
            run?.Combined((int)(Received.DragCombined - combined));
        }
    }

    // Must run under the shared peer gate, including the final move before a release.
    private void DeliverAccepted(DATA packet)
    {
        Received.LastDragPosition = null;
        long now = Environment.TickCount64;
        if (packet.Type is PackageType.Mouse or PackageType.Keyboard &&
            packet.Des != Common.MachineID && packet.Des != ID.ALL) return;
        if (packet.Type != PackageType.HideMouse) Received.Drag.Interrupt();
        bool followed = Received.Motion.Checkpoint(tcp, packet, now, out var position, DragLab.For(Peer));
        if (packet.Type is PackageType.Mouse or PackageType.Keyboard)
        {
            LinkMetrics.Input(packet.Type);
            Received.Held.Track(packet, tcp);
        }
        if (packet.Type is PackageType.HideMouse or PackageType.ByeBye)
            Received.EdgeKeys.Clear(tcp);
        if (packet.Type == PackageType.HideMouse)
        {
            if (Received.Drag.Capturing) return;
            int ticket = Received.Drag.Begin(Received.Held, now, FinishDrag);
            Release();
            if (ticket != 0)
            {
                Received.Drag.Start(ticket);
                return;
            }
        }
        if (packet.Type == PackageType.ByeBye) Release();
        if (InputQueue.Move(packet)) Interlocked.Exchange(ref Received.LastMotionReceived, -now);
        bool drag = Received.Held.LeftOnly && TcpDragReader.AbsoluteMove(packet);
        if (drag) Received.LastDragPosition = packet.Md;
        bool measure = drag || (DragDrop.IsDropping && TcpDragReader.AbsoluteMove(packet));
        double start = measure ? ProbeHistory.Clock : 0;
        var lab = InputQueue.Move(packet) ? DragLab.For(Peer) : null;
        deliver(packet, tcp);
        lab?.Applied();
        if (measure)
            Received.DragDelivery.Record(Environment.TickCount64, (int)Math.Round(ProbeHistory.Clock - start));
        if (followed && Alive) DeliverMotion(position);
    }

    private void ReceiveMotion(int epoch, MOUSEDATA point)
    {
        var run = DragLab.For(Peer);
        run?.Arrived(true);
        long wait = run == null ? 0 : DragLabMetrics.Now;
        lock (Received.Gate)
        {
            run?.Gate(wait);
            if (!Alive || !InputQueue.Absolute(point)) return;
            if (!CanReceiveMotion) { Interlocked.Increment(ref Received.DisabledPositions); return; }
            if (Received.Motion.Position(tcp, epoch, point, Environment.TickCount64, run)) DeliverMotion(point);
        }
    }

    private void DeliverMotion(MOUSEDATA point)
    {
        if (!CanReceiveMotion) { Interlocked.Increment(ref Received.DisabledPositions); return; }
        Received.Drag.Interrupt();
        Interlocked.Increment(ref Received.UdpReceived);
        Interlocked.Exchange(ref Received.LastMotionReceived, Environment.TickCount64);
        LinkMetrics.Input(PackageType.Mouse);
        bool measure = DragDrop.IsDropping;
        double start = measure ? ProbeHistory.Clock : 0;
        var run = DragLab.For(Peer);
        Receiver.Deliver(new DATA { Type = PackageType.Mouse, Des = Common.MachineID, Src = Peer, Md = point }, tcp);
        run?.Applied();
        if (measure)
            Received.DragDelivery.Record(Environment.TickCount64, (int)Math.Round(ProbeHistory.Clock - start));
    }

    private void Run()
    {
        try
        {
            ClipboardInline.Sender sending = null;
            while (Alive)
            {
                long now = Environment.TickCount64;
                if (capable && now - Interlocked.Read(ref lastReply) > 3200) { Fail(); break; }
                if (now - Interlocked.Read(ref lastPing) >= (capable ? 450 : 2000))
                    Pulse(now);
                motion?.Tick();
                bool ready = UdpReady;
                if (hadUdp && !ready && CanReceiveMotion)
                {
                    Interlocked.Increment(ref fallbacks);
                    Interlocked.Exchange(ref lastFallback, now);
                }
                hadUdp = ready;
                if (latest != null && (now - latestAt >= 32 || now - lastCheckpoint >= 120 || !ready)) Checkpoint();
                // Service the reliable input queue between every bounded slice.
                // If it is busy, drain it before sending another clipboard slice.
                if (!queue.Take(sending != null ? 0 : latest == null ? 100 : 25, out var item))
                {
                    if (sending != null && Alive && !sending.SendNext(tcp, this)) sending = null;
                    Interlocked.Exchange(ref maxDelay, 0);
                    continue;
                }
                if (!Alive) break; // Membership may have changed while the queue was idle.
                now = Environment.TickCount64;
                if (item.Reset) { ReleaseRemote(item.Packet); continue; }
                if (item.Release) { Checkpoint(); ReleaseRemote(null, hide: false); continue; }
                if (item.LabQueued != 0 && DragLab.For(Peer) is { } sample && sample.Started <= item.LabQueued)
                    sample.SendQueue(item.LabQueued);
                long age = now - item.Queued;
                Interlocked.Exchange(ref maxDelay, age);
                peaks.Record(now, (int)System.Math.Min(age, int.MaxValue));
                if (age >= 1500 && item.Packet.Type is PackageType.Mouse or PackageType.Keyboard) { Fail(); break; }
                if (item.Inline != null)
                {
                    var copy = Clipboard.Published;
                    if (copy == null || !ReferenceEquals(item.Inline, copy.Bytes) || !copy.Available) continue;
                    if (copy.ModernFor(this))
                    {
                        sending = new ClipboardInline.Sender(copy);
                        continue;
                    }
                    double start = ProbeHistory.Clock;
                    SocketStuff.TcpSendInline(tcp, this, item.Inline, item.Packet.Type == PackageType.ClipboardImage);
                    ClipboardActivity.Record("Inline", "Sent", item.Inline.Length, start);
                }
                else Send(item.Packet, now);
            }
        }
        catch (Exception e) { if (Alive) { Logger.Log("Input connection closed: " + e.Message); Fail(); } }
        finally
        {
            motion?.Dispose();
            Stop();
            if (tcp.Revoked) tcp.BackingSocket?.Dispose();
        }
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
                motion ??= new(tcp.BackingSocket, tcp.OutboundSeed, tcp.InboundSeed, ReceiveMotion, this);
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
        int token = timing.Begin(ProbeHistory.Clock);
        owner.TcpSend(tcp, new DATA { Type = PackageType.Hi, Des = Peer,
            Md = new MOUSEDATA { dwFlags = Ping, X = token, Y = udpEnabled ? motion?.Port ?? 0 : 0,
                WheelDelta = Clipboard.CanReceive ? ClipboardProtocol.Enabled : ClipboardProtocol.Disabled } });
        // Same stream as Ping. Older versions ignore this optional capability.
        if (!advertisedOrder)
        {
            long counter = Received.Copies.Counter;
            owner.TcpSend(tcp, new DATA { Type = PackageType.Hi, Des = Peer,
                Md = new MOUSEDATA { dwFlags = ClipboardProtocol.Ordering, X = 1, Y = unchecked((int)counter),
                    WheelDelta = (int)(counter >> 32) } });
            // One optional announcement per connection. Only a peer that
            // also advertises EFX1 will be sent animation updates.
            owner.TcpSend(tcp, new DATA { Type = PackageType.Hi, Des = Peer,
                Md = new MOUSEDATA { dwFlags = EdgeCue.Tag, X = -1, Y = 1, WheelDelta = 2 } });
            owner.TcpSend(tcp, new DATA { Type = PackageType.Hi, Des = Peer, Md = EdgeAccess.Announcement });
            owner.TcpSend(tcp, new DATA { Type = PackageType.Hi, Des = Peer, Md = DragLab.Announcement });
            labAnnounced = true;
            advertisedOrder = true;
        }
        SendEdgeKeys(refresh: true);
    }

    // A whole inline message occupies just one slot. A clipboard burst cannot crowd key releases out.
    internal void PostCopy(byte[] bytes, bool image)
    {
        if (!Alive) return;
        var packet = new DATA { Type = image ? PackageType.ClipboardImage : PackageType.ClipboardText, Des = Peer };
        if (!queue.Push(packet, bytes) && Alive) Logger.Log("Skipped clipboard update while input queue was full.");
    }

    private readonly object clipboardGate = new();
    private Clipboard.CopyData pendingClipboard;
    private bool sendingClipboard;

    // A slow previous copy can have only one pending successor.
    internal void QueueClipboard(Clipboard.CopyData copy)
    {
        // Place inline messages ahead of later paste keystrokes. Never wait
        // on the input thread for a background handshake.
        string route = copy.ModernFor(this) ? copy.FastRoute : copy.Route;
        if (route == "Inline") { PostCopy(copy.Bytes, copy.Image); return; }
        lock (clipboardGate)
        {
            if (!copy.Available) return;
            pendingClipboard = copy;
            if (sendingClipboard) return;
            sendingClipboard = true;
        }
        _ = Task.Run(() =>
        {
            while (true)
            {
                Clipboard.CopyData next;
                lock (clipboardGate)
                {
                    next = pendingClipboard;
                    pendingClipboard = default;
                    if (next == null || !Alive) { sendingClipboard = false; return; }
                }
                try
                {
                    if (!next.ModernFor(this)) Clipboard.PushClipboard(this, next);
                    else if (next.Available && protocol.WaitForEmpty(next) && AcceptsCopies)
                        channel.Send(this, next, next.FastRoute == "Persistent");
                    else if (next.Available) ClipboardProtocol.Failed(this, next);
                }
                catch (Exception e)
                {
                    if (!next.Available || !Alive) continue;
                    ClipboardActivity.Record(next.FastRoute, e.GetType().Name, next.Bytes.Length, ProbeHistory.Clock);
                    ClipboardProtocol.Failed(this, next);
                }
            }
        });
    }

    private void Checkpoint()
    {
        if (latest == null) return;
        owner.TcpSend(tcp, latest);
        DragLab.For(Peer)?.Sent(false);
        txEpoch = latest.Id;
        latest = null;
        lastCheckpoint = Environment.TickCount64;
    }

    private void Send(DATA packet, long now)
    {
        if (packet.Type == PackageType.Hi && !TransferProbes.BeforeSend(this, packet.Md)) return;
        if (packet.Type == PackageType.HideMouse) lastEdgeState = -1;
        if (packet.Des == Peer && packet.Type is PackageType.Keyboard or PackageType.Mouse or PackageType.MachineSwitched)
            SendEdgeKeys(refresh: false);
        // Assign in dequeue order. Two simultaneous producers can enter the
        // queue in the reverse of the order in which they created their events.
        packet.Id = Interlocked.Increment(ref Package.PackageID);
        var run = InputQueue.Move(packet) && packet.Des == Peer ? DragLab.For(Peer) : null;
        if (InputQueue.Move(packet) && packet.Des == Peer && buttons == 0 && InputQueue.Absolute(packet.Md)
            && !DragLab.ForceTcp(run)
            && UdpReady && !Setting.Values.MoveMouseRelatively
            && motion?.Move(txEpoch, packet.Md) == true)
        {
            run?.Sent(true);
            latest = packet;
            latestAt = now;
            Interlocked.Increment(ref Received.UdpSent);
            Interlocked.Exchange(ref Received.LastMotionSent, now);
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
            if (packet.Type == PackageType.HideMouse) { buttons = 0; outgoing.Clear(); }
            if (packet.Type == PackageType.Keyboard || (packet.Type == PackageType.Mouse && !InputQueue.Move(packet)))
                outgoing.Track(packet);
        }
        if (packet.Type == PackageType.Hi && packet.Md.dwFlags == ClipboardProtocol.Offer && packet.Md.Y > 0)
            protocol.SendingOffer(packet.Md);
        if (packet.Type == PackageType.ClipboardDragDropOperation) SendOffer(packet);
        else owner.TcpSend(tcp, packet);
        run?.Sent(false);
        if (InputQueue.Move(packet)) Interlocked.Exchange(ref Received.LastMotionSent, -now);
    }
}
