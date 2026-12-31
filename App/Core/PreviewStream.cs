// Licensed under the MIT license.
using System;
using System.Runtime.InteropServices;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

// Per TCP link. Every part is an ordinary Hi packet. An incomplete preview
// cannot make a reader consume the next key or button release as image data.
// The original drag packet is sent unchanged, including return-probe tokens.
internal sealed class PreviewStream
{
    internal const int Capability = 0x44505601, Header = 0x44505602, Part = 0x44505700;
    internal const int DataBytes = 12; // X, Y and WheelDelta in a Hi packet
    internal const int MaxParts = (CompactPreview.Limit + DataBytes - 1) / DataBytes;
    internal static MOUSEDATA Announcement => new() { dwFlags = Capability, X = 1 };

    private volatile bool capable;
    private DATA pending;
    private DragDrop.PreviewTicket ticket;
    private byte[] bytes;
    private int sequence, offer, length, total, checksum, offset;

    private static bool Current(TcpSk tcp, LiteLink link) =>
        ReferenceEquals(tcp.Link, link) && link.Alive && link.Peer == (ID)tcp.MachineId &&
        link.Peer is not (ID.NONE or ID.ALL) && link.Peer != Common.MachineID;

    internal void Send(SocketStuff owner, TcpSk tcp, LiteLink link, DATA packet, bool announced)
    {
        int id = (int)packet.Machine2;
        var sample = DragTiming.For(link.Peer);
        if (sample?.Offer != id || !sample.Sending) sample = null;
        // A controller forwarding another PC's offer cannot speak for it.
        // The destination can request details directly from that source.
        if (!announced || !capable || !Current(tcp, link) || packet.Src != Common.MachineID ||
            packet.Des != link.Peer || id <= 0 || packet.Machine3 != (ID)QueuedFileTransfer.Marker)
        {
            owner.TcpSend(tcp, packet);
            sample?.Path("Legacy");
            return;
        }
        var preview = link.AcceptsCopies && Clipboard.CanShare && Setting.Values.TransferFile
            ? QueuedFileTransfer.TryPreview(id) : null;
        int sent = SocketStuff.TcpSendPreview(tcp, link, packet, preview);
        sample?.Path(sent switch { < 0 => "Disconnected", 0 => "Generic", _ => "Compact" }, sent);
    }

    internal static DATA Describe(DATA packet, CompactPreview preview) => new()
    {
        Type = PackageType.Hi, Id = packet.Id, Des = packet.Des, Src = packet.Src,
        Md = new MOUSEDATA
        {
            dwFlags = Header, X = preview == null ? 0 : (preview.Total << 16) | preview.Body.Length,
            Y = (int)packet.Machine2, WheelDelta = preview?.Checksum ?? 0,
        },
    };

    // The packet is reused on the single writer. Clear the unused tail of
    // the final part so only the intended descriptor ever goes on the wire.
    internal static void FillPart(DATA frame, ReadOnlySpan<byte> body, int index)
    {
        frame.Md = new MOUSEDATA { dwFlags = Part + index };
        int start = index * DataBytes;
        body.Slice(start, Math.Min(DataBytes, body.Length - start))
            .CopyTo(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref frame.Md, 1))[..DataBytes]);
    }

    // Called on the normal reader after link authentication and address checks.
    internal bool Control(TcpSk tcp, LiteLink link, DATA packet)
    {
        int tag = packet.Md.dwFlags;
        if (tag != Capability && tag != Header && (uint)(tag - Part) >= MaxParts) return false;
        if (!Current(tcp, link) || packet.Src != link.Peer || packet.Des != Common.MachineID) return true;
        if (tag == Capability)
        {
            if (packet.Md.X == 1 && packet.Md.Y == 0 && packet.Md.WheelDelta == 0) capable = true;
            return true;
        }
        if (!capable) return true;
        if (tag == Header)
        {
            ticket = null;
            pending = packet.Md.Y > 0 ? packet : null;
            return true;
        }
        if (ticket == null || packet.Id != sequence) return true;
        if (tag != Part + offset / DataBytes || !Clipboard.CanReceive || !Setting.Values.TransferFile)
        {
            ticket = null;
            return true;
        }
        var payload = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref packet.Md, 1))[..DataBytes];
        int take = Math.Min(length - offset, DataBytes);
        payload[..take].CopyTo(bytes.AsSpan(offset));
        offset += take;
        if (offset < length) return true;

        var active = ticket;
        ticket = null;
        if (payload[take..].ContainsAnyExcept((byte)0)) return true;
        var items = CompactPreview.Decode(bytes.AsSpan(0, length), total, checksum);
        if (items.Length > 0 && DragDrop.CompactDetails(link.Peer, offer, items, total, active))
            active.Timing.Path("Compact", length);
        return true;
    }

    internal void ReceiveOffer(TcpSk tcp, LiteLink link, DATA packet)
    {
        var header = pending;
        pending = null;
        ticket = null;
        bool direct = header != null && Current(tcp, link) && packet.Src == link.Peer &&
            packet.Des == Common.MachineID && packet.Id == header.Id &&
            packet.Machine3 == (ID)QueuedFileTransfer.Marker && (int)packet.Machine2 == header.Md.Y;
        var visit = DragDrop.DragDropStep08_2(packet, direct);
        if (!direct || visit == null) return;
        sequence = header.Id;
        offer = header.Md.Y;
        length = header.Md.X & 0xffff;
        total = header.Md.X >> 16;
        checksum = header.Md.WheelDelta;
        offset = 0;
        // Until all details arrive the ordinary generic card is sufficient.
        visit.Timing.Path("Generic", 0);
        if (length is < 2 or > CompactPreview.Limit || total is < 1 or > QueuedFileTransfer.MaxFiles ||
            !Clipboard.CanReceive || !Setting.Values.TransferFile) return;
        ticket = visit;
        bytes ??= new byte[CompactPreview.Limit];
    }
}
