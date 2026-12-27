// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace MouseWithoutBorders.Core;

// The peer can select one of two recipes, never an arbitrary file, size,
// duration, rate or destination. Reverse the sweep and direction order on
// the second pass so warm-up or a busy minute is less likely to bias a rate.
internal readonly record struct TransferPhase(int Step, int Pass, bool Forward, string Mode,
    int Target, int DurationMs, int CapMiB, int Chunk = TransferWire.Chunk)
{
    internal const int MiB = 1024 * 1024;
    internal string Direction => Forward ? "A to B" : "B to A";
    internal long Limit => (long)CapMiB * MiB;

    internal static TransferPhase[] Plan(bool full)
    {
        var result = new List<TransferPhase>();
        int[] rates = full ? [6, 8, 10, 12] : [8];
        for (int pass = 1; pass <= (full ? 2 : 1); pass++)
        foreach (bool forward in new[] { pass == 1, pass != 1 })
        {
            void Add(string mode, int seconds, int cap, int rate = 0) =>
                result.Add(new(result.Count + 1, pass, forward, mode, rate, seconds * 1000, cap));
            void Order(params (string name, int seconds, int cap)[] tests)
            {
                if (pass == 2) Array.Reverse(tests);
                foreach (var t in tests) Add(t.name, t.seconds, t.cap);
            }

            Add("Idle", 6, 0);
            if (full) Order(("1.2.8", 8, 128), ("Precise", 8, 128), ("Open", 7, 320), ("Stream", 7, 320));
            else Order(("1.2.8", 6, 96), ("Precise", 6, 96), ("Stream", 5, 160));
            foreach (int rate in pass == 1 ? rates : rates.Reverse())
            {
                int seconds = full ? 6 : 5;
                Add("Fixed", seconds, rate * seconds, rate);
            }
            if (full)
            {
                Add("Idle", 6, 0);
                Order(("Adaptive", 13, 224), ("Balanced", 15, 256), ("Latency", 15, 256));
                Add("Idle", 6, 0);
                Order(("Switch 1.2.8", 12, 256), ("Switch Balanced", 12, 256), ("Switch Latency", 12, 256));
            }
            else
            {
                Add("Balanced", 9, 128);
                Add("Latency", 9, 128);
                Add("Switch Balanced", 12, 160);
            }
            Add("Live", full ? 14 : 10, full ? 288 : 144);
        }
        return result.ToArray();
    }
}

// Local trial only. No global rate or setting is changed. One feedback
// decision every 600 ms, using the preceding window on the input channel.
internal sealed class TrialGovernor
{
    private readonly TransferLatency idle;
    private int calm, warm, cooldown;
    internal int Emergency { get; private set; }
    private readonly bool latencyFirst;

    internal double Rate { get; private set; } = 8;
    internal double High { get; private set; } = 8;
    internal double Low { get; private set; } = 8;
    internal int Raises { get; private set; }
    internal int Cuts { get; private set; }
    internal int Blind { get; private set; }
    internal int TcpPressure { get; private set; }
    internal int QueuePressure { get; private set; }
    internal int UdpPressure { get; private set; }

    internal TrialGovernor(TransferLatency idle, bool latencyFirst = false)
    {
        this.idle = idle ?? new TransferLatency();
        this.latencyFirst = latencyFirst;
    }

    internal void Engage()
    {
        // Do not carry an aggressive rate through an idle-to-active edge.
        Rate = Math.Min(Rate, 8);
        calm = warm = cooldown = 0;
    }

    // v2 reviews a rolling 1.5 s sample every half second. Only the fresh
    // portion can trigger the emergency response, so an isolated old spike
    // cannot halve the budget repeatedly as the window advances.
    internal void Update(TransferLatency window, TransferLatency fresh)
    {
        bool udp = idle.UdpReplies >= 10 && idle.UdpP95 >= 0;
        bool blind = idle.Replies < 20 || idle.P95 < 0 || window.Replies < 6 || window.P95 < 0;
        double naturalLoss = udp ? Math.Min(.05, idle.UdpMissed / (double)Math.Max(1, idle.UdpSent)) : 0;
        double allowance = latencyFirst ? 9 : 15;
        double floor = latencyFirst ? 24 : 32;
        double median = latencyFirst ? 6 : 10;
        bool tcp = window.Missed > 0 || window.Median > idle.Median + median ||
            window.P95 > Math.Max(floor, Math.Min(idle.P95, 40) + allowance);
        bool wireless = udp && (window.UdpReplies < 3 ||
            (window.UdpMissed >= 2 && window.UdpMissed > window.UdpSent * (naturalLoss + .02)) ||
            window.UdpP95 > Math.Max(floor, Math.Min(idle.UdpP95, 40) + allowance) ||
            window.UdpMedian > idle.UdpMedian + median);
        bool queued = window.QueuePeak >= 15;
        bool emergency = fresh.Missed > 0 || fresh.QueuePeak >= 40 || fresh.Max >= 180 ||
            fresh.P95 >= 85 || (udp && (fresh.UdpP95 >= 85 ||
            (fresh.UdpMissed >= 3 && fresh.UdpMissed > .15 * fresh.UdpSent)));
        if (blind) Blind++;
        if (queued) QueuePressure++;
        if (wireless) UdpPressure++;
        if (tcp) TcpPressure++;
        if (cooldown > 0) cooldown--;
        if (emergency || blind || tcp || wireless || queued)
        {
            calm = 0;
            if (++warm < 2 && !emergency) return;
            if (cooldown > 0 && !emergency) return;
            warm = 0;
            cooldown = 3;
            if (emergency) Emergency++;
            if (Rate > 2) Cuts++;
            Rate = Math.Max(2, Rate * (emergency ? .5 : .85));
            Low = Math.Min(Low, Rate);
            return;
        }
        warm = 0;
        // Hold close to the target latency. Growth needs two healthy windows.
        if (cooldown > 0 || window.QueuePeak >= 10 || window.Median > idle.Median + median * .85 ||
            (udp && window.UdpMedian > idle.UdpMedian + median * .85)) { calm = 0; return; }
        if (++calm < 2) return;
        calm = 0;
        if (Rate < 96) Raises++;
        Rate = Math.Min(96, Rate * 1.15);
        High = Math.Max(High, Rate);
    }


