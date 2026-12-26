// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

// Publish new routes only when the set of authenticated sockets changes.
// A second direction is a hot standby, never a second copy of every event.
internal sealed class LiteHub
{
    private readonly List<LiteLink> links = new();
    private volatile LiteLink[] active = Array.Empty<LiteLink>();
    // Keep paired reconnect counts across explicit hub rebuilds. Bound stale entries.
    private static readonly Dictionary<uint, int> connections = new();
    internal readonly PeerRetries Retries = new();
    private bool closed;
    internal LiteLink[] Active => active;
    internal bool Connected(ID id)
    {
        foreach (var l in active) if (l.Peer == id && l.Alive) return true;
        return false;
    }

    internal void Attach(SocketStuff owner, TcpSk tcp)
    {
        lock (links)
        {
            if (closed) { tcp.BackingSocket.Close(); return; }
            var previous = links.FirstOrDefault(x => x.Peer == (ID)tcp.MachineId && x.Alive);
            int reconnects = previous?.Reconnects ?? 0;
            if (previous == null)
            {
                lock (connections)
                {
                    if (!connections.TryGetValue(tcp.MachineId, out reconnects) && connections.Count >= 32)
                        connections.Remove(connections.Keys.First());
                    connections[tcp.MachineId] = reconnects + 1;
                }
            }
            Retries.Forget(tcp.MachineName);
            var link = new LiteLink(owner, tcp, previous?.Received ?? new PacketWindow(), reconnects);
            tcp.Link = link;
            links.Add(link);
            Refresh();
            link.Start();
        }
    }

    private void Refresh()
    {
        var previous = active;
        active = closed ? Array.Empty<LiteLink>() : links.Where(l => l.Alive).DistinctBy(l => l.Peer).ToArray();
        ConnectionActivity.Current.RoutesChanged(previous, active, closed);
    }

    internal bool ReportFailure(string name, string reason)
    {
        lock (links) return !closed && ConnectionActivity.Current.Failure(active, name, reason);
    }

    internal void Detach(LiteLink link)
    {
        lock (links)
        {
            if (!links.Remove(link)) return;
            Refresh();
            if (!closed && !Connected(link.Peer) && MachineStuff.InMachineMatrix(link.ConnectedName))
                Retries.Lost(link.ConnectedName, Environment.TickCount64);
        }
        // An input release might have been queued on the lost connection.
        // Return control even when the standby is already usable.
        if (!Connected(link.Peer)) DragDrop.CancelPendingReturn(link.Peer);
        if (link.SentInput && ReferenceEquals(Common.Sk?.Hub, this)) ReturnLocal(link.Peer);
    }

    internal void Close()
    {
        LiteLink[] snapshot;
        lock (links) { closed = true; snapshot = links.ToArray(); Refresh(); }
        foreach (var link in snapshot) link.Stop();
    }

    internal static void ReturnLocal(ID lost)
    {
        if (lost != Common.DesMachineID || lost == Common.MachineID || lost == ID.ALL) return;
        MachineStuff.NewDesMachineID = Common.DesMachineID = Common.MachineID;
        MachineStuff.SwitchLocation.X = Event.XY_BY_PIXEL + Event.myLastX;
        MachineStuff.SwitchLocation.Y = Event.XY_BY_PIXEL + Event.myLastY;
        MachineStuff.SwitchLocation.ResetCount();
        Common.EvSwitch.Set();
    }

    internal void Send(DATA data, uint? except)
    {
        bool sent = false;
        if (data.Type is PackageType.Mouse or PackageType.Keyboard) LinkMetrics.Input(data.Type);
        foreach (var link in active)
        {
            if (data.Des != link.Peer && !(data.Des == ID.ALL && (uint)link.Peer != except && MachineStuff.InMachineMatrix(link.Name))) continue;
            sent |= link.Post(data);
        }
        if (!sent && data.Des != ID.ALL && data.Type is PackageType.Mouse or PackageType.Keyboard) ReturnLocal(data.Des);
    }
}

