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
        int[] rates = full ? [2, 5, 10, 16, 24, 40, 64, 96] : [5, 16, 40];
        for (int pass = 1; pass <= (full ? 2 : 1); pass++)
        foreach (bool forward in new[] { pass == 1, pass != 1 })
        {
            void Add(string mode, int seconds, int cap, int rate = 0, int chunk = TransferWire.Chunk) =>
                result.Add(new(result.Count + 1, pass, forward, mode, rate, seconds * 1000, cap, chunk));
            Add("Idle", full ? 7 : 4, 0);
            if (pass == 1) Add("1.2.8", full ? 8 : 5, full ? 128 : 80);
            foreach (int rate in pass == 1 ? rates : rates.Reverse())
            {
                int seconds = full ? 5 : 4;
                int cap = Math.Min(full ? 368 : 160, (rate * seconds + 3) / 4 * 4);
                Add("Fixed", seconds, cap, rate);
            }
            if (pass == 2) Add("1.2.8", 8, 128);
            if (pass == 1) Add("Open", full ? 6 : 4, full ? 320 : 160);
            if (full) Add("Small", 6, 320, chunk: 512 * 1024);
            Add("Disk", full ? 6 : 4, full ? 320 : 160);
            if (pass == 2) Add("Open", 6, 320);
            Add("Adaptive", full ? 16 : 9, full ? 448 : 240);
        }
        return result.ToArray();
    }
}

// Local trial only. No global rate or setting is changed. One feedback
// decision every 600 ms, using the preceding window on the input channel.
internal sealed class TrialGovernor
{
    private readonly TransferLatency idle;
    private int calm;
    internal double Rate { get; private set; } = 8;
    internal double High { get; private set; } = 8;
    internal double Low { get; private set; } = 8;
    internal int Raises { get; private set; }
    internal int Cuts { get; private set; }
    internal int Blind { get; private set; }
    internal int TcpPressure { get; private set; }
    internal int QueuePressure { get; private set; }
    internal int UdpPressure { get; private set; }

    internal TrialGovernor(TransferLatency idle) => this.idle = idle;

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
    private readonly TransferPacing.Budget budget = new();
    private double due;
    internal double Reserve(double now, double rate, int count)
    {
        double next = Math.Max(now - 16, due == 0 ? now : due);
        due = next + 1000.0 * count / (rate * TransferPhase.MiB);
        return Math.Max(0, next - now);
    }

    internal void Wait(string mode, double rate, int count, int gap, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (mode == "1.2.8")
        {
            // Force the active-input branch of the released algorithm. Keep
            // reservations separate from actual file and clipboard traffic.
            Pause(budget.Reserve("test", gap, count, Environment.TickCount64), token);
            Pause(budget.ReserveShared(count, Environment.TickCount64), token);
        }
        else if (mode is "Fixed" or "Adaptive")
            Pause((int)Math.Ceiling(Reserve(ProbeHistory.Clock, rate, count)), token);
    }

    internal static void Pause(int ms, CancellationToken token)
    {
        if (ms > 0 && token.WaitHandle.WaitOne(ms)) token.ThrowIfCancellationRequested();
    }
}
