// Licensed under the MIT license.
using System;
using System.Drawing;

namespace MouseWithoutBorders.Core;

// One gesture per input source. This is only consulted at a permitted edge,
// after the existing corner, layout and switch cooldown checks have passed.
internal struct EdgePush
{
    private enum Side { None, Left, Right, Top, Bottom }
    private static string Name(Side edge) => edge switch
    {
        Side.Top => "Top", Side.Bottom => "Bottom", Side.Left => "Left", _ => "Right",
    };
    private Side side;
    private ID origin, destination;
    private int level, epoch, credit, activeMs;
    private long start, deadline;
    private EdgeProfile profile;
    private EdgeReading reading;
    private int along, energy;
    internal string ExitSide { get; private set; }
    private static readonly EdgeProfile Original = EdgeProfile.Default(EdgeMode.Original);
    internal readonly bool Active => profile != null;

    // The low-level hook reports the proposed local position before Windows
    // clips it to the desktop. At a parked remote pointer, use the signed
    // motion instead, since the virtual cursor has already been limited.
    internal static Point DecodeMotion(int dx, int dy)
    {
        static int Decode(int value) => Math.Abs((long)value) < Event.MOVE_MOUSE_RELATIVE
            ? 0 : value - Math.Sign(value) * Event.MOVE_MOUSE_RELATIVE;
        return new Point(Decode(dx), Decode(dy));
    }

    // A diagonal push can overshoot both axes. The handoff must still use
    // a valid position on the display, including desktops with negative origins.
    internal static Point OnScreen(MyRectangle bounds, int x, int y) =>
        bounds.Right > bounds.Left && bounds.Bottom > bounds.Top
            ? new Point(Math.Clamp(x, bounds.Left, bounds.Right - 1), Math.Clamp(y, bounds.Top, bounds.Bottom - 1))
            : new Point(x, y);

    private static (Side side, long outward) Contact(MyRectangle bounds, int x, int y, Point? motion)
    {
        // Match MachineStuff's side precedence at corners. Never count
        // distance travelled toward the screen edge as a push past it.
        Side edge;
        long outward;
        if (x <= bounds.Left)
        {
            edge = Side.Left;
            outward = motion.HasValue ? -(long)motion.Value.X : (long)bounds.Left - x;
        }
        else if (x >= bounds.Right - 1)
        {
            edge = Side.Right;
            outward = motion.HasValue ? motion.Value.X : (long)x - (bounds.Right - 1);
        }
        else if (y <= bounds.Top)
        {
            edge = Side.Top;
            outward = motion.HasValue ? -(long)motion.Value.Y : (long)bounds.Top - y;
        }
        else if (y >= bounds.Bottom - 1)
        {
            edge = Side.Bottom;
            outward = motion.HasValue ? motion.Value.Y : (long)y - (bounds.Bottom - 1);
        }
        else return (Side.None, 0);
        return (edge, outward);
    }

    internal void Cancel(string reason = "Cancelled", long? now = null)
    {
        if (!Active) return;
        // The UI may already show a timeout before the next input arrives.
        long tick = now ?? (profile.Mode == EdgeMode.Original ? Environment.TickCount64 : EdgeLab.Now);
        Report(tick > deadline ? "Timed out" : reason, false, false);
    }

    private bool Report(string reason, bool active = true, bool allowed = false)
    {
        reading = reading with { Reason = reason, Active = active, Allowed = allowed, Progress = allowed ? 100 : reading.Progress };
        EdgeLab.Publish(reading, deadline, epoch);
        // Send the same gated percentage used by diagnostics. Movement
        // energy can brighten the artwork, never advance a crossing.
        if (!allowed && EdgeLook.Current.Enabled && EdgeFeedback.Sink is { } send && epoch == EdgeLab.Epoch)
        {
            long at = EdgeLab.Now;
            int remaining = active ? (int)Math.Clamp(deadline - at, 0, 1000) : 0;
            send(origin, new EdgeCue(active ? CueKind.Push : CueKind.Cancel, reading.Side,
                along, reading.Progress, energy, at, remaining));
        }
        if (!active)
        {
            string exit = allowed ? reading.Side : null;
            this = default;
            ExitSide = exit;
        }
        return allowed;
    }

    // Preserve the original 1.4.9 entry point, including the immediate off path.
    internal bool Allow(int setting, ID from, ID to, MyRectangle bounds, int x, int y, Point? motion, long now)
    {
        if (setting is 1 or 2) return Allow(Original, setting, from, to, bounds, x, y, motion, now);
        this = default;
        return true;
    }

