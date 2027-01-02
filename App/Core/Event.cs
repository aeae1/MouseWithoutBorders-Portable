// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

using MouseWithoutBorders.Class;

// <summary>
//     Keyboard/Mouse hook callback implementation.
// </summary>
// <history>
//     2008 created by Truong Do (ductdo).
//     2009-... modified by Truong Do (TruongDo).
//     2023- Included in PowerToys.
// </history>
namespace MouseWithoutBorders.Core;

internal static class Event
{
    private static readonly DATA KeybdPackage = new();
    private static readonly DATA MousePackage = new();
#pragma warning disable SA1307 // Accessible fields should begin with upper-case names
    internal static ulong inputEventCount;
    internal static ulong invalidPackageCount;
#pragma warning restore SA1307
    internal static int MOVE_MOUSE_RELATIVE = 100000;
    internal static int XY_BY_PIXEL = 300000;

    static Event()
    {
    }

    internal static ulong InvalidPackageCount
    {
        get => Event.invalidPackageCount;
        set => Event.invalidPackageCount = value;
    }

    internal static ulong InputEventCount
    {
        get => Event.inputEventCount;
        set => Event.inputEventCount = value;
    }

    internal static ulong RealInputEventCount
    {
        get;
        set;
    }

    private static Point actualLastPos;
    [ThreadStatic] private static EdgePush edgePush;
    internal static void CancelEdgePush(string reason = "Drag cancelled") => edgePush.Cancel(reason);
#pragma warning disable SA1307 // Accessible fields should begin with upper-case names
    internal static int myLastX;
    internal static int myLastY;
#pragma warning restore SA1307

    [SuppressMessage("Microsoft.Maintainability", "CA1502:AvoidExcessiveComplexity", Justification = "Dotnet port with style preservation")]
    internal static void MouseEvent(MOUSEDATA e, int dx, int dy, bool firstRemoteEvent)
    {
        try
        {
            Common.PaintCount = 0;

            // Check if easy mouse setting is enabled.
            bool isEasyMouseEnabled = IsSwitchingByMouseEnabled();
            var profile = EdgeLab.Current;
            int resistance = profile.Mode == EdgeMode.Original ? Setting.Values.EdgeResistance : 0;
            bool immediate = profile.Mode == EdgeMode.None;

            if (isEasyMouseEnabled && Common.Sk != null && (Common.DesMachineID == Common.MachineID || !Setting.Values.MoveMouseRelatively) && e.dwFlags == WM.WM_MOUSEMOVE)
            {
                var origin = MachineStuff.desMachineID;
                bool local = origin == Common.MachineID;
                var bounds = local ? MachineStuff.DesktopBounds : MachineStuff.PrimaryScreenBounds;
                Point contact = immediate ? new Point(e.X, e.Y) : EdgePush.OnScreen(bounds, e.X, e.Y);
                Point p = MachineStuff.MoveToMyNeighbourIfNeeded(contact.X, contact.Y, origin);
                ID target = MachineStuff.newDesMachineIdEx;

                // Check if easy mouse switches are disabled when an application is running in fullscreen mode,
                // if they are, check that there is no application running in fullscreen mode before switching.
                bool allowed = !p.IsEmpty && Common.IsEasyMouseSwitchAllowed();
                if (allowed || edgePush.Active)
                {
                    bool open = edgePush.Allow(profile, resistance, origin, allowed ? target : ID.NONE,
                        bounds, e.X, e.Y, local ? null : EdgePush.DecodeMotion(dx, dy),
                        profile.Mode == EdgeMode.Original ? Common.GetTick() : EdgeLab.Now, local ? "local" : "remote");
                    allowed &= immediate || open;
                }
                if (local && !allowed) EdgeMotion.Track(contact);
                if (allowed)
                {
                    Logger.LogDebug(string.Format(
                        CultureInfo.CurrentCulture,
                        "***** Host Machine: newDesMachineIdEx set = [{0}]. Mouse is now at ({1},{2})",
                        target,
                        contact.X,
                        contact.Y));

                    myLastX = contact.X;
                    myLastY = contact.Y;

                    PrepareToSwitchToMachine(target, p, edgePush.ExitSide);
                }
            }
            else
            {
                edgePush.Cancel(e.dwFlags == WM.WM_MOUSEMOVE ? "Switching disabled" : "Button or wheel");
                // Keep the actual location available for a stationary key press.
                if (!isEasyMouseEnabled && e.dwFlags == WM.WM_MOUSEMOVE && Common.DesMachineID == Common.MachineID)
                    EdgeMotion.Track(EdgePush.OnScreen(MachineStuff.DesktopBounds, e.X, e.Y));
            }

            var destination = MachineStuff.desMachineID;
            var request = MachineStuff.SwitchLocation.Current;
            if (destination != Common.MachineID && request.Destination == destination && !request.Position.HasValue)
            {
                MousePackage.Des = destination;
                MousePackage.Type = PackageType.Mouse;
                MousePackage.Md.dwFlags = e.dwFlags;
                MousePackage.Md.WheelDelta = e.WheelDelta;

                // Relative move
                if (Setting.Values.MoveMouseRelatively && Math.Abs(dx) >= MOVE_MOUSE_RELATIVE && Math.Abs(dy) >= MOVE_MOUSE_RELATIVE)
                {
                    MousePackage.Md.X = dx;
                    MousePackage.Md.Y = dy;
                }
                else
                {
                    MousePackage.Md.X = (e.X - MachineStuff.primaryScreenBounds.Left) * 65535 / Common.screenWidth;
                    MousePackage.Md.Y = (e.Y - MachineStuff.primaryScreenBounds.Top) * 65535 / Common.screenHeight;
                    if (!immediate)
                    {
                        // Resistance can hold the virtual pointer at an edge.
                        // Keep that position inside the absolute packet range.
                        MousePackage.Md.X = Math.Clamp(MousePackage.Md.X, 0, 65535);
                        MousePackage.Md.Y = Math.Clamp(MousePackage.Md.Y, 0, 65535);
                    }
                }

                if (firstRemoteEvent && InitialPosition(MousePackage) is { } position)
                    Common.SkSend(position, null, false);
                Common.SkSend(MousePackage, null, false);

                NativeMethods.GetCursorPos(ref actualLastPos);

                if (actualLastPos != Common.LastPos)
                {
                    Logger.LogDebug($"Mouse cursor has moved unexpectedly: Expected: {Common.LastPos}, actual: {actualLastPos}.");
                    Common.LastPos = actualLastPos;
                }
            }

#if SHOW_ON_WINLOGON_EX
            if (RunOnLogonDesktop && e.dwFlags == WM_RBUTTONUP &&
                desMachineID == machineID &&
                e.x > 2 && e.x < 100 && e.y > 2 && e.y < 20)
            {
                DoSomethingInUIThread(delegate()
                {
                    MainForm.HideMenuWhenRunOnLogonDesktop();
                    MainForm.MainMenu.Hide();
                    MainForm.MainMenu.Show(e.x - 5, e.y - 3);
                });
            }
#endif
        }
        catch (Exception ex)
        {
            Logger.Log(ex);
        }
    }

