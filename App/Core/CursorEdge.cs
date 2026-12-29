// Licensed under the MIT license.
using System;
using System.Drawing;

namespace MouseWithoutBorders.Core;

internal static class CursorEdge
{
    // MachineStuff switches on the outermost pixel (SKIP_PIXELS = 1).
    // Allow one pixel of rounding on either side of that pixel when
    // checking a position read back from Windows.
    internal static bool Near(Rectangle monitor, Point exit)
    {
        if (!Valid(monitor)) return false;
        long horizontal = Math.Min((long)exit.X - monitor.Left, (long)monitor.Right - 1 - exit.X);
        long vertical = Math.Min((long)exit.Y - monitor.Top, (long)monitor.Bottom - 1 - exit.Y);
        return Math.Min(horizontal, vertical) is >= -1 and <= 1;
    }

    internal static Point Inset(Rectangle monitor, Point exit, int pixels)
    {
        if (!Valid(monitor)) return exit;
        int right = monitor.Right - 1;
        int bottom = monitor.Bottom - 1;
        int x = Math.Clamp(exit.X, monitor.Left, right);
        int y = Math.Clamp(exit.Y, monitor.Top, bottom);
        int leftDistance = x - monitor.Left, rightDistance = right - x;
        int topDistance = y - monitor.Top, bottomDistance = bottom - y;

        // Match MachineStuff's horizontal priority at corners. Keep the
        // other coordinate fixed and never move past the monitor's center.
        if (Math.Min(leftDistance, rightDistance) <= Math.Min(topDistance, bottomDistance))
        {
            int inset = Math.Clamp(pixels, 0, (monitor.Width - 1) / 2);
            return new Point(leftDistance <= rightDistance ? monitor.Left + inset : right - inset, y);
        }
        else
        {
            int inset = Math.Clamp(pixels, 0, (monitor.Height - 1) / 2);
            return new Point(x, topDistance <= bottomDistance ? monitor.Top + inset : bottom - inset);
        }
    }

    // Rectangle.Right and Bottom are exclusive and can overflow for malformed bounds.
    private static bool Valid(Rectangle monitor) =>
        monitor.Width > 0 && monitor.Height > 0 &&
        monitor.Right > monitor.Left && monitor.Bottom > monitor.Top;
}
