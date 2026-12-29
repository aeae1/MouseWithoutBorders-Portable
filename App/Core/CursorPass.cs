// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using MouseWithoutBorders.Class;
using NativeMethods = MouseWithoutBorders.Class.NativeMethods;

namespace MouseWithoutBorders.Core;

internal enum CursorMode { Standard, Early, Edge4, Edge16, Freeze, Hybrid }

// One local exit. The hook owns the physical move for C-F. Neither the
// helper thread nor a later mouse event may issue a second move for it.
internal sealed class CursorPass(CursorMode mode, ID target)
{
    internal readonly CursorMode Mode = mode;
    internal readonly ID Target = target;
    internal Point? Anchor { get; private set; }
    private int attempts;
    internal int Attempts => Volatile.Read(ref attempts);
    internal void CountMove() => Interlocked.Increment(ref attempts);
    internal bool Passive => Target == ID.NONE;

    internal static Point? Plan(CursorMode mode, bool passive, Rectangle monitor, Point current, Point? exit)
    {
        if (mode is CursorMode.Standard or CursorMode.Early) return null;
        // Keyboard switches have no physical exit. Keep their normal behavior.
        if (!passive && !exit.HasValue) return null;
        if (mode == CursorMode.Freeze || (mode == CursorMode.Hybrid && passive)) return current;
        Point edge = passive ? current : exit.Value;
        if (!passive && monitor.Contains(edge) && !CursorEdge.Near(monitor, edge)) return current;
        Point inset = CursorEdge.Inset(monitor, edge, mode == CursorMode.Edge16 ? 16 : 4);
        // The final crossing event can be consumed on the controller. A
        // receiver may be just short of an edge, or nowhere near one after
        // a shortcut. Never pull a stationary pointer across the screen.
        if (passive && (Math.Abs((long)inset.X - current.X) > 64 || Math.Abs((long)inset.Y - current.Y) > 64))
            return current;
        return inset;
    }

    internal static Point? ReadPosition()
    {
        Point point = default;
        return NativeMethods.GetCursorPos(ref point) ? point : null;
    }

    internal void Park(Point? exit)
    {
        if (ReadPosition() is not Point current) return;
        var bounds = Screen.FromPoint(exit ?? current).Bounds;
        Place(current, Plan(Mode, Passive, bounds, current, exit),
            NativeMethods.SetCursorPos, ReadPosition);
    }

    internal void Place(Point current, Point? plan, Func<int, int, bool> move, Func<Point?> read)
    {
        if (Anchor.HasValue || plan is not Point requested) return;
        Anchor = current;
        if (requested == current) return;
        CountMove();
        bool moved = move(requested.X, requested.Y);
        // Windows may constrain the cursor. Both the input origin and
        // the transparent window must use the actual position.
        Anchor = read() ?? (moved ? requested : current);
    }
}
