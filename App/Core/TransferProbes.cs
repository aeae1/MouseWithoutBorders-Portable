// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Threading;

namespace MouseWithoutBorders.Core;

// Round trips on the paired input sockets, including the time spent waiting
// for the real TCP writer. No fake mouse events, clock synchronization, or
// changes to the peer's ordinary heartbeats and congestion estimates.
internal sealed class TransferProbes : IDisposable
{
    internal const int Request = 0x46540110, Response = Request + 1;
    private const int Interval = 25;
    private readonly LiteLink link;
    private readonly int session;
    private readonly object gate = new();
    private readonly Series samples = new();
    private bool measuring, stopped;
    private TransferActivity activity;
    internal void Track(TransferActivity value) { lock (gate) activity = value; }
    internal Series.Point[] Points() { lock (gate) return samples.Copy(ProbeHistory.Clock, 0); }
    private Exception failure;
    private double next;

    internal TransferProbes(LiteLink link, int session)
    {
        if (session <= 0) throw new ArgumentOutOfRangeException(nameof(session));
        this.link = link;
        this.session = session;
        if (Interlocked.CompareExchange(ref link.Received.TransferSampler, this, null) != null)
            throw new InvalidOperationException("A transfer test is already running.");
        try
        {
            new System.Threading.Thread(Sample) { IsBackground = true, Name = "MWB transfer latency sampler" }.Start();
        }
        catch { Dispose(); throw; }
    }

    internal void Begin()
    {
        lock (gate)
        {
            if (stopped) throw new ObjectDisposedException(nameof(TransferProbes));
            CheckSampler();
            samples.Reset();
            next = ProbeHistory.Clock;
            measuring = true;
            Monitor.Pulse(gate);
        }
    }

    internal void End()
    {
        // Remain registered while late replies drain and during the reverse
        // direction. Only the current file sender originates measurements.
        lock (gate) measuring = false;
    }

    public void Dispose()
    {
        lock (gate)
        {
            stopped = true;
            measuring = false;
            Interlocked.CompareExchange(ref link.Received.TransferSampler, null, this);
            Monitor.Pulse(gate);
        }
    }

    // Fixed deadlines on a dedicated background thread so a synchronous file
    // write or a saturated pool doesn't silently suspend the measurements.
    private void Sample()
    {
        try { Measure(); }
        catch (Exception error)
        {
            // Abort only the experiment if a socket goes away mid-sample.
            // Surface this on the test worker, never on the input threads.
            lock (gate) { failure = error; measuring = false; }
        }
    }

    private void CheckSampler()
    {
        if (failure != null) throw new InvalidOperationException("Transfer test latency sampling stopped.", failure);
    }

    private void Measure()
    {
        while (true)
        {
            int id;
            bool udp;
            lock (gate)
            {
                if (stopped) return;
                if (!measuring) { Monitor.Wait(gate); continue; }
                double now = ProbeHistory.Clock;
                if (now < next)
                {
                    Monitor.Wait(gate, (int)Math.Ceiling(next - now));
                    continue;
                }
                next += Interval;
                if (next <= now) next = now + Interval; // Never replay a backlog of timer ticks.
                udp = link.UdpReady;
                activity?.Sample(now, LinkMetrics.Busy);
                id = samples.Add(now, udp, link.Delay);
                if (id == 0 || !link.Alive) { measuring = false; continue; }
            }
            // Never hold the sampler's lock across either socket or queue.
            link.PostProbe(Request, session, id);
            if (udp) link.ProbeMovement(session, id);
        }
    }

    private static TransferProbes Current(LiteLink link, int session)
    {
        if (link == null || !link.Alive) return null;
        var current = Volatile.Read(ref link.Received.TransferSampler);
        return current != null && current.session == session && current.link.Peer == link.Peer ? current : null;
    }

    internal static bool Control(LiteLink link, MOUSEDATA data)
    {
        if (data.dwFlags is not (Request or Response)) return false;
        var current = Current(link, data.X);
        if (current == null || data.Y <= 0) return true;
        if (data.dwFlags == Request)
            link.PostProbe(Response, data.X, data.Y);
        else if (current.link == link)
            current.Reply(data.Y, false);
        return true;
    }

    internal static bool BeforeSend(LiteLink link, MOUSEDATA data)
    {
        if (data.dwFlags is not (Request or Response)) return true;
        var current = Current(link, data.X);
        if (current == null) return false;
        if (data.dwFlags == Response) return true;
        lock (current.gate)
            return !current.stopped && current.link == link && current.samples.Sending(data.Y, ProbeHistory.Clock);
    }

