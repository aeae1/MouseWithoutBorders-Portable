// Licensed under the MIT license.
using System;
using System.Threading;

namespace MouseWithoutBorders.Core;

internal sealed class ReturnShortcut
{
    private bool swallowed;
    internal bool Consume(bool up, bool ctrlAlt, bool enabled, bool remote, Action returnLocal)
    {
        if (swallowed)
        {
            if (up) swallowed = false;
            return true;
        }
        if (up || !enabled || !ctrlAlt || !remote) return false;
        swallowed = true;
        returnLocal();
        return true;
    }
}

internal static class EmergencyReturn
{
    private static long allowSwitchAfter;
    internal static bool CanSwitch => Environment.TickCount64 >= Interlocked.Read(ref allowSwitchAfter);
    internal static bool Remote => IsRemote(Common.DesMachineID, MachineStuff.NewDesMachineID, Common.MachineID);
    internal static bool IsRemote(ID current, ID pending, ID local) =>
        (current != ID.NONE && current != local) || (pending != ID.NONE && pending != local);

    internal static void Now()
    {
        SelectionBridge.ModeChanged();
        ID previous = Common.DesMachineID, pending = MachineStuff.NewDesMachineID;
        ID local = Common.MachineID;
        // Change the hook's destination first. No DNS, UI invoke, socket or
        // machine-pool lookup is needed to regain local input.
        Interlocked.Exchange(ref allowSwitchAfter, Environment.TickCount64 + 1200);
        MachineStuff.NewDesMachineID = MachineStuff.desMachineID = local;
        MachineStuff.DesMachineName = Common.MachineName;
        var screen = MachineStuff.PrimaryScreenBounds;
        MachineStuff.SwitchLocation.X = Event.XY_BY_PIXEL + (screen.Left + screen.Right) / 2;
        MachineStuff.SwitchLocation.Y = Event.XY_BY_PIXEL + (screen.Top + screen.Bottom) / 2;
        MachineStuff.SwitchLocation.ResetCount();
        Common.EvSwitch.Set();
        try
        {
            var links = Common.Sk?.Hub.Active;
            var cancel = DragDrop.CancelForReturn();
            if (links != null)
                foreach (var link in links)
                {
                    if (previous == ID.ALL || pending == ID.ALL || link.Peer == previous || link.Peer == pending)
                        link.CancelInput(cancel);
                    else if (cancel != null) link.Post(cancel);
                }
            Common.DoSomethingInUIThread(Common.UpdateMultipleModeIconAndMenu);
        }
        catch (Exception error) { Logger.Log(error); }
    }
}