    // Windows applies a button or wheel event at the current cursor, ignoring
    // its coordinates. If it beats the first move, put the switch position
    // ahead of it in the same peer queue and let TCP checkpoint it normally.
    internal static DATA InitialPosition(DATA first)
    {
        if (InputQueue.Move(first) || !InputQueue.Absolute(first.Md)) return null;
        var move = first.Snapshot();
        move.Md.dwFlags = WM.WM_MOUSEMOVE;
        move.Md.WheelDelta = 0;
        return move;
    }

    internal static bool IsSwitchingByMouseEnabled()
    {
        int keys = InputHook.EdgeModifiers;
        return EmergencyReturn.CanSwitch && EdgeAccess.Allows(Setting.Values.EasyMouse, keys)
            && SetupController.Current?.PermitsEdge(keys) != false;
    }

    internal static void PrepareToSwitchToMachine(ID newDesMachineID, Point desMachineXY, string exitSide = null)
    {
        Logger.LogDebug($"PrepareToSwitchToMachine: newDesMachineID = {newDesMachineID}, desMachineXY = {desMachineXY}");

        if (!EmergencyReturn.CanSwitch || ((Common.GetTick() - MachineStuff.lastJump < 100) && (Common.GetTick() - MachineStuff.lastJump > 0)) || MachineStuff.desMachineID == ID.ALL)
        {
            Logger.LogDebug("PrepareToSwitchToMachine: lastJump");
            return;
        }

        MachineStuff.lastJump = Common.GetTick();

        string newDesMachineName = MachineStuff.NameFromID(newDesMachineID);

        if (!CanSelect(newDesMachineID, Common.MachineID, EmergencyReturn.CanSwitch, Common.IsConnectedTo))
        {
            // Connection lost, cancel switching
            Logger.LogDebug("No active connection found for " + newDesMachineName);

            // ShowToolTip("No active connection found for [" + newDesMachineName + "]!", 500);
        }
        else
        {
            ID previous = Common.DesMachineID;
            if (newDesMachineID != Common.MachineID) DragDrop.CancelPendingReturn();
            MachineStuff.SwitchLocation.Publish(newDesMachineID, desMachineXY);

            // Announce a drag visit before a forwarded offer or a remote
            // Explorer probe. The probe still precedes HideMouse on the old PC.
            DATA visit = null;
            if (newDesMachineID != Common.MachineID && previous != newDesMachineID &&
                (DragDrop.MouseDown || DragDrop.IsDragging || DragDrop.IsDropping))
            {
                visit = DragDrop.CreateVisit(previous, newDesMachineID);
                Common.SkSend(visit, null, false);
            }

            if (newDesMachineID != DragDrop.DragMachine)
            {
                if (!DragDrop.IsDragging && !DragDrop.IsDropping)
                {
                    if (DragDrop.MouseDown && !Common.RunOnLogonDesktop && !Common.RunOnScrSaverDesktop)
                    {
                        DragDrop.DragDropStep02(visit);
                    }
                }
                else if (DragDrop.DragMachine != (ID)1)
                {
                    DragDrop.ChangeDropMachine();
                }
            }
            else
            {
                DragDrop.DragDropStep11();
            }

            if (EmergencyReturn.CanSwitch && MachineStuff.NewDesMachineID == newDesMachineID)
            {
                EdgeMotion.Clear();
                CompleteSwitch(previous, newDesMachineID, handoff: true, notified: visit != null);
                _ = Common.EvSwitch.Set();
                EdgeFeedback.Cross(previous, newDesMachineID, desMachineXY, exitSide);
            }
        }
    }