    // True asks the UDP listener to echo this probe on its originating socket.
    internal static bool Datagram(LiteLink link, int session, int id, bool echo)
    {
        var current = Current(link, session);
        if (current == null || id <= 0) return false;
        if (!echo) return true;
        if (current.link == link) current.Reply(id, true);
        return false;
    }

    private void Reply(int id, bool udp)
    {
        double now = ProbeHistory.Clock;
        lock (gate) samples.Reply(id, udp, now);
    }

    internal TransferLatency Snapshot(int windowMs = 0)
    {
        Series.Point[] rows;
        double now;
        bool complete;
        lock (gate)
        {
            CheckSampler();
            now = ProbeHistory.Clock;
            complete = !measuring;
            rows = samples.Copy(now, windowMs);
        }
        // Keep all sorting off the receiving and writing threads.
        return Series.Summarize(rows, now, complete);
    }

    internal sealed class Series
    {
        internal readonly record struct Point(double Start, bool Udp, double Queue, double TcpMs = -1, double UdpMs = -1);
        private readonly List<Point> rows = new();
        private int first = 1;
        private bool expectUdp;

        internal void Reset()
        {
            first += rows.Count;
            rows.Clear();
            expectUdp = false;
        }

        internal int Add(double now, bool udp, int queued)
        {
            // Bounded to over six minutes at 40 Hz per stage. IDs don't repeat
            // between stages, so old replies never satisfy a new probe.
            if (rows.Count >= 16384) return 0;
            // If UDP was available and drops out under load, count the
            // interruption instead of silently removing it from the sample.
            expectUdp |= udp;
            rows.Add(new(now, expectUdp, queued));
            return first + rows.Count - 1;
        }

        internal bool Sending(int id, double now)
        {
            int index = id - first;
            if ((uint)index >= rows.Count) return false;
            var point = rows[index];
            rows[index] = point with { Queue = Math.Max(0, now - point.Start) };
            return true;
        }

        internal void Reply(int id, bool udp, double now)
        {
            int index = id - first;
            if ((uint)index >= rows.Count) return;
            var point = rows[index];
            if (now < point.Start || (udp ? !point.Udp || point.UdpMs >= 0 : point.TcpMs >= 0)) return;
            rows[index] = udp ? point with { UdpMs = now - point.Start } : point with { TcpMs = now - point.Start };
        }

        internal Point[] Copy(double now, int windowMs)
        {
            if (windowMs <= 0) return rows.ToArray();
            int from = rows.Count;
            while (from > 0 && now - rows[from - 1].Start <= windowMs) from--;
            var copy = new Point[rows.Count - from];
            rows.CopyTo(from, copy, 0, copy.Length);
            return copy;
        }

        internal static TransferLatency Summarize(Point[] rows, double now, bool complete)
        {
            var result = new TransferLatency { Sent = rows.Length };
            var tcp = new List<double>(rows.Length);
            var udp = new List<double>(rows.Length);
            double delta = 0;
            foreach (var point in rows)
            {
                result.QueuePeak = Math.Max(result.QueuePeak, point.Queue);
                bool expired = complete || now - point.Start >= 250;
                if (point.TcpMs >= 0)
                {
                    if (tcp.Count > 0) delta += Math.Abs(point.TcpMs - tcp[^1]);
                    tcp.Add(point.TcpMs);
                }
                else if (expired) result.Missed++;
                if (!point.Udp) continue;
                result.UdpSent++;
                if (point.UdpMs >= 0) udp.Add(point.UdpMs);
                else if (expired) result.UdpMissed++;
            }
            result.Replies = tcp.Count;
            result.UdpReplies = udp.Count;
            if (tcp.Count > 1) result.Jitter = delta / (tcp.Count - 1);
            static double P(List<double> sorted, int percentile) =>
                sorted.Count == 0 ? -1 : sorted[(sorted.Count * percentile + 99) / 100 - 1];
            tcp.Sort();
            udp.Sort();
            result.Median = P(tcp, 50);
            result.P95 = P(tcp, 95);
            result.P99 = P(tcp, 99);
            result.Max = P(tcp, 100);
            result.UdpMedian = P(udp, 50);
            result.UdpP95 = P(udp, 95);
            result.UdpMax = P(udp, 100);
            return result;
        }
    }
}
