// Licensed under the MIT license.
using System;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

// One reader per TCP connection. Keep the normal blocking read for the first
// frame. During a drag, look only at frames already waiting behind it.
internal sealed class TcpDragReader(TcpSk tcp)
{
    internal const int MaxBatch = 64;
    private readonly DATA[] following = new DATA[MaxBatch - 1];
    private DATA buffered;
    private int bufferedSize;

    internal DATA Read(out int bytesReceived)
    {
        if (buffered == null) return SocketStuff.TcpReceiveData(tcp, out bytesReceived);
        var packet = buffered;
        buffered = null;
        bytesReceived = bufferedSize;
        return packet;
    }

    internal static bool AbsoluteMove(DATA packet) => InputQueue.Move(packet) && InputQueue.Absolute(packet.Md);

    internal static bool CanFollow(DATA previous, DATA next) =>
        AbsoluteMove(next) && next.Src == previous.Src && next.Des == previous.Des &&
        unchecked(next.Id - previous.Id) > 0;

    // The caller has already identified an absolute left drag. Never wait
    // for another sample. Reserve a full extended frame before each read,
    // even though a move occupies only 32 bytes. Never read past a barrier.
    internal ReadOnlySpan<DATA> TakeFollowing(DATA first)
    {
        int available = tcp.BackingSocket.Available;
        int count = 0;
        var previous = first;
        while (available >= Package.PACKAGE_SIZE_EX && count < following.Length)
        {
            var next = SocketStuff.TcpReceiveData(tcp, out int bytes);
            if (!CanFollow(previous, next))
            {
                buffered = next;
                bufferedSize = bytes;
                break;
            }

            following[count++] = previous = next;
            available -= Package.PACKAGE_SIZE;
        }
        return following.AsSpan(0, count);
    }
}
