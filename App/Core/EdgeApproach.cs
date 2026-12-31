// Licensed under the MIT license.
using System;
using System.Drawing;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

// A local observation of the pointer on the screen being used. Remote movement
// is already applied on that PC, so this needs no new traffic or input queries.
internal readonly record struct EdgeMotion(Point Position, bool FromPeer, long At)
{
    internal static volatile Action<EdgeMotion> Observe;
    internal ID Controller { get; init; }
    internal bool Rechecking { get; init; }
    internal static volatile Action<ID> Refresh;

    internal static void Recheck(ID controller)
    {
        if (tracking) Refresh?.Invoke(controller);
    }

    internal static bool Near(MyRectangle b, Point p, int range)
    {
        // Include contact even with the early glow disabled. The resting
        // image at contact represents zero pressure, regardless of dwell.
        if (range < 0 || p.X < b.Left || p.X >= b.Right || p.Y < b.Top || p.Y >= b.Bottom)
            return false;
        return p.X - b.Left <= range || b.Right - 1 - p.X <= range ||
            p.Y - b.Top <= range || b.Bottom - 1 - p.Y <= range;
    }

    internal static void Track(Point position, ID controller = ID.NONE)
    {
        var observe = Observe;
        if (observe == null) return;
        var look = EdgeLook.Current;
        if (look.Enabled && Near(MachineStuff.DesktopBounds, position, look.Approach))
        {
            tracking = true;
            observe(new EdgeMotion(position, controller != ID.NONE, EdgeLab.Now) { Controller = controller });
        }
        else Clear();
    }

    internal static void Clear()
    {
        if (!tracking) return;
        tracking = false;
        Observe?.Invoke(default);
    }

    // Skip posting interior motion except once on leaving the preview band.
    private static volatile bool tracking;

    // Read the live, authenticated routes without calling the switching routine.
    // That routine writes the next destination and changes cursor coordinates.
    internal bool Eligible(LiteLink[] links)
    {
        if (!FromPeer) return Event.IsSwitchingByMouseEnabled();
        foreach (var link in links)
            if (link.Peer == Controller && link.Alive)
                return link.Received.EdgeKeys.Allows(Setting.Values.EasyMouse, Environment.TickCount64);
        return false;
    }

    internal EdgeCue? Resolve(EdgeLook look, long now)
    {
        var links = Common.Sk?.Hub?.Active;
        if (At == 0 || !look.Enabled || now - At > 120 || links == null || links.Length == 0 ||
            Common.DesMachineID != Common.MachineID || !EmergencyReturn.CanSwitch ||
            !Eligible(links))
            return null;

        var slots = MachineStuff.MachineMatrix;
        int here = -1, online = 0;
        for (int i = 0; i < slots.Length; ++i)
        {
            var name = slots[i];
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (name.Equals(Common.MachineName, StringComparison.OrdinalIgnoreCase)) here = i;
            else foreach (var link in links)
            {
                if (link.Alive && name.Equals(link.ConnectedName, StringComparison.OrdinalIgnoreCase))
                    online |= 1 << i;
            }
        }
        var settings = Setting.Values;
        var sides = Routes(here, online, settings.MatrixOneRow, settings.MatrixCircle);
        var bounds = MachineStuff.DesktopBounds;
        var hint = Project(bounds, sides, look.Approach);
        if (hint is not { } cue) return null;
        if (settings.BlockMouseAtCorners)
        {
            var anchor = cue.Anchor(Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom));
            lock (WinAPI.SensitivePoints)
                foreach (Point corner in WinAPI.SensitivePoints)
                    if (Blocked(anchor, corner)) return null;
        }
        if (!FromPeer && !Common.IsEasyMouseSwitchAllowed()) return null;
        return cue;
    }

    internal static bool Blocked(Point p, Point corner) =>
        Math.Abs(p.X - corner.X) < 100 && Math.Abs(p.Y - corner.Y) < 100;

    [Flags]
    internal enum Sides { None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8 }

    internal static Sides Routes(int here, int online, bool oneRow, bool wrap)
    {
        if ((uint)here >= 4) return Sides.None;
        online &= 15 & ~(1 << here);
        if (online == 0) return Sides.None;
        Sides result = Sides.None;
        if (oneRow)
        {
            // A single row skips empty and disconnected tiles.
            if (wrap || (online & ((1 << here) - 1)) != 0) result |= Sides.Left;
            if (wrap || (online >> (here + 1)) != 0) result |= Sides.Right;
        }
        else
        {
            // Two rows require the exact neighbor in the same row or column.
            if ((online & (1 << (here ^ 1))) != 0)
                result |= wrap ? Sides.Left | Sides.Right : (here & 1) == 0 ? Sides.Right : Sides.Left;
            if ((online & (1 << (here ^ 2))) != 0)
                result |= wrap ? Sides.Top | Sides.Bottom : here < 2 ? Sides.Bottom : Sides.Top;
        }
        return result;
    }

    internal EdgeCue? Project(MyRectangle b, Sides sides, int range)
    {
        if (sides == Sides.None || !Near(b, Position, range)) return null;
        string side = null;
        int distance = range + 1;
        void Consider(Sides flag, string name, int pixels)
        {
            if ((sides & flag) != 0 && pixels < distance) { side = name; distance = pixels; }
        }
        Consider(Sides.Left, "Left", Position.X - b.Left);
        Consider(Sides.Right, "Right", b.Right - 1 - Position.X);
        Consider(Sides.Top, "Top", Position.Y - b.Top);
        Consider(Sides.Bottom, "Bottom", b.Bottom - 1 - Position.Y);
        if (side == null) return null;
        int along = EdgeCue.Fraction(side is "Left" or "Right", b, Position.X, Position.Y);
        // The UI can renew this zero-pressure cue while the pointer stays here.
        return new EdgeCue(CueKind.Push, side, along, 0, 0, At, 150) { ApproachPx = distance };
    }
}

