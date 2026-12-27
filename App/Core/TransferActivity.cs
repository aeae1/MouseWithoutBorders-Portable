// Licensed under the MIT license.
using System;
using System.Collections.Generic;

namespace MouseWithoutBorders.Core;

// A schedule changes only the experiment's pacing flag. It cannot inject
// events or affect the shared input counters. Live also observes the busy
// flag on probe ticks so a blocked socket writer cannot hide a slow reaction.
internal sealed class TransferActivity
{
    private readonly List<(double Start, double End)> windows = new();
    private readonly double start;
    private readonly bool live;
    private readonly long openBudget;
    private int segment;
    private long previousBytes;
    private double entered, reacted = -1;
    internal bool Engaged { get; private set; }
    internal bool Changed { get; private set; }
    internal long Bytes { get; private set; }
    internal bool Finished => !live && segment == 4;

    internal TransferActivity(double start, bool live, long limit)
    {
        this.start = entered = start;
        this.live = live;
        openBudget = limit / 4;
    }

    internal void Sample(double now, bool busy)
    {
        if (!live) return;
        lock (windows)
        {
            bool before = windows.Count > 0 && double.IsPositiveInfinity(windows[^1].End);
            if (busy == before) return;
            now = Math.Max(start, now);
            if (busy) windows.Add((windows.Count == 0 ? now : Math.Max(windows[^1].End, now), double.PositiveInfinity));
            else windows[^1] = (windows[^1].Start, Math.Max(windows[^1].Start, now));
        }
    }

    internal bool BeforeSlice(double now, long offset, int count, bool busy)
    {
        lock (windows)
        {
            if (live) Sample(now, busy);
            else if (segment < 4)
            {
                // Two 2 s open + 4 s active cycles. Cap each open burst on
                // fast LANs to leave room to measure the actual transition.
                bool open = segment % 2 == 0;
                double deadline = entered + (open ? 2000 : 4000);
                if (now >= deadline || (open && offset - previousBytes >= openBudget))
                {
                    if (open) windows.Add((Math.Min(now, deadline), double.PositiveInfinity));
                    else windows[^1] = (windows[^1].Start, deadline);
                    segment++;
                    entered = now;
                    previousBytes = offset;
                }
            }
            bool active = windows.Count > 0 && double.IsPositiveInfinity(windows[^1].End);
            Changed = active != Engaged;
            if (active)
            {
                if (Changed) reacted = Math.Max(reacted, Math.Max(0, now - windows[^1].Start));
                Bytes += count;
            }
            Engaged = active;
            return active;
        }
    }

    // Called after the sampler and the sender have stopped. Use timestamps
    // of the original requests, including replies that arrived after release.
    internal void Finish(TransferTrial row, double stop, TransferProbes.Series.Point[] points)
    {
        lock (windows)
        {
            row.Switches = windows.Count;
            row.ReactMs = reacted;
            row.ActiveBytes = Bytes;
            foreach (var w in windows) row.ActiveMs += Math.Max(0, Math.Min(stop, w.End) - w.Start);
            var active = new List<TransferProbes.Series.Point>();
            var onset = new List<TransferProbes.Series.Point>();
            int i = 0;
            foreach (var point in points)
            {
                while (i < windows.Count && point.Start >= windows[i].End) i++;
                if (i == windows.Count || point.Start < windows[i].Start || point.Start >= stop) continue;
                active.Add(point);
                if (point.Start < windows[i].Start + 1000) onset.Add(point);
            }
            row.Active = TransferProbes.Series.Summarize(active.ToArray(), stop, true);
            row.Onset = TransferProbes.Series.Summarize(onset.ToArray(), stop, true);
        }
    }
}
