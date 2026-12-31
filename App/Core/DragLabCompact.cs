// Licensed under the MIT license.
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

// One negotiated Hi and one bounded body, written together by the input writer.
// The ordinary drag offer still owns cancellation, release and all file data.
internal static class DragLabCompact
{
    internal const int Tag = 0x44435031; // DCP1
    private const int Limit = 768; // A type byte + at most 255 UTF-16 units in UTF-8.
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // A single item has a caption. A stack shows only its count and icons,
    // so never send a list of selected filenames or any source path.
    private static string Descriptor(TransferPreviewItem item, int total)
    {
        if (total == 1) return (item.IsDirectory ? "d" : "f") + item.Name;
        if (item.IsDirectory) return "dfolder";
        string suffix = Path.GetExtension(item.Name);
        return suffix.Length <= 32 ? "ffile" + suffix : "ffile";
    }

    internal static byte[] Encode(TransferPreviewItem[] items)
    {
        if (items.Length is < 1 or > QueuedFileTransfer.MaxFiles) return [];
        if (items.Length == 1 && (!TransferJournal.ValidName(items[0].Name) || items[0].Name.Contains('\0'))) return [];
        var icons = items.Length == 1 ? items : DragPreviewSelection.Representatives(items);
        string text = string.Join("\0", icons.Select(item => Descriptor(item, items.Length)));
        try { return Utf8.GetBytes(text); }
        catch (EncoderFallbackException) { return []; } // Unpaired surrogate in a local name.
    }

    private static int Checksum(ReadOnlySpan<byte> body)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(body, hash);
        return BinaryPrimitives.ReadInt32LittleEndian(hash);
    }

    private static bool Current(TcpSk tcp, LiteLink link) =>
        ReferenceEquals(tcp.Link, link) && link.Alive && link.Peer == (ID)tcp.MachineId &&
        link.Peer is not (ID.NONE or ID.ALL) && link.Peer != Common.MachineID;

    // Called only for mode C after mutual support and the normal announcement.
    internal static int Send(TcpSk tcp, LiteLink link, int offer)
    {
        if (offer <= 0 || !link.AcceptsCopies || !Current(tcp, link) ||
            !Clipboard.CanShare || !Setting.Values.TransferFile) return 0;
        var items = QueuedFileTransfer.PreviewItems(offer);
        byte[] body = Encode(items);
        if (body.Length is < 2 or > Limit) return 0;
        var header = new DATA
        {
            Type = PackageType.Hi, Id = offer, Des = link.Peer,
            Md = new MOUSEDATA { dwFlags = Tag, X = body.Length, Y = items.Length, WheelDelta = Checksum(body) },
        };
        return SocketStuff.TcpSendClipboardSlice(tcp, link, header, body) ? body.Length : 0;
    }

    internal static void Receive(TcpSk tcp, LiteLink link, DATA header, bool negotiated,
        Action<ID, int, TransferPreviewItem[], int> incoming)
    {
        if (!negotiated || !Current(tcp, link) || header.Src != link.Peer || header.Des != Common.MachineID)
            throw new InvalidDataException("Unexpected compact drag preview source.");

        // The next input frame starts after this body even when the user has
        // already released the button, cancelled, or disabled file sharing.
        var items = Read(tcp.DecryptedStream, header);
        if (items.Length != 0 && Current(tcp, link) &&
            Clipboard.CanReceive && Setting.Values.TransferFile && DragDrop.CurrentPreview == (link.Peer, header.Id))
        {
            if (DragLab.For(link.Peer) is { Sending: false, Options.Mode: DragLabMode.Compact } run && run.Offer == header.Id)
                run.Bytes(header.Md.X, 0);
            incoming(link.Peer, header.Id, items, header.Md.Y);
        }
    }

    internal static TransferPreviewItem[] Read(Stream stream, DATA header)
    {
        int length = header.Md.X, total = header.Md.Y;
        if (header.Type != PackageType.Hi || header.Md.dwFlags != Tag || header.Id <= 0 ||
            length is < 2 or > Limit || total is < 1 or > QueuedFileTransfer.MaxFiles)
            throw new InvalidDataException("Invalid compact drag preview header.");
        Span<byte> frame = stackalloc byte[ClipboardInline.Padded(length)];
        stream.ReadExactly(frame);
        if (Checksum(frame[..length]) != header.Md.WheelDelta || frame[length..].ContainsAnyExcept((byte)0))
            throw new InvalidDataException("Damaged compact drag preview.");

        // With intact framing, unrecognized content merely leaves the generic icon.
        string[] fields;
        try { fields = Utf8.GetString(frame[..length]).Split('\0', 4); }
        catch (DecoderFallbackException) { return []; }
        if (fields.Length > Math.Min(3, total)) return [];
        var items = new TransferPreviewItem[fields.Length];
        for (int i = 0; i < fields.Length; i++)
        {
            string field = fields[i];
            if (field.Length < 2 || field[0] is not ('d' or 'f')) return [];
            items[i] = new TransferPreviewItem { Name = field[1..], IsDirectory = field[0] == 'd' };
            if (field != Descriptor(items[i], total) || !TransferJournal.ValidName(items[i].Name)) return [];
        }
        return items;
    }
}