// A resting glow has a different lifetime from pressure. Only the UI thread
// checks the actual pointer while resting. No new input or timer on the hook.
internal sealed class EdgeHover
{
    private readonly Func<Point?> readCursor;
    private readonly Func<EdgeMotion, EdgeLook, long, EdgeCue?> resolve;
    private EdgeMotion last;
    private EdgeCue? resting;
    private long nextCheck;
    private EdgeLook previousLook;

    internal EdgeHover(Func<Point?> readCursor = null, Func<EdgeMotion, EdgeLook, long, EdgeCue?> resolve = null)
    {
        this.readCursor = readCursor ?? ReadCursor;
        this.resolve = resolve ?? ((sample, look, now) => sample.Resolve(look, now));
    }

    private static Point? ReadCursor()
    {
        Point point = default;
        return NativeMethods.GetCursorPos(ref point) ? point : null;
    }

    internal void Clear()
    {
        last = default;
        resting = null;
    }

    internal EdgeCue? Update(EdgeMotion? sample, EdgeLook look, long now)
    {
        if (!look.Enabled || sample is { At: 0 }) { Clear(); return null; }
        if (sample is { } moved)
        {
            // Never revive an old position after Windows has parked or
            // warped the pointer without delivering a fresh mouse report.
            if (moved.Rechecking && (readCursor() is not { } actual ||
                Math.Abs((long)actual.X - moved.Position.X) > 3 ||
                Math.Abs((long)actual.Y - moved.Position.Y) > 3))
            {
                Clear();
                return null;
            }
            last = moved;
        }
        else
        {
            if (last.At == 0) return null;
            if (now < nextCheck && look == previousLook) return resting;
            // Release after a warp, display change, sleep, or unavailable
            // input desktop. A parked cursor must never start another glow.
            var cursor = readCursor();
            if (cursor is not { } current || now - last.At > 1000 ||
                Math.Abs((long)current.X - last.Position.X) > 3 ||
                Math.Abs((long)current.Y - last.Position.Y) > 3)
            {
                Clear();
                return null;
            }
            last = last with { Position = current, At = now };
        }
        previousLook = look;
        nextCheck = now + 80;
        resting = resolve(last, look, now);
        if (resting == null) Clear();
        return resting;
    }

    // An expired push should smoothly settle back to the original glow.
    // Never keep old credit on screen or change the edge engine's decision.
    internal static EdgeCue? Frame(EdgeCue? transient, EdgeCue? rest, EdgeLook look, long now)
    {
        if (transient is not { } active || active.Alpha(look, now) <= 0) return rest;
        if (active.Kind == CueKind.Exit || rest is not { } below || below.Side != active.Side ||
            below.ApproachPx > 4 || Math.Abs(active.Along - below.Along) > 700) return active;

        float remaining = active.Alpha(look, now);
        float impulse = Math.Clamp(1 - (now - active.At) / 105f, 0, 1);
        return below with
        {
            ApproachPx = 0,
            Percent = (int)Math.Round(active.Percent * remaining),
            Energy = (int)Math.Round(active.Energy * impulse * remaining),
            At = now,
        };
    }
}
