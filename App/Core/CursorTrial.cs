// Licensed under the MIT license.
using System;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

// Test-build only. There is no preference, pairing message or cursor move
// here. A lost hint simply leaves the standard handoff in charge.
internal static class CursorTrial
{
    internal const int PrepareMessage = 0x40B;
    internal const int MaxAgeMs = 32;
    private sealed record Destination(IntPtr Window, uint Pid);
    private static volatile Destination destination;
    private static volatile bool early;

    internal static bool Early
    {
        get => early;
        set
        {
            early = value;
#if PORTABLE_SINGLE_FILE
            // Populate the cache away from the input thread. Normal helper
            // health checks refresh it after a restart.
            if (value) System.Threading.ThreadPool.QueueUserWorkItem(state =>
            {
                try { _ = PortableClipboardProcess.Window; }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            });
#endif
        }
    }

    internal static void Remember(IntPtr window, uint pid)
    {
        var current = destination;
        if (current == null || current.Window != window || current.Pid != pid)
            destination = window == IntPtr.Zero ? null : new Destination(window, pid);
    }

    internal static bool Fresh(long sent, long released, long now) =>
        sent > released && sent <= now && now - sent <= MaxAgeMs;

    internal static void Prepare()
    {
        if (!early) return;
        if (destination == null || Common.RunOnLogonDesktop || Common.RunOnScrSaverDesktop ||
            !Setting.Values.HideMouse || !Setting.Values.StealFocusWhenSwitchingMachine ||
            DragDrop.IsDragging || DragDrop.IsDropping || DragDrop.MouseDown) return;

        var point = Common.CursorParkingPoint(MachineStuff.PrimaryScreenBounds, true);
        _ = TryPost(point.X);
    }

    internal static bool TryPost(int x)
    {
        var target = destination;
        // Do not use HelperWindow or SendMessageToHelper in an input hook.
        // Those paths can lock the child process while it exits. Never wait
        // for delivery or use a reply to decide whether to switch.
        if (target == null || NativeMethods.GetWindowThreadProcessId(target.Window, out uint pid) == 0 ||
            pid != target.Pid) return false;
        return NativeMethods.PostMessage(target.Window, PrepareMessage, new IntPtr(x), new IntPtr(Environment.TickCount64));
    }
}
