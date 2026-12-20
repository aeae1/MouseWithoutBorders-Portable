// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace MouseWithoutBorders.Core;

// Keep the 4 MiB wire chunks. While input is active, give each peer its
// own budget and cap all writers together for a shared network adapter.
internal static class TransferPacing
{
    private const int Slice = 64 * 1024;
    private static readonly Budget Network = new();
    internal static int Slots => LinkMetrics.Busy ? 1 : 4;
    internal static int Gap(bool busy, int rtt, int jitter, int queued)
    {
        if (!busy) return 0;
        if (rtt >= 180 || queued >= 100) return 100;
        if (rtt >= 75 || jitter >= 20 || queued >= 40) return 30;
        if (rtt >= 30 || jitter >= 8 || queued >= 15) return 12;
        return 4;
    }

    internal sealed class Budget
    {
        private sealed class Limit
        {
            internal double Next;
            internal int Gap;
            internal long Changed;
        }

        private readonly Dictionary<string, Limit> limits = new(StringComparer.OrdinalIgnoreCase);
        private double shared;

        // Called under the owner's lock. Account for the smaller clipboard
        // slices and short reads by charging bytes, not a whole time slot.
        internal int Reserve(string peer, int gap, int count, long now)
        {
            if (!limits.TryGetValue(peer, out var limit))
            {
                if (limits.Count >= 16) limits.Clear();
                limits[peer] = limit = new();
            }
            if (gap > limit.Gap || now - limit.Changed >= 250)
            {
                limit.Gap = now - limit.Changed > 1000 ? gap : Math.Max(gap, limit.Gap / 2);
                limit.Changed = now;
            }
            double start = Math.Max(now, limit.Next);
            limit.Next = start + limit.Gap * (double)count / Slice;
            return (int)Math.Ceiling(start - now);
        }

        // Reserve on the shared link only once the peer can write.
        // A backlogged slow peer cannot reserve a gap in front of a fast one.
        internal int ReserveShared(int count, long now)
        {
            double start = Math.Max(now, shared);
            shared = start + 4.0 * count / Slice;
            return (int)Math.Ceiling(start - now);
        }
    }

    internal static void WaitForBudget(string peer, int count, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!LinkMetrics.Busy) return;
        int gap = 4;
        var links = Common.Sk?.Hub.Active;
        if (links != null)
            foreach (var link in links)
                if (string.Equals(peer, link.Name, StringComparison.OrdinalIgnoreCase))
                {
                    gap = Gap(true, link.Rtt, link.Jitter, link.Delay);
                    break;
                }
        int wait;
        lock (Network) wait = Network.Reserve(peer ?? string.Empty, gap, count, Environment.TickCount64);
        if (wait > 0 && token.WaitHandle.WaitOne(wait)) token.ThrowIfCancellationRequested();
        if (!LinkMetrics.Busy) return;
        lock (Network) wait = Network.ReserveShared(count, Environment.TickCount64);
        if (wait > 0 && token.WaitHandle.WaitOne(wait)) token.ThrowIfCancellationRequested();
    }

    internal static void Write(Stream output, ReadOnlySpan<byte> data, CancellationToken token, string peer = null)
    {
        while (!data.IsEmpty)
        {
            int count = Math.Min(data.Length, Slice);
            WaitForBudget(peer, count, token);
            output.Write(data[..count]);
            LinkMetrics.Transfer(count);
            data = data[count..];
        }
    }
}
