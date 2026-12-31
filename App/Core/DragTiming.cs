// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;

namespace MouseWithoutBorders.Core;

// In-memory summaries only. The two PCs use independent clocks, so correlate
// by offer ID and compare durations, never absolute timestamps. Route and
// result are fixed internal labels, never file names, paths or exception text.
internal static class DragTiming
{
    private const int Capacity = 3;
    private static readonly List<DragSample> recent = new(Capacity);
    private static volatile DragSample active;
    internal static DragSample Active => active;
    internal static DragSample For(ID peer) => active is { } sample && sample.Peer == peer ? sample : null;
    internal static long Now => Stopwatch.GetTimestamp();

    internal static DragSample Begin(int offer, bool sending, ID peer, string route)
    {
        lock (recent)
        {
            active?.Finish("Superseded");
            var sample = new DragSample(offer, sending, peer, route);
            if (recent.Count == Capacity) recent.RemoveAt(0);
            recent.Add(sample);
            active = sample;
            return sample;
        }
    }

    internal static void End(string reason) => active?.End(reason);

    internal static void End(DragSample sample, string reason)
    {
        lock (recent)
        {
            // A delayed completion may refer to an earlier crossing of the
            // same offer. Never retire the newer one.
            if (sample != active) return;
            sample.Finish(reason);
            active = null;
        }
    }

    internal static void Append(StringBuilder report)
    {
        DragSample[] copy;
        lock (recent)
        {
            if (recent.Count == 0) return;
            copy = recent.ToArray();
        }
        report.AppendLine();
        report.AppendLine("RECENT FILE DRAGS");
        report.AppendLine("Match offer numbers across PCs. Local times in ms. Gaps include pauses. A dash means no sample.");
        for (int i = copy.Length - 1; i >= 0; --i) copy[i].Append(report);
    }
}

internal sealed class DragSample(int offer, bool sending, ID peer, string route)
{
    internal int Offer { get; } = offer;
    internal bool Sending { get; } = sending;
    internal ID Peer { get; } = peer;
    internal long Started { get; } = DragTiming.Now;
    internal bool Current => DragTiming.Active == this && result == null;
    private readonly DateTime time = DateTime.UtcNow;
    private volatile string result;
    private volatile string path = route;
    private volatile int bytes = -1;
    private long finished, sentTcp, sentUdp, receivedTcp, receivedUdp;
    private long probe = -1, queue = -1, gate = -1, preview = -1, details = -1;
    private long ui = -1, paint = -1, move = -1, connect = -1, handshake = -1;
    private readonly Timeline hook = new(), sent = new(), arrived = new(), applied = new();

    internal void End(string reason) => DragTiming.End(this, reason);
    internal void Finish(string reason)
    {
        finished = DragTiming.Now;
        result = reason ?? "Ended";
    }

    internal void Path(string route, int bytes = -1)
    {
        if (!Current) return;
        if (bytes >= 0) this.bytes = bytes;
        path = route;
    }

    private static void Raise(ref long target, long value)
    {
        long old = Volatile.Read(ref target);
        while (value > old)
        {
            long seen = Interlocked.CompareExchange(ref target, value, old);
            if (seen == old) return;
            old = seen;
        }
    }

    // No allocation, locking or formatting on movement. A UDP report and a
    // TCP checkpoint can be observed concurrently. Never move time backwards.
    internal sealed class Timeline
    {
        private long count, first = -1, last = -1, peak = -1, early = -1;

        internal void Add(long elapsed)
        {
            if (elapsed < 0) return;
            Interlocked.Increment(ref count);
            Interlocked.CompareExchange(ref first, elapsed, -1);
            long prior = Volatile.Read(ref last);
            while (elapsed >= prior)
            {
                long seen = Interlocked.CompareExchange(ref last, elapsed, prior);
                if (seen == prior)
                {
                    if (prior < 0) return;
                    long gap = elapsed - prior;
                    Raise(ref peak, gap);
                    if (elapsed <= 2 * Stopwatch.Frequency) Raise(ref early, gap);
                    return;
                }
                prior = seen;
            }
        }

        internal void Append(StringBuilder report, string label)
        {
            if (count > 0)
                report.AppendLine($"  {label} · {count} moves · first {Ms(first)} · peak gap {Ms(peak)} · first 2 s peak {Ms(early)}");
        }
    }

    internal void Hook() { if (Current) hook.Add(DragTiming.Now - Started); }
    internal void Applied() { if (Current) applied.Add(DragTiming.Now - Started); }
    internal void Sent(bool udp)
    {
        if (!Current) return;
        sent.Add(DragTiming.Now - Started);
        if (udp) Interlocked.Increment(ref sentUdp); else Interlocked.Increment(ref sentTcp);
    }

    internal void Arrived(bool udp)
    {
        if (!Current) return;
        arrived.Add(DragTiming.Now - Started);
        if (udp) Interlocked.Increment(ref receivedUdp); else Interlocked.Increment(ref receivedTcp);
    }

    private void Peak(ref long ticks, long since)
    {
        if (Current && since > 0) Raise(ref ticks, DragTiming.Now - since);
    }

    internal void Probe(long since) => Peak(ref probe, since);
    internal void SendQueue(long since) => Peak(ref queue, since);
    internal void Gate(long since) => Peak(ref gate, since);
    internal void Ui(long since) => Peak(ref ui, since);
    internal void Paint(long since) => Peak(ref paint, since);
    internal void Move(long since) => Peak(ref move, since);
    internal void Connect(long since) => Peak(ref connect, since);
    internal void Handshake(long since) => Peak(ref handshake, since);
    internal void Details() { if (Current) Interlocked.CompareExchange(ref details, DragTiming.Now - Started, -1); }
    internal void Preview() { if (Current) Interlocked.CompareExchange(ref preview, DragTiming.Now - Started, -1); }

    private static string Ms(long ticks) => ticks < 0 ? "-" : (ticks * 1000d / Stopwatch.Frequency).ToString("0.00", CultureInfo.InvariantCulture);

    internal void Append(StringBuilder report)
    {
        string outcome = result;
        long duration = (outcome == null ? DragTiming.Now : finished) - Started;
        int size = bytes;
        report.AppendLine($"{time.ToLocalTime():HH:mm:ss.fff} · offer {Offer} · {(Sending ? "source" : "receiver")} · {outcome ?? "Active"} · {Ms(duration)} ms · {path} · preview bytes {(size < 0 ? "-" : size.ToString(CultureInfo.InvariantCulture))}");
        if (probe >= 0) report.AppendLine($"  Explorer probe {Ms(probe)}");
        if (!Sending)
            report.AppendLine($"  Preview shown {Ms(preview)} · details {Ms(details)} · peak UI wait {Ms(ui)} · move {Ms(move)} · paint {Ms(paint)}");
        if (connect >= 0 || handshake >= 0)
            report.AppendLine($"  Preview connect {Ms(connect)} · handshake {Ms(handshake)}");
        hook.Append(report, "Local mouse");
        sent.Append(report, "Sent");
        arrived.Append(report, "Arrived");
        applied.Append(report, "Applied");
        if (sentTcp + sentUdp > 0 || queue >= 0)
            report.AppendLine($"  Sent TCP {sentTcp} UDP {sentUdp} · peak send queue wait {Ms(queue)}");
        if (receivedTcp + receivedUdp > 0 || gate >= 0)
            report.AppendLine($"  Arrived TCP {receivedTcp} UDP {receivedUdp} · peak gate wait {Ms(gate)}");
    }
}
