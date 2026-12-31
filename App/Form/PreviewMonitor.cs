// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders;

internal static class PreviewMonitor
{
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point point, uint flags);

    // Our process uses PerMonitorV2. Ask for effective DPI at the actual
    // pointer position, even before the new form has a window on that screen.
    internal static int Dpi(Point point, int fallback)
    {
        try
        {
            IntPtr monitor = MonitorFromPoint(point, 2);
            if (monitor != IntPtr.Zero && NativeMethods.GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0
                && dpi is >= 96 and <= 768) return (int)dpi;
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        return Math.Clamp(fallback, 96, 768);
    }
}
