// Licensed under the MIT license.
using System;
using System.IO;
using System.Threading;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

// Each authenticated socket has an independent capability and assembler.
// Only peers explicitly advertising this version ever receive a variable-length
// frame. No clipboard IDs, revisions, transfers or broadcasts are involved.
internal sealed class SelectionChannel
{
    internal const int Capability = 0x53440101, Invite = 0x53440102, Content = 0x53440103,
        Ready = 0x53440104, Finish = 0x53440105, Cancel = 0x53440106;
    internal static bool IsFinish(DATA packet) =>
        packet.Type == PackageType.Hi && packet.Md.dwFlags == Finish;
    private int announced = -1;
    private volatile int remote;
    private readonly LiteLink link;
    private readonly ClipboardInline reader;
    internal static int Local => !SelectionTrial.Enabled || !Clipboard.CanReceive || !Setting.Values.TransferFile
        ? 0 : SelectionTrial.Pictures ? 2 : 1;
    internal int Allowed => link.AcceptsCopies ? Math.Min(Local, remote) : 0;

    internal SelectionChannel(LiteLink link)
    {
        this.link = link;
        reader = new ClipboardInline((_, token, bytes, _, _, _) => SelectionBridge.Receive(link, token, bytes),
            (_, token) => SelectionBridge.Expects(link, token));
    }

    internal DATA Advertisement()
    {
        int flags = Local;
        if (announced == flags) return null;
        announced = flags;
        return new DATA { Type = PackageType.Hi, Des = link.Peer, Md = new MOUSEDATA { dwFlags = Capability, X = flags } };
    }

    internal bool Control(TcpSk tcp, DATA packet)
    {
        var m = packet.Md;
        if (m.dwFlags is < Capability or > Cancel) return false;
        if (m.dwFlags == Content)
        {
            if (!ReferenceEquals(tcp.Link, link) || packet.Src != link.Peer || packet.Des != Common.MachineID ||
                m.X is <= 0 or > SelectionContent.MaxBytes)
                throw new InvalidDataException("Invalid selection frame.");
            // Use the existing bounded, checksummed slice parser in isolation.
            packet.Md.dwFlags = ClipboardInline.Tag;
            reader.Receive(tcp, link, packet);
            return true;
        }
        if (packet.Src != link.Peer || packet.Des != Common.MachineID) return true;
        if (m.dwFlags == Capability)
        {
            int previous = remote;
            remote = m.X is 1 or 2 ? m.X : 0;
            if (remote != previous) SelectionBridge.Disconnect(link);
        }
        else if (m.X > 0) SelectionBridge.Control(link, m);
        return true;
    }

    // This is a single replaceable slot, separate from normal clipboard jobs.
    // The reliable writer drains input before *each* 8 KiB slice.
    private sealed class Pending(int token, byte[] bytes)
    {
        internal readonly int Token = token;
        internal readonly byte[] Bytes = bytes;
        internal int Offset;
    }

    private Pending pending;
    internal bool Sending => Volatile.Read(ref pending) != null;
    internal void Queue(int token, byte[] bytes)
    {
        if (token <= 0 || bytes == null || bytes.Length is 0 or > SelectionContent.MaxBytes) return;
        Volatile.Write(ref pending, new Pending(token, bytes));
        link.WakeSelection();
    }

    internal void SendNext(TcpSk tcp)
    {
        var next = Volatile.Read(ref pending);
        if (next == null) return;
        if (Allowed > 0 && SelectionBridge.MaySend(link, next.Token))
        {
            var body = next.Bytes.AsSpan(next.Offset, Math.Min(ClipboardInline.Slice, next.Bytes.Length - next.Offset));
            var header = new DATA { Type = PackageType.Hi, Id = next.Token, Des = link.Peer,
                Md = new MOUSEDATA { dwFlags = Content, X = next.Bytes.Length,
                    Y = next.Offset, WheelDelta = ClipboardInline.Checksum(body) } };
            if (SocketStuff.TcpSendClipboardSlice(tcp, link, header, body))
            {
                next.Offset += body.Length;
                if (next.Offset < next.Bytes.Length) return;
            }
        }
        Interlocked.CompareExchange(ref pending, null, next);
    }
}
