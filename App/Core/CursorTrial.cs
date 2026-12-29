// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Threading;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

// Test-build only. Selection is local to this process and is sampled
// once per departure. There is no change to settings or peer messages.
internal static class CursorTrial
{
    internal const int PrepareMessage = 0x40B;
    internal const int CoverMessage = 0x40C;
    internal const int MaxAgeMs = 32;
    private sealed record Destination(IntPtr Window, uint Pid);
    private static volatile Destination destination;
    private static volatile CursorMode mode;
    private static volatile CursorPass controller;
    private static volatile CursorPass last;
    private static volatile ID lastPeer;
    private static int covered;

    internal static CursorMode Mode
    {
        get => mode;
        set
        {
            mode = value;
#if PORTABLE_SINGLE_FILE
            // Populate the cache away from the input thread. Normal helper
            // health checks refresh it after a restart.
            if (value != CursorMode.Standard) ThreadPool.QueueUserWorkItem(state =>
            {
                try { _ = PortableClipboardProcess.Window; }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            });
#endif
        }
    }

    internal static string Stats
    {
        get
        {
            var pass = last;
            if (pass == null) return "No crossings yet";
            int n = pass.Attempts;
            string fallback = pass.Mode >= CursorMode.Edge4 && !pass.Anchor.HasValue ? " (standard)" : "";
            return $"Last exit {(char)('A' + (int)pass.Mode)}{fallback} · {n} move request{(n == 1 ? "" : "s")}";
        }
    }

    internal static CursorPass Controller => controller;

    private static bool Allowed => Setting.Values.HideMouse && Setting.Values.StealFocusWhenSwitchingMachine &&
        !Common.RunOnLogonDesktop && !Common.RunOnScrSaverDesktop &&
        !DragDrop.IsDragging && !DragDrop.IsDropping && !DragDrop.MouseDown &&
        (NativeMethods.GetAsyncKeyState(new IntPtr(1)) & 0x8000) == 0 &&
        (NativeMethods.GetAsyncKeyState(new IntPtr(2)) & 0x8000) == 0 &&
        (NativeMethods.GetAsyncKeyState(new IntPtr(4)) & 0x8000) == 0;

    // Only called after the switch has been accepted. The physical exit
    // comes from the hook, never from a peer's normalized arrival point.
    internal static bool BeginSwitch(ID previous, ID target, Point? exit)
    {
        ID local = Common.MachineID;
        if (target == local || target is ID.NONE or ID.ALL)
        {
            Uncover();
            return false;
        }
        var pass = new CursorPass(Mode, target);
        if (pass.Mode >= CursorMode.Edge4 && Allowed)
        {
            if (previous == local && exit.HasValue)
                pass.Park(exit);
            else if (previous != local && controller is { Anchor: Point origin } prior && prior.Target == previous)
            {
                // A drives B, then C. A's mouse never left its hiding place.
                Point actual = CursorPass.ReadPosition() ?? origin;
                pass.Place(actual, actual, NativeMethods.SetCursorPos, CursorPass.ReadPosition);
            }
            if (pass.Anchor is Point anchor) Common.LastPos = anchor;
        }
        controller = last = pass;
        return previous == local && exit.HasValue && pass.Anchor.HasValue;
    }

    internal static bool AcceptHide(ID source, ID owner, ID current, ID pending, ID local) =>
        source != ID.NONE && source != ID.ALL && source == owner && current == local && pending == local;

    internal static void HideReceiver(ID source)
    {
        var pass = new CursorPass(Mode, ID.NONE);
        if (pass.Mode >= CursorMode.Edge4)
        {
            // Ignore a previous peer's late hide after a local takeover,
            // a switch to a different source or a switch to broadcast.
            if (!AcceptHide(source, lastPeer, MachineStuff.desMachineID, MachineStuff.NewDesMachineID, Common.MachineID)) return;
            lastPeer = ID.NONE;
            if (Allowed) pass.Park(null);
        }
        last = pass;
        Prepare();
        Common.HideMouseCursor(true, pass);
        Helper.MainFormDotEx(pass);
    }

    internal static void InputFrom(ID peer)
    {
        if (lastPeer != peer) lastPeer = peer;
        if (Volatile.Read(ref covered) != 0) Uncover();
    }

    internal static bool StillAt(Point anchor) => CursorPass.ReadPosition() == anchor;

    internal static void MarkCovered() => Volatile.Write(ref covered, 1);

    internal static void Uncover()
    {
        // Retire an edge cover ahead of the first returning click, wheel
        // or relative movement. Keep the regular UI cleanup as a fallback.
        if (Interlocked.Exchange(ref covered, 0) == 0) return;
        _ = Post(0x408, IntPtr.Zero, IntPtr.Zero);
        Helper.PostMainFormDot();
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
        if (Mode != CursorMode.Early) return;
        if (destination == null || Common.RunOnLogonDesktop || Common.RunOnScrSaverDesktop ||
            !Setting.Values.HideMouse || !Setting.Values.StealFocusWhenSwitchingMachine ||
            DragDrop.IsDragging || DragDrop.IsDropping || DragDrop.MouseDown) return;

        var point = Common.CursorParkingPoint(MachineStuff.PrimaryScreenBounds, true);
        _ = TryPost(point.X);
    }

    internal static bool TryPost(int x) => Post(PrepareMessage, new IntPtr(x), new IntPtr(Environment.TickCount64));

    private static bool Post(int message, IntPtr wParam, IntPtr lParam)
    {
        var target = destination;
        // Never wait for the helper in an input hook.
        if (target == null || NativeMethods.GetWindowThreadProcessId(target.Window, out uint pid) == 0 ||
            pid != target.Pid) return false;
        return NativeMethods.PostMessage(target.Window, message, wParam, lParam);
    }
}
