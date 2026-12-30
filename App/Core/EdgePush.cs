// Licensed under the MIT license.
using System;
using System.Drawing;

namespace MouseWithoutBorders.Core;

// One gesture per input source. This is only consulted at a permitted edge,
// after the existing corner, layout and switch cooldown checks have passed.
internal struct EdgePush
{
    private enum Side { None, Left, Right, Top, Bottom }
    private Side side;
    private ID origin, destination;
    private int level, distance;
    private long lastPush;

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

    internal bool Allow(int setting, ID from, ID to, MyRectangle bounds, int x, int y, Point? motion, long now)
    {
        if (setting is not (1 or 2))
        {
            this = default;
            return true;
        }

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
        else
        {
            this = default;
            return false;
        }

        // The first sample only makes contact, even on a fast approach.
        // Resting or moving parallel never advances or extends a push.
        if (side != edge || origin != from || destination != to || level != setting ||
            now < lastPush || now - lastPush > 180)
        {
            side = edge;
            origin = from;
            destination = to;
            level = setting;
            distance = 0;
            lastPush = now;
            return false;
        }
        if (outward < 0) this = default;
        if (outward <= 0) return false;
        lastPush = now;
        if (distance + outward < (setting == 1 ? 8 : 24))
        {
            distance += (int)outward;
            return false;
        }

        this = default;
        return true;
    }
}
