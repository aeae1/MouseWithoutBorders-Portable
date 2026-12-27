// Licensed under the MIT license.
using System;

namespace MouseWithoutBorders.Core;

// One budget for all file writers using the same authenticated connection.
// Reuse the ordinary TCP and UDP heartbeats. The lab's 25 ms probe stream
// would add traffic and its sample-count thresholds don't fit these clocks.
internal sealed class FilePacing
{
    private const double Start = 16;
    internal const double Max = 64; // MiB/s across all active file writers.
    private double previous = double.NegativeInfinity, review, next;
    private int calm, stressed, cooldown, queuePeak;
    internal double Rate { get; private set; } = Start;

    internal void Idle()
    {
        // Drop queued time but retain a recent slowdown across a short pause.
        next = 0;
        calm = stressed = queuePeak = 0;
        Rate = Math.Min(Start, Rate);
    }

    // Serialized by the common reservation lock. No waits or network I/O here.
    internal double Reserve(double now, int bytes, int queue, ProbeHistory tcp, ProbeHistory udp)
    {
        if (now - previous > 1000)
        {
            Rate = Start;
            calm = stressed = cooldown = queuePeak = 0;
            review = now - 500;
            next = now;
        }
        previous = now;
        queuePeak = Math.Max(queuePeak, queue);
        if (now - review >= 500)
        {
            Update(tcp?.Feedback(now, review) ?? default, udp?.Feedback(now, review) ?? default);
            review = now;
            queuePeak = 0;
        }

        // Protect a backed-up input queue immediately. A single coarse
        // Windows clock tick can look like 15–16 ms of queueing.
        double limit = queue >= 100 ? 0.625 : queue >= 40 ? 2 : queue >= 25 ? 8 : Max;
        return ReserveBytes(ref next, now, bytes, Math.Min(limit, Rate));
    }

    // Use fractional deadlines even at the ceiling (0.977 ms per 64 KiB).
    // Bound catch-up after an oversleep or blocked socket to half a slice.
    internal static double ReserveBytes(ref double due, double now, int bytes, double rate)
    {
        double interval = 1000d * bytes / (1048576 * rate);
        double slot = due == 0 ? now : Math.Max(due, now - Math.Min(4, interval / 2));
        due = slot + interval;
        return Math.Max(now, slot);
    }

    private void Update(ProbeHistory.Load tcp, ProbeHistory.Load udp)
    {
        // A missing measurement is never evidence that we can speed up.
        // Only new replies can trigger the sharp cut. Do not count an old
        // spike again on each overlapping 1.5-second window.
        bool severe = queuePeak >= 40 || tcp.NewPeak >= 120 || udp.NewPeak >= 120;
        // A blocked UDP path should not continuously throttle a healthy TCP link.
        bool pressure = queuePeak >= 25 || tcp.Slow || udp.Slow || (udp.HeardRecently && udp.Misses >= 2);
        if (cooldown > 0) cooldown--;
        if (tcp.Replies == 0)
        {
            Rate = Math.Min(Rate, 5);
            pressure = true;
        }
        if (severe || pressure)
        {
            calm = 0;
            if (!severe && (++stressed < 2 || cooldown > 0)) return;
            Rate = Math.Max(2, Rate * (severe ? .5 : .85));
            stressed = 0;
            cooldown = 3;
            return;
        }
        stressed = 0;
        if (cooldown > 0 || !tcp.Fresh || tcp.Replies < 2 || queuePeak >= 20 ||
            tcp.NewPeak > 75 || udp.NewPeak > 75)
        {
            calm = 0;
            return;
        }
        if (++calm < 2) return;
        calm = 0;
        Rate = Math.Min(Max, Rate * 1.25);
    }
}
