// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace MouseWithoutBorders.Core;

// One minute at the fastest probe rate (one per 300 ms) fits in 256
// entries. Only the visible settings tab requests sorted snapshots.
internal sealed class ProbeHistory(int timeoutMs)
{
    internal const int Window = 60000;
    private const int Capacity = 256;
    internal readonly record struct Sample(double Sent, double Elapsed);
    private readonly record struct Entry(int Token, double Sent, double Elapsed);
    private readonly Entry[] entries = new Entry[Capacity];
    private int sequence, count;
    internal static double Clock => Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency);

    internal int Begin(double now)
    {
        lock (entries)
        {
            int token = unchecked(++sequence);
            entries[token & (Capacity - 1)] = new(token, now, -1);
            count = Math.Min(count + 1, Capacity);
            return token;
        }
    }

    internal void Reset()
    {
        lock (entries)
        {
            count = 0;
            Array.Clear(entries);
            // Keep the sequence so late echoes cannot match a fresh probe.
        }
    }

    internal bool Reply(int token, double now, out double elapsed)
    {
        lock (entries)
        {
            int index = token & (Capacity - 1);
            Entry item = entries[index];
            elapsed = now - item.Sent;
            if (item.Token != token || item.Elapsed >= 0 || elapsed < 0 || elapsed > timeoutMs) return false;
            entries[index] = item with { Elapsed = elapsed };
            return true;
        }
    }

    internal readonly record struct Load(int Replies, int Misses, bool Fresh, double NewPeak, bool Slow, bool HeardRecently);

    // Read at most twice a second on the file worker. A normal peer sends
    // about 3 TCP and 5 UDP heartbeats per window. Exclude pending requests,
    // and count a timeout in the window where it actually expired.
    internal Load Feedback(double now, double since)
    {
        // Cap the baseline so prolonged congestion cannot gradually make
        // round trips above 75 ms look healthy.
        double low = 50, peak = 0;
        int replies = 0, missed = 0;
        bool fresh = false, heard = false;
        Span<double> recent = stackalloc double[12];
        lock (entries)
        {
            for (int i = 0; i < count; i++)
            {
                var item = entries[unchecked(sequence - i) & (Capacity - 1)];
                double age = now - item.Sent;
                if (age > Window) break;
                if (age < 0) continue;
                if (item.Elapsed < 0)
                {
                    if (age > timeoutMs && age <= timeoutMs + 1500) missed++;
                    continue;
                }
                double reply = item.Sent + item.Elapsed;
                if (reply > now) continue;
                if (reply > now - 2500) heard = true;
                low = Math.Min(low, item.Elapsed);
                if (reply <= now - 1500) continue;
                if (replies < recent.Length) recent[replies++] = item.Elapsed;
                if (reply > since) { fresh = true; peak = Math.Max(peak, item.Elapsed); }
            }
        }
        // Use a recent low as the latency floor. An isolated outlier doesn't
        // mean sustained congestion, even on a sparsely sampled connection.
        int high = 0;
        foreach (double value in recent[..replies])
            if (value > low + 25) high++;
        return new(replies, missed, fresh, peak, high >= 2 && high * 2 > replies, heard);
    }

    internal Snapshot Read(double now)
    {
        var samples = new List<Sample>();
        int missed = 0;
        lock (entries)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                var entry = entries[unchecked(sequence - i) & (Capacity - 1)];
                double age = now - entry.Sent;
                if (age < 0 || age > Window) continue;
                if (entry.Elapsed >= 0) samples.Add(new(entry.Sent, entry.Elapsed));
                else if (age > timeoutMs) missed++; // Never count pending echoes as loss.
            }
        }
        return new Snapshot(now, samples.ToArray(), missed);
    }

    internal sealed class Snapshot(double time, Sample[] samples, int missed)
    {
        private readonly double[] sorted = samples.Select(p => p.Elapsed).Order().ToArray();
        internal readonly double Time = time;
        internal readonly Sample[] Samples = samples;
        internal int Matched => Samples.Length;
        internal int Missed => missed;
        internal int Total => Matched + Missed;
        internal double? Loss => Total == 0 ? null : Missed * 100d / Total;
        internal double? Percentile(int p) => sorted.Length == 0 ? null
            : sorted[Math.Clamp((int)Math.Ceiling(sorted.Length * p / 100d) - 1, 0, sorted.Length - 1)];
    }
}
