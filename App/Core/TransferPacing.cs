// Licensed under the MIT license.
using System;
using System.IO;
using System.Threading;

namespace MouseWithoutBorders.Core;

// Pace all file writers together, including transfers already in progress.
// The on-wire 4 MiB hash/chunk format stays compatible with Portable.
internal static class TransferPacing
{
    private static readonly object Gate = new();
    private static long next;
    internal static int Slots => LinkMetrics.Busy ? 1 : 4;
    internal static int Gap(bool busy, int rtt, int jitter, int queued)
    {
        if (!busy) return 0;
        if (rtt >= 180 || queued >= 100) return 100;
        if (rtt >= 75 || jitter >= 20 || queued >= 40) return 30;
        if (rtt >= 30 || jitter >= 8 || queued >= 15) return 12;
        return 4;
    }

    private static int GapForNetwork()
    {
        if (!LinkMetrics.Busy) return 0;
        int gap = 4;
        var links = Common.Sk?.Hub.Active;
        if (links != null)
            foreach (var link in links)
                gap = Math.Max(gap, Gap(true, link.Rtt, link.Jitter, link.Delay));
        return gap;
    }

    internal static void Write(Stream output, ReadOnlySpan<byte> data, CancellationToken token)
    {
        while (!data.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            int gap = GapForNetwork();
            if (gap != 0)
            {
                int wait;
                lock (Gate)
                {
                    long now = Environment.TickCount64;
                    next = Math.Max(now, next);
                    wait = (int)Math.Min(500, next - now);
                    next += gap;
                }
                if (wait > 0 && token.WaitHandle.WaitOne(wait)) token.ThrowIfCancellationRequested();
            }
            int count = Math.Min(data.Length, 64 * 1024);
            output.Write(data[..count]);
            LinkMetrics.Transfer(count);
            data = data[count..];
        }
    }
}
