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
    private static readonly FilePacing Unmeasured = new();
    internal static int Slots => LinkMetrics.FileBusy ? 1 : 4;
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
        private double shared, fileDeadline;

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

        // Clipboard traffic and the 1.2.8 lab comparison keep their original
        // 4 ms schedule. Files use a separate, faster adapter budget.
        internal double SharedDeadline(int count, double now)
        {
            double start = Math.Max(now, shared);
            shared = start + 4.0 * count / Slice;
            return start;
        }

        internal int ReserveShared(int count, long now) => (int)Math.Ceiling(SharedDeadline(count, now) - now);

        // Charge only after the peer is ready, so a slow peer cannot reserve
        // ahead of a fast one. Clipboard traffic consumes capacity first.
        internal double ReserveAdapter(int count, double now) =>
            FilePacing.ReserveBytes(ref fileDeadline, now, count, FilePacing.Max);
    }

    private static LiteLink Find(string peer)
    {
        var links = Common.Sk?.Hub.Active;
        if (links != null)
            foreach (var link in links)
                if (string.Equals(peer, link.ConnectedName, StringComparison.OrdinalIgnoreCase) && link.Alive)
                    return link;
        return null;
    }

    // Retain 1.2.8's clipboard policy and aggregate clipboard limit. The
    // caller checks for a newer copy before handing us each 64 KiB slice.
    internal static void WriteClipboard(Stream output, ReadOnlySpan<byte> data, CancellationToken token, string peer)
    {
        token.ThrowIfCancellationRequested();
        if (LinkMetrics.Busy)
        {
            var link = Find(peer);
            int gap = link == null ? 4 : Gap(true, link.Rtt, link.Jitter, link.Delay);
            int wait;
            lock (Network) wait = Network.Reserve(peer ?? string.Empty, gap, data.Length, Environment.TickCount64);
            if (wait > 0 && token.WaitHandle.WaitOne(wait)) token.ThrowIfCancellationRequested();
            if (LinkMetrics.Busy)
            {
                lock (Network) wait = Network.ReserveShared(data.Length, (long)ProbeHistory.Clock);
                if (wait > 0 && token.WaitHandle.WaitOne(wait)) token.ThrowIfCancellationRequested();
            }
        }
        token.ThrowIfCancellationRequested();
        output.Write(data);
        LinkMetrics.Transfer(data.Length);
        if (LinkMetrics.FileBusy)
            lock (Network) Network.ReserveAdapter(data.Length, ProbeHistory.Clock);
    }

    // Each sending worker owns its timer, created only if a wait is needed.
    // Writers to the same peer reserve from the same connection budget.
    internal sealed class FileSender(string peer) : IDisposable
    {
        private TransferClock clock;
        private FilePacing last;

        private void Until(double deadline, CancellationToken token)
        {
            // Several already-running writers can be queued when input starts.
            // Don't sleep past the return to idle, even during a queue emergency.
            while (true)
            {
                double now = ProbeHistory.Clock;
                if (deadline <= now) break;
                long remaining = LinkMetrics.FileBusyRemaining;
                if (remaining == 0) break;
                double wake = Math.Min(deadline, now + remaining);
                (clock ??= new TransferClock()).WaitUntil(wake, token);
                if (wake == deadline) break;
            }
            token.ThrowIfCancellationRequested();
        }

        internal void Wait(int count, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!LinkMetrics.FileBusy)
            {
                if (last != null)
                {
                    lock (Network) if (!LinkMetrics.FileBusy) last.Idle();
                    last = null;
                }
                return;
            }
            var link = Find(peer);
            int delay = link?.Delay ?? 0;
            double due;
            lock (Network)
            {
                double now = ProbeHistory.Clock;
                last = link?.Files ?? Unmeasured;
                due = link == null ? Unmeasured.Reserve(now, count, 0, null, null)
                                   : link.ReserveFile(now, count, delay);
            }
            Until(due, token);
            if (!LinkMetrics.FileBusy) return;
            lock (Network) due = Network.ReserveAdapter(count, ProbeHistory.Clock);
            Until(due, token);
        }

        internal void Write(Stream output, ReadOnlySpan<byte> data, CancellationToken token)
        {
            while (!data.IsEmpty)
            {
                int count = Math.Min(data.Length, Slice);
                Wait(count, token);
                output.Write(data[..count]);
                LinkMetrics.Transfer(count);
                data = data[count..];
            }
        }

        public void Dispose() => clock?.Dispose();
    }

    internal static void Write(Stream output, ReadOnlySpan<byte> data, CancellationToken token, string peer = null)
    {
        using var sender = new FileSender(peer);
        sender.Write(output, data, token);
    }
}