internal static class LinkMetrics
{
    private static long mouse, bytes, lastInput = -5000;
    internal static long Mouse => Interlocked.Read(ref mouse);
    internal static long Bytes => Interlocked.Read(ref bytes);
    internal static bool Busy => Environment.TickCount64 - Interlocked.Read(ref lastInput) < 650;
    internal static void Input(PackageType type)
    {
        Interlocked.Exchange(ref lastInput, Environment.TickCount64);
        if (type == PackageType.Mouse) Interlocked.Increment(ref mouse);
    }
    internal static void Transfer(int size) => Interlocked.Add(ref bytes, size);
}

internal sealed class HeldInput
{
    private readonly Dictionary<int, KEYBDDATA> keys = new();
    private readonly Dictionary<int, MOUSEDATA> buttons = new();
    private int pasteKeys;

    // Match only this peer's modifiers. Consume repeats and the corresponding
    // up even after Ctrl/Shift is released or the clipboard changes.
    internal bool ConsumePaste(DATA p, ID peer, Func<ID, bool> paste)
    {
        int bit = p.Kd.wVk switch { 'V' => 1, (int)VK.INSERT => 2, _ => 0 };
        if (bit == 0) return false;
        if ((pasteKeys & bit) != 0)
        {
            if ((p.Kd.dwFlags & (int)WM.LLKHF.UP) != 0) pasteKeys &= ~bit;
            return true;
        }
        if (p.Src != peer || p.Des == ID.ALL || keys.ContainsKey(p.Kd.wVk)) return false;
        bool Down(VK key) => keys.ContainsKey((int)key);
        if (!FilePaste.Chord(p.Kd,
                Down(VK.LCONTROL) || Down(VK.RCONTROL) || Down(VK.CONTROL),
                Down(VK.LSHIFT) || Down(VK.RSHIFT) || Down(VK.SHIFT),
                Down(VK.LMENU) || Down(VK.RMENU) || Down(VK.MENU),
                Down(VK.LWIN) || Down(VK.RWIN)) || !paste(peer)) return false;
        pasteKeys |= bit;
        return true;
    }
    internal static int Button(MOUSEDATA m) => m.dwFlags switch
    {
        WM.WM_LBUTTONDOWN or WM.WM_LBUTTONUP => 1,
        WM.WM_RBUTTONDOWN or WM.WM_RBUTTONUP => 2,
        WM.WM_MBUTTONDOWN or WM.WM_MBUTTONUP => 3,
        WM.WM_XBUTTONDOWN or WM.WM_XBUTTONUP => m.WheelDelta == 1 ? 4 : 5,
        _ => 0,
    };
    internal bool LeftDown => buttons.ContainsKey(1);
    internal void TakeLeft() => buttons.Remove(1);
    internal static bool Down(int flag) => flag is WM.WM_LBUTTONDOWN or WM.WM_RBUTTONDOWN or WM.WM_MBUTTONDOWN or WM.WM_XBUTTONDOWN;
    private object source;
    internal bool OwnedBy(object stream) => source != null && ReferenceEquals(source, stream);
    internal void Track(DATA p, object stream = null)
    {
        source = stream;
        if (p.Type == PackageType.Keyboard)
        {
            if ((p.Kd.dwFlags & (int)WM.LLKHF.UP) != 0) keys.Remove(p.Kd.wVk);
            else keys[p.Kd.wVk] = p.Kd;
        }
        if (p.Type == PackageType.Mouse)
        {
            int b = Button(p.Md);
            if (b == 0) return;
            if (Down(p.Md.dwFlags)) buttons[b] = p.Md;
            else buttons.Remove(b);
        }
    }

    internal void Clear()
    {
        pasteKeys = 0;
        keys.Clear();
        buttons.Clear();
        source = null;
    }

    internal void Release(Action<KEYBDDATA> keyUp, Action<MOUSEDATA> buttonUp)
    {
        pasteKeys = 0;
        source = null;
        List<Exception> errors = null;
        foreach (var button in buttons.Values)
        {
            var up = button;
            up.dwFlags++; // Each WM_*BUTTONUP follows the corresponding DOWN.
            try { buttonUp(up); }
            catch (Exception error) { (errors ??= new()).Add(error); }
        }
        foreach (var key in keys.Values)
        {
            var up = key;
            up.dwFlags |= (int)WM.LLKHF.UP;
            try { keyUp(up); }
            catch (Exception error) { (errors ??= new()).Add(error); }
        }
        buttons.Clear();
        keys.Clear();
        if (errors != null) throw new AggregateException(errors);
    }
}