    // An interior sample with no destination lets a double tap register its
    // retreat. A blocked edge must never be mistaken for a retreat.
    internal bool Allow(EdgeProfile options, int setting, ID from, ID to, MyRectangle bounds,
        int x, int y, Point? motion, long now, string path = "local")
    {
        int version = EdgeLab.Epoch;
        EdgeMode mode = options.Mode;
        int legacy = mode == EdgeMode.Original ? setting : 0;
        var (edge, outward) = Contact(bounds, x, y, motion);
        if (Active)
        {
            if (epoch != version || options != profile || legacy != level) Cancel("Settings changed", now);
            else if (from != origin || path != reading.Path) Cancel("Source changed", now);
            else if (now < start || now > deadline) Cancel("Timed out", now);
        }

        if (edge == Side.None)
        {
            if (Active && mode == EdgeMode.DoubleTap)
            {
                long away = side switch
                {
                    Side.Left => (long)x - bounds.Left,
                    Side.Right => (long)bounds.Right - 1 - x,
                    Side.Top => (long)y - bounds.Top,
                    _ => (long)bounds.Bottom - 1 - y,
                };
                if (away <= reading.Distance) return false;
                int retreat = (int)Math.Min(int.MaxValue, away);
                reading = reading with
                {
                    Distance = retreat,
                    Progress = (int)Math.Min(50, 50 * away / reading.Goal),
                    ElapsedMs = (int)(now - start),
                };
                return Report(retreat >= reading.Goal ? "Waiting for second tap" : "Move farther back");
            }
            Cancel("Backed away", now);
            return false;
        }

        if (to is ID.NONE or ID.ALL || to == from)
        {
            Cancel("Edge unavailable", now);
            return false;
        }
        if (Active && (side != edge || destination != to)) Cancel("Target changed", now);
        // None bypasses the threshold, including for an upgrade with an old
        // nonzero 1.4.9 preference. Retain the true edge for the arrival glow.
        if (mode == EdgeMode.None)
        {
            this = default;
            ExitSide = Name(edge);
            return true;
        }
        bool tap = mode == EdgeMode.DoubleTap;
        int previousAlong = along;
        along = EdgeCue.Fraction(edge is Side.Left or Side.Right, bounds, x, y);
        if (!Active)
        {
            // Initial impact contributes nothing, even on a very fast flick.
            profile = options;
            epoch = version;
            level = legacy;
            origin = from;
            destination = to;
            side = edge;
            int goal = mode == EdgeMode.Original ? (legacy == 1 ? 8 : legacy == 2 ? 24 : 0) : Math.Max(1, options.Pixels);
            int time = mode is EdgeMode.Distance or EdgeMode.Original ? 0 : Math.Max(1, options.DurationMs);
            int reset = mode == EdgeMode.Original ? 180 : tap ? 0 : Math.Max(1, options.ResetMs);
            start = now;
            deadline = now + (tap ? time : reset);
            reading = new EdgeReading(EdgeLab.NextId(), mode, Name(side), path, "", true, false, 0, goal, time, reset, 0, 0, 0);
            if (goal == 0) return Report("No resistance", false, true);
            return Report(tap ? "First tap" : "Contact");
        }

        if (tap)
        {
            // Contact again only counts after an actual retreat. Repeated
            // motion into the same edge cannot fake a second tap.
            if (reading.Distance < reading.Goal) return false;
            reading = reading with { ElapsedMs = (int)(now - start), Reports = 1 };
            return Report("Second tap", false, true);
        }
        if (outward < 0) Cancel("Backed away", now);
        if (outward <= 0)
        {
            // Slide the artwork along the edge without extending the deadline.
            if (Active && along != previousAlong) { energy = 0; return Report(reading.Reason); }
            return false;
        }

        long elapsed = now - start;
        int raw = (int)Math.Min(int.MaxValue, reading.Distance + outward);
        // Credit at most 24 ms of a quiet gap so waiting, then flicking
        // once cannot satisfy a gradual preset. Sum before rounding: a 1 kHz
        // mouse still gets the same credit as a 125 Hz mouse.
        int goalPx = reading.Goal;
        int duration = reading.DurationMs;
        long gap = now - (deadline - reading.ResetMs);
        int force = (int)Math.Min(100, 32L * outward / Math.Max(1L, gap));
        energy = Math.Max(force, Math.Max(0, energy - (int)Math.Clamp(gap * 2, 1, 100)));
        deadline = now + reading.ResetMs;
        // The Sky reference uses total time since contact, including gaps.
        activeMs = (int)Math.Min(duration, mode == EdgeMode.Sky ? elapsed : activeMs + Math.Clamp(gap, 0L, 24L));
        if (mode == EdgeMode.Twin || duration == 0) credit = Math.Min(goalPx, raw);
        else
        {
            // Discard any excess early travel. Only fresh outward motion can
            // earn the remaining progress, even when elapsed time is sufficient.
            long limit = (long)activeMs * goalPx / duration;
            credit = (int)Math.Min(limit, credit + outward);
        }
        int progress = (int)(100L * credit / goalPx);
        if (elapsed < duration) progress = Math.Min(progress, (int)(100 * elapsed / duration));
        reading = reading with
        {
            Distance = raw,
            Progress = progress,
            Reports = reading.Reports + 1,
            ElapsedMs = (int)Math.Min(elapsed, int.MaxValue),
        };
        if (credit >= goalPx && elapsed >= duration) return Report("Threshold met", false, true);
        return Report(credit >= goalPx ? "Keep pushing" : "Pushing");
    }
}
