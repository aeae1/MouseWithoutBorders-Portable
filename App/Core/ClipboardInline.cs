// Licensed under the MIT license.
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

// A negotiated Hi header and its encrypted body are one indivisible write.
// Return to normal packet processing after each slice, including during drag
// read-ahead, which stops after buffering the Hi header.
internal sealed class ClipboardInline
{
    internal const int Tag = 0x434C4931; // CLI1
    internal const int TextLimit = 4 * 1024 * 1024;
    internal const int ImageLimit = 3072;
    internal const int Slice = 8192 - Package.PACKAGE_SIZE;

    internal static int Padded(int count) =>
        (count + Package.PACKAGE_SIZE - 1) & -Package.PACKAGE_SIZE;

    // An accidental corruption check for the body. Connection authentication
    // and encryption are the same as for the other input stream frames.
    internal static int Checksum(ReadOnlySpan<byte> bytes)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(bytes, hash);
        return BinaryPrimitives.ReadInt32LittleEndian(hash);
    }

    internal sealed class Sender(Clipboard.CopyData copy)
    {
        private int offset;
        private double start;

        // Called only by the existing input writer. No queued item per slice,
        // no waits for acknowledgments and no lock held across slices.
        internal bool SendNext(TcpSk tcp, LiteLink link)
        {
            int total = copy.Bytes.Length;
            if (!link.AcceptsCopies || !copy.Available || copy.Id <= 0 ||
                total > (copy.Image ? ImageLimit : TextLimit) || offset >= total) return false;
            if (offset == 0) start = ProbeHistory.Clock;
            var body = copy.Bytes.AsSpan(offset, Math.Min(Slice, total - offset));
            var header = new DATA
            {
                Type = PackageType.Hi, Id = copy.Id, Des = link.Peer,
                Md = new MOUSEDATA { dwFlags = Tag, X = copy.Image ? -total : total,
                    Y = offset, WheelDelta = Checksum(body) },
            };
            if (!SocketStuff.TcpSendClipboardSlice(tcp, link, header, body)) return false;
            offset += body.Length;
            if (offset < total) return true;
            ClipboardTrial.Sent(copy, link, "Inline", 0, ProbeHistory.Clock - start);
            return false;
        }
    }

    private readonly Action<ID, int, byte[], bool, string, double> incoming;
    private readonly Func<ID, int, bool> expectedCopy;
    internal ClipboardInline() : this(Clipboard.Incoming, Clipboard.IsExpected) { }
    internal ClipboardInline(Action<ID, int, byte[], bool, string, double> incoming, Func<ID, int, bool> expectedCopy)
    {
        this.incoming = incoming;
        this.expectedCopy = expectedCopy;
    }

    // State belongs to just one TCP reader. An offset of zero supersedes any
    // interrupted selection without disturbing input or the peer's other link.
    private byte[] pending, scratch;
    private int id, signedLength, expected;
    private double started;

    internal void Receive(TcpSk tcp, LiteLink link, DATA header)
    {
        if (!link.ClipboardReady || !ReferenceEquals(tcp.Link, link) ||
            header.Src != link.Peer || header.Des != Common.MachineID)
            throw new InvalidDataException("Unexpected inline clipboard source.");
        ReadSlice(tcp.DecryptedStream, link.Peer, header,
            Clipboard.CanReceive && expectedCopy(link.Peer, header.Id));
    }

    internal void ReadSlice(Stream stream, ID peer, DATA header, bool enabled)
    {
        int length = header.Md.X, offset = header.Md.Y;
        if (header.Type != PackageType.Hi || header.Md.dwFlags != Tag || header.Id <= 0 ||
            length is < -ImageLimit or 0 or > TextLimit || offset < 0 || offset >= Math.Abs(length))
            throw new InvalidDataException("Invalid inline clipboard header.");
        int total = Math.Abs(length);
        if (offset == 0)
        {
            id = header.Id;
            signedLength = length;
            started = ProbeHistory.Clock;
            expected = 0;
            pending = enabled ? new byte[total] : null;
        }
        else if (id != header.Id || signedLength != length || offset != expected)
            throw new InvalidDataException("Out-of-order inline clipboard slice.");

        // Disabling sharing also invalidates the partial result. Consume each
        // framed body even if sharing is later re-enabled during this copy.
        if (!enabled) pending = null;
        int count = Math.Min(Slice, total - offset);
        int padded = Padded(count);
        // Read complete blocks straight into the result. Only a padded tail
        // or a discarded selection needs a temporary buffer.
        bool direct = pending != null && count == padded;
        var target = direct ? pending : (scratch ??= new byte[Slice]);
        int at = direct ? offset : 0;
        stream.ReadExactly(target, at, padded);
        var body = target.AsSpan(at, count);
        if (Checksum(body) != header.Md.WheelDelta ||
            target.AsSpan(at + count, padded - count).ContainsAnyExcept((byte)0))
            throw new InvalidDataException("Damaged inline clipboard slice.");
        if (!direct)
        {
            if (pending != null) body.CopyTo(pending.AsSpan(offset));
            body.Clear();
        }
        expected = offset + count;
        if (expected != total) return;
        var complete = pending;
        pending = null;
        if (complete != null) incoming(peer, id, complete, length < 0, "Inline", ProbeHistory.Clock - started);
    }
}
