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

    internal static bool Near(MyRectangle b, Point p, int range)
    {
        // Contact and overshoot are solely the resistance engine's job.
        if (range <= 0 || p.X <= b.Left || p.X >= b.Right - 1 || p.Y <= b.Top || p.Y >= b.Bottom - 1)
            return false;
        return p.X - b.Left <= range || b.Right - 1 - p.X <= range ||
            p.Y - b.Top <= range || b.Bottom - 1 - p.Y <= range;
    }

    internal static void Track(Point position, bool fromPeer)
    {
        var observe = Observe;
        if (observe == null) return;
        var look = EdgeLook.Current;
        if (look.Enabled && Near(MachineStuff.DesktopBounds, position, look.Approach))
        {
            tracking = true;
            observe(new EdgeMotion(position, fromPeer, EdgeLab.Now));
        }
        else if (tracking)
        {
            tracking = false;
            observe(default);
        }
    }

    // Skip posting interior motion except once on leaving the preview band.
    private static volatile bool tracking;

    // Read the live, authenticated routes without calling the switching routine.
    // That routine writes the next destination and changes cursor coordinates.
    internal EdgeCue? Resolve(EdgeLook look, long now)
    {
        var links = Common.Sk?.Hub?.Active;
        if (At == 0 || !look.Enabled || look.Approach == 0 || now - At > 120 || links == null || links.Length == 0 ||
            Common.DesMachineID != Common.MachineID || !EmergencyReturn.CanSwitch ||
            Common.GetTick() - MachineStuff.lastJump < 100 || (!FromPeer && !Event.IsSwitchingByMouseEnabled()))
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
        // This sample can only become a local preview. Idle hints fade out.
        return new EdgeCue(CueKind.Push, side, along, 0, 0, At, 150) { ApproachPx = distance };
    }
}