    internal void Observe(TransferLatency window)
    {
        bool udp = idle.UdpReplies >= 10 && idle.UdpP95 >= 0;
        bool blind = idle.Replies < 20 || idle.P95 < 0 || window.Replies < 6 || window.P95 < 0;
        bool tcp = window.Missed > 0 || (!blind && (window.P95 > idle.P95 + 8 || window.Max > idle.P99 + 20));
        bool lostUdp = udp && (window.UdpReplies < 3 || window.UdpMissed > 0 || window.UdpP95 > idle.UdpP95 + 8);
        bool queued = window.QueuePeak >= 20;
        if (blind || tcp || lostUdp || queued)
        {
            // Count overlapping causes even if already at the floor.
            if (blind) Blind++;
            if (tcp) TcpPressure++;
            if (queued) QueuePressure++;
            if (lostUdp) UdpPressure++;
            calm = 0;
            if (Rate > 1) Cuts++;
            Rate = Math.Max(1, Rate * 0.65);
            Low = Math.Min(Low, Rate);
        }
        else if (window.P95 > idle.P95 + 4 || window.QueuePeak >= 10 ||
                 (udp && window.UdpP95 > idle.UdpP95 + 4)) calm = 0;
        else if (++calm >= 2)
        {
            calm = 0;
            if (Rate < 96) Raises++;
            Rate = Math.Min(96, Rate + Math.Max(1, Rate * 0.25));
            High = Math.Max(High, Rate);
        }
    }
}

// Schedule slices against elapsed time instead of charging a whole Windows
// timer tick for every 64 KiB. Bound catch-up after socket or scheduling stalls.
internal sealed class TrialPacer
{
    internal const int Slice = 64 * 1024;
    private TransferPacing.Budget budget = new();
    private int effective;
    private long changed;
    internal double RequestedMs { get; private set; }
    internal void Reset()
    {
        budget = new();
        effective = 0;
        changed = 0;
        due = 0;
    }
    internal int Smoothed(int gap, long now)
    {
        // Mirror 1.2.8's single-peer gap decay and shared 4 ms minimum.
        if (gap > effective || now - changed >= 250)
        {
            effective = now - changed > 1000 ? gap : Math.Max(gap, effective / 2);
            changed = now;
        }
        return Math.Max(4, effective);
    }
    private double due;
    internal double Reserve(double now, double rate, int count)
    {
        double next = Math.Max(now - 16, due == 0 ? now : due);
        due = next + 1000.0 * count / (rate * TransferPhase.MiB);
        return Math.Max(0, next - now);
    }

    internal void Wait(string mode, double rate, int count, int gap, CancellationToken token, TransferClock clock = null)
    {
        token.ThrowIfCancellationRequested();
        if (mode == "1.2.8")
        {
            // Force the active-input branch of the released algorithm. Keep
            // reservations separate from actual file and clipboard traffic.
            void Sleep(int delay)
            {
                RequestedMs += delay;
                Pause(delay, token);
            }
            Sleep(budget.Reserve("test", gap, count, Environment.TickCount64));
            Sleep(budget.ReserveShared(count, Environment.TickCount64));
        }
        else if (mode == "Adaptive")
        {
            int delay = (int)Math.Ceiling(Reserve(ProbeHistory.Clock, rate, count));
            RequestedMs += delay;
            Pause(delay, token);
        }
        else if (mode is "Fixed" or "Precise" or "Balanced" or "Latency")
        {
            if (mode == "Precise") rate = 62.5 / Smoothed(gap, Environment.TickCount64);
            double now = ProbeHistory.Clock;
            double delay = Reserve(now, rate, count);
            RequestedMs += delay;
            if (delay > 0) clock.WaitUntil(now + delay, token);
        }
    }

    internal static void Pause(int ms, CancellationToken token)
    {
        if (ms > 0 && token.WaitHandle.WaitOne(ms)) token.ThrowIfCancellationRequested();
    }
}
