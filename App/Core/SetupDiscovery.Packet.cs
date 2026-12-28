// Licensed under the MIT license.
using System;
using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace MouseWithoutBorders.Core;

// Fixed size, private to Machine Setup. The peer address is always the UDP
// source, never a value supplied in the packet. Every search uses a new ID.
internal static class SetupDatagram
{
    internal const int Size = 96;

    internal static bool ValidName(string name)
    {
        if (name is not { Length: > 0 and <= 32 } || name[0] == '.' || name[^1] == '.') return false;
        foreach (char c in name)
            if (!char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_' && c != '.') return false;
        return !name.Contains("..", StringComparison.Ordinal) && !IPAddress.TryParse(name, out _);
    }

    internal static byte[] Query(Guid query)
    {
        var data = new byte[Size];
        "MWBFIND1"u8.CopyTo(data);
        query.TryWriteBytes(data.AsSpan(8));
        return data;
    }

    internal static bool IsQuery(ReadOnlySpan<byte> data) =>
        data.Length == Size && data.StartsWith("MWBFIND1"u8) && new Guid(data[8..24]) != Guid.Empty &&
        !data[24..].ContainsAnyExcept((byte)0);

    // Keep the original search ID at bytes 8..24.
    internal static void Reply(Span<byte> data, SetupOffer offer, long now)
    {
        "MWBSEEN1"u8.CopyTo(data);
        offer.Token.TryWriteBytes(data[24..]);
        if (offer.GroupId.Length > 0) Guid.ParseExact(offer.GroupId, "N").TryWriteBytes(data[40..]);
        BinaryPrimitives.WriteUInt16BigEndian(data[56..], checked((ushort)offer.Endpoint.Port));
        BinaryPrimitives.WriteInt32BigEndian(data[58..], checked((int)(offer.ExpiresAt - now)));
        data[62] = (byte)(offer.InGroup ? 1 : 0);
        data[63] = (byte)Encoding.ASCII.GetBytes(offer.Name, data[64..]);
    }

    internal static bool TryRead(ReadOnlySpan<byte> data, Guid query, IPAddress source, out SetupOffer offer)
    {
        offer = null;
        if (query == Guid.Empty || data.Length != Size || !data.StartsWith("MWBSEEN1"u8) || new Guid(data[8..24]) != query) return false;
        var token = new Guid(data[24..40]);
        var group = new Guid(data[40..56]);
        int port = BinaryPrimitives.ReadUInt16BigEndian(data[56..]);
        int remaining = BinaryPrimitives.ReadInt32BigEndian(data[58..]);
        int length = data[63];
        if (token == Guid.Empty || port < 1024 || remaining is < 1 or > SetupDiscovery.LifetimeMs ||
            data[62] > 1 || length is < 1 or > 32 || data[(64 + length)..].ContainsAnyExcept((byte)0)) return false;
        string name = Encoding.ASCII.GetString(data.Slice(64, length));
        if (!ValidName(name)) return false;
        offer = new(name, data[62] == 1, token, new IPEndPoint(source, port), Environment.TickCount64 + remaining,
                    group == Guid.Empty ? "" : group.ToString("N"));
        return true;
    }

    internal static byte[] Invitation(Guid token)
    {
        var data = new byte[24];
        "MWBJOIN1"u8.CopyTo(data);
        token.TryWriteBytes(data.AsSpan(8));
        return data;
    }
}