    internal static bool CanSelect(ID target, ID local, bool canSwitch, Func<ID, bool> connected) =>
        target != ID.NONE && target != ID.ALL && (target == local || (canSwitch && connected(target)));

    // Both edge switches and direct keyboard switches take the same path.
    internal static void CompleteSwitch(ID previous, ID target, bool handoff, bool notified = false)
    {
        if (previous != target && previous != Common.MachineID && previous != ID.NONE && previous != ID.ALL)
        {
            Common.SendPackage(previous, PackageType.HideMouse);
        }

        Common.DesMachineID = target;
        if (!handoff || previous == target) return;
        Clipboard.HasSwitchedMachineSinceLastCopy = true;
        if (!notified) HandoffClipboard(target, Common.MachineID, ReceiveClipboard, static peer => Common.SendPackage(peer, PackageType.MachineSwitched));
        _ = Interlocked.Increment(ref Common.switchCount);
    }

    internal static void HandoffClipboard(ID target, ID local, Action receive, Action<ID> notify)
    {
        if (target == ID.NONE || target == ID.ALL) return;
        if (target == local) receive();
        else notify(target);
    }

    private static void ReceiveClipboard()
    {
        if (Clipboard.clipboardCopiedTime > 0 &&
            Common.GetTick() - Clipboard.clipboardCopiedTime < Clipboard.BIG_CLIPBOARD_DATA_TIMEOUT)
        {
            Clipboard.clipboardCopiedTime = 0;
            Clipboard.GetRemoteClipboard(ClipboardPostAction.Other);
        }
    }

    internal static void SaveSwitchCount()
    {
        if (Common.SwitchCount > 0)
        {
            _ = Task.Run(() =>
            {
                Setting.Values.SwitchCount += Common.SwitchCount;
                _ = Interlocked.Exchange(ref Common.switchCount, 0);
            });
        }
    }

    internal static void KeybdEvent(KEYBDDATA e)
    {
        try
        {
            Common.PaintCount = 0;
            if (MachineStuff.desMachineID != MachineStuff.newDesMachineID)
            {
                Logger.LogDebug("KeybdEvent: Switching to new machine...");
                Common.DesMachineID = MachineStuff.newDesMachineID;
            }

            if (MachineStuff.desMachineID != Common.MachineID)
            {
                KeybdPackage.Des = MachineStuff.desMachineID;
                KeybdPackage.Type = PackageType.Keyboard;
                KeybdPackage.Kd = e;
                KeybdPackage.DateTime = Common.GetTick();
                Common.SkSend(KeybdPackage, null, false);
            }
        }
        catch (Exception ex)
        {
            Logger.Log(ex);
        }
    }
}
