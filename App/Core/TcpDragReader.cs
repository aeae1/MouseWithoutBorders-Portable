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

    // A drag threshold is a rectangle around the press. Preserve any excursions
    // beyond the endpoints on each axis, including the threshold crossing on
    // an out-and-back. Keep the furthest bend too. Use real accepted positions,
    // in order, with at most six deliveries even for a noisy 64-frame backlog.
    internal static int KeepPath(MOUSEDATA start, Span<DATA> moves)
    {
        if (moves.Length <= 3) return moves.Length;
        var end = moves[^1].Md;
        int left = Math.Min(start.X, end.X), right = Math.Max(start.X, end.X);
        int top = Math.Min(start.Y, end.Y), bottom = Math.Max(start.Y, end.Y);
        int minX = -1, maxX = -1, minY = -1, maxY = -1, bend = -1;
        long dx = end.X - start.X, dy = end.Y - start.Y, maxArea = 0;
        for (int i = 0; i < moves.Length - 1; i++)
        {
            var point = moves[i].Md;
            if (point.X < left) { left = point.X; minX = i; }
            if (point.X > right) { right = point.X; maxX = i; }
            if (point.Y < top) { top = point.Y; minY = i; }
            if (point.Y > bottom) { bottom = point.Y; maxY = i; }
            long area = Math.Abs(dx * (point.Y - start.Y) - dy * (point.X - start.X));
            if (area > maxArea) { maxArea = area; bend = i; }
        }

        int kept = 0;
        for (int i = 0; i < moves.Length; i++)
            if (i == minX || i == maxX || i == minY || i == maxY || i == bend || i == moves.Length - 1)
                moves[kept++] = moves[i];
        return kept;
    }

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
