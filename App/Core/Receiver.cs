// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

using MouseWithoutBorders.Class;

[module: SuppressMessage("Microsoft.Reliability", "CA2002:DoNotLockOnObjectsWithWeakIdentity", Scope = "member", Target = "MouseWithoutBorders.Common.#PreProcess(MouseWithoutBorders.DATA)", Justification = "Dotnet port with style preservation")]

// <summary>
//     Back-end thread for the socket.
// </summary>
// <history>
//     2008 created by Truong Do (ductdo).
//     2009-... modified by Truong Do (TruongDo).
//     2023- Included in PowerToys.
// </history>
namespace MouseWithoutBorders.Core;

internal static class Receiver
{
#pragma warning disable SA1307 // Accessible fields should begin with upper-case letter
    internal static long processedPackageCount;
    internal static long skippedPackageCount;
#pragma warning restore SA1307

    private static long JustGotAKey { get; set; }

    private static bool PreProcess(DATA package)
    {
        if (package.Type == PackageType.Invalid)
        {
            if ((Event.InvalidPackageCount % 100) == 0)
            {
                Common.ShowToolTip("Invalid packages received!", 1000, ToolTipIcon.Warning, false);
            }

            Event.InvalidPackageCount++;
            Logger.Log("Invalid packages received!");
            return false;
        }
        else if (package.Type == 0)
        {
            Logger.Log("Got an unknown package!");
            return false;
        }
        return true;
    }

    private static System.Drawing.Point lastXY;

    internal static void ProcessPackage(DATA package, TcpSk tcp, TcpDragReader reader = null)
    {
        if (!PreProcess(package))
        {
            return;
        }

        if (tcp?.Link is not { Alive: true } link) return;
        if (package.Type == PackageType.Hi) { link.Control(package); return; }
        if (LiteLink.Barrier(package.Type))
        {
            link.Receive(package, reader);
            return;
        }
        if (package.Type is not PackageType.ClipboardText and not PackageType.ClipboardImage and not PackageType.ClipboardDataEnd
            && !link.Received.Accept(package.Id, false))
        {
            System.Threading.Interlocked.Increment(ref skippedPackageCount);
            return;
        }
        Deliver(package, tcp);
    }

    internal static void Deliver(DATA package, TcpSk tcp)
    {
        System.Threading.Interlocked.Increment(ref processedPackageCount);
        switch (package.Type)
        {
            case PackageType.Keyboard:
                Package.PackageReceived.Keyboard++;
                if (package.Des == Common.MachineID || package.Des == ID.ALL)
                {
                    JustGotAKey = Common.GetTick();

                    // NOTE(@yuyoyuppe): disabled to drop elevation requirement
                    bool nonElevated = Common.RunWithNoAdminRight && false;
                    if (nonElevated && Setting.Values.OneWayControlMode)
                    {
                        if ((package.Kd.dwFlags & (int)WM.LLKHF.UP) == (int)WM.LLKHF.UP)
                        {
                            Helper.ShowOneWayModeMessage();
                        }

                        return;
                    }

                    InputSimulation.SendKey(package.Kd);
                }

                break;

            case PackageType.Mouse:
                Package.PackageReceived.Mouse++;

                if (package.Des == Common.MachineID || package.Des == ID.ALL)
                {
                    ID previous = MachineStuff.desMachineID;
                    if (previous != Common.MachineID)
                    {
                        MachineStuff.NewDesMachineID = Common.DesMachineID = Common.MachineID;
                        if (previous == ID.ALL)
                        {
                            // A peer taking control also ends local broadcast.
                            // Only enqueue releases here, never wait on the UI.
                            MachineStuff.ReleasePreviousInput(previous);
                            Common.UpdateMultipleModeIconAndMenu();
                        }
                    }

                    // NOTE(@yuyoyuppe): disabled to drop elevation requirement
                    bool nonElevated = Common.RunWithNoAdminRight && false;
                    if (nonElevated && Setting.Values.OneWayControlMode && package.Md.dwFlags != WM.WM_MOUSEMOVE)
                    {
                        if (!DragDrop.IsDropping)
                        {
                            if (package.Md.dwFlags is WM.WM_LBUTTONDOWN or WM.WM_RBUTTONDOWN)
                            {
                                Helper.ShowOneWayModeMessage();
                            }
                        }
                        else if (package.Md.dwFlags is WM.WM_LBUTTONUP or WM.WM_RBUTTONUP)
                        {
                            DragDrop.IsDropping = false;
                        }

                        return;
                    }

                    var source = tcp?.Link?.Received;
                    if (DragDrop.HandleCancelMouse(package.Md.dwFlags))
                    {
                        if (source != null) source.RelativePush.Cancel("Drag cancelled");
                        return;
                    }

                    bool relative = Math.Abs((long)package.Md.X) >= Event.MOVE_MOUSE_RELATIVE && Math.Abs((long)package.Md.Y) >= Event.MOVE_MOUSE_RELATIVE;
                    if (source != null && (!relative || package.Md.dwFlags != WM.WM_MOUSEMOVE))
                        source.RelativePush.Cancel(relative ? "Button or wheel" : "Input changed");
                    if (relative)
                    {
                        if (package.Md.dwFlags == WM.WM_MOUSEMOVE)
                        {
                            var motion = EdgePush.DecodeMotion(package.Md.X, package.Md.Y);
                            InputSimulation.MoveMouseRelative(motion.X, motion.Y);
                            _ = NativeMethods.GetCursorPos(ref lastXY);

                            Point p = MachineStuff.MoveToMyNeighbourIfNeeded(lastXY.X, lastXY.Y, Common.MachineID);
                            ID target = MachineStuff.newDesMachineIdEx;

                            // In relative mode only the receiver knows the real position.
                            // Keep its gesture under the existing per-peer input gate.
                            var profile = EdgeLab.Current;
                            int resistance = profile.Mode == EdgeMode.Original ? Setting.Values.EdgeResistance : 0;
                            bool immediate = profile.Mode == EdgeMode.None;
                            bool allowed = !p.IsEmpty && (source == null ||
                                source.EdgeKeys.Allows(Setting.Values.EasyMouse, Environment.TickCount64, relative: true));
                            if (source != null && (allowed || source.RelativePush.Active))
                            {
                                bool open = source.RelativePush.Allow(profile, resistance, Common.MachineID,
                                    allowed ? target : ID.NONE, MachineStuff.DesktopBounds, lastXY.X, lastXY.Y,
                                    motion, profile.Mode == EdgeMode.Original ? Common.GetTick() : EdgeLab.Now, "relative");
                                allowed &= immediate || open;
                            }
                            else allowed &= immediate;
                            if (allowed)
                            {
                                Clipboard.HasSwitchedMachineSinceLastCopy = true;

                                Logger.LogDebug(string.Format(
                                    CultureInfo.CurrentCulture,
                                    "***** Controlled Machine: newDesMachineIdEx set = [{0}]. Mouse is now at ({1},{2})",
                                    target,
                                    lastXY.X,
                                    lastXY.Y));

                                Common.SendNextMachine(package.Src, target, p,
                                    tcp?.Link?.EdgeCapable == true && source != null ? EdgeCue.ExitFlag(source.RelativePush.ExitSide) : 0);
                            }
                        }
                        else
                        {
                            _ = NativeMethods.GetCursorPos(ref lastXY);
                            package.Md.X = lastXY.X * 65535 / Common.screenWidth;
                            package.Md.Y = lastXY.Y * 65535 / Common.screenHeight;
                            _ = InputSimulation.SendMouse(package.Md);
                        }
                    }
                    else
                    {
                        _ = InputSimulation.SendMouse(package.Md);
                        _ = NativeMethods.GetCursorPos(ref lastXY);
                    }

                    // The actual injected position is already available here in
                    // both absolute and relative mode, including file drags.
                    if (package.Md.dwFlags == WM.WM_MOUSEMOVE && package.Des == Common.MachineID &&
                        source != null)
                        EdgeMotion.Track(lastXY, package.Src);
                    Common.LastX = lastXY.X;
                    Common.LastY = lastXY.Y;
                    CustomCursor.ShowFakeMouseCursor(Common.LastX, Common.LastY);
                }

                DragDrop.DragDropStep01(package.Md.dwFlags);
                DragDrop.DragDropStep09(package.Md.dwFlags, lastXY, fromPeer: true);
                break;

            case PackageType.NextMachine:
                Logger.LogDebug("PackageType.NextMachine received!");

                if (package.Src == Common.DesMachineID && Event.IsSwitchingByMouseEnabled())
                {
                    Event.PrepareToSwitchToMachine((ID)package.Md.WheelDelta, new Point(package.Md.X, package.Md.Y),
                        tcp?.Link?.EdgeCapable == true ? EdgeCue.ExitFromFlag(package.Md.dwFlags) : null);
                }

                break;

            case PackageType.ExplorerDragDrop:
                Package.PackageReceived.ExplorerDragDrop++;
                if (tcp?.Link != null && !DragDrop.IsDropping)
                    tcp.Link.RequestDrag(package);
                else
                    DragDrop.DragDropStep03(package);
                break;

            case PackageType.Heartbeat:
            case PackageType.Heartbeat_ex:
                Package.PackageReceived.Heartbeat++;

                if (SetupController.Current != null)
                {
                    _ = MachineStuff.AddToMachinePool(package);
                    break;
                }
                Encryption.GeneratedKey = Encryption.GeneratedKey || package.Type == PackageType.Heartbeat_ex;

                if (Encryption.GeneratedKey)
                {
                    Setting.Values.MyKey = Encryption.MyKey;
                    Common.SendPackage(ID.ALL, PackageType.Heartbeat_ex_l2);
                }

                string desMachine = MachineStuff.AddToMachinePool(package);

                if (Setting.Values.FirstRun && !string.IsNullOrEmpty(desMachine))
                {
                    Common.UpdateSetupMachineMatrix(desMachine);
                    MachineStuff.UpdateClientSockets("UpdateSetupMachineMatrix");
                }

                break;

            case PackageType.Heartbeat_ex_l2:
                if (SetupController.Current != null) break;
                Encryption.GeneratedKey = true;
                Setting.Values.MyKey = Encryption.MyKey;
                Common.SendPackage(ID.ALL, PackageType.Heartbeat_ex_l3);

                break;

            case PackageType.Heartbeat_ex_l3:
                if (SetupController.Current != null) break;
                Encryption.GeneratedKey = true;
                Setting.Values.MyKey = Encryption.MyKey;

                break;

            case PackageType.Awake:
                Package.PackageReceived.Heartbeat++;
                _ = MachineStuff.AddToMachinePool(package);
                Common.HumanBeingDetected();
                break;

            case PackageType.Hello:
                Package.PackageReceived.Hello++;
                Common.SendHeartBeat();
                string newMachine = MachineStuff.AddToMachinePool(package);
                if (Setting.Values.MachineMatrixString == null)
                {
                    string tip = newMachine + " saying Hello!";
                    tip += "\r\n Right Click to setup your machine Matrix";
                    Common.ShowToolTip(tip);
                }

                break;

            case PackageType.Hi:
                Package.PackageReceived.Hello++;
                break;

            case PackageType.ByeBye:
                Package.PackageReceived.ByeBye++;
                Common.ProcessByeByeMessage(package);
                break;

            case PackageType.Clipboard:
                Package.PackageReceived.Clipboard++;
                if (!Common.RunOnLogonDesktop && !Common.RunOnScrSaverDesktop)
                {
                    if (Clipboard.IsLegacyFileList(package) || !Setting.Values.ShareClipboard) break;
                    Clipboard.ClearOldOffer();
                    Clipboard.clipboardCopiedTime = Common.GetTick();
                    GetNameOfMachineWithClipboardData(package);
                    SignalBigClipboardData();
                }

                break;

            case PackageType.MachineSwitched:
                if (package.Des == Common.MachineID) DragDrop.BeginPeerVisit(package);
                if (Clipboard.clipboardCopiedTime > 0 && Common.GetTick() - Clipboard.clipboardCopiedTime < Clipboard.BIG_CLIPBOARD_DATA_TIMEOUT && (package.Des == Common.MachineID))
                {
                    Clipboard.clipboardCopiedTime = 0;
                    Clipboard.GetRemoteClipboard(ClipboardPostAction.Other);
                }

                break;

            case PackageType.ClipboardCapture:
                Package.PackageReceived.Clipboard++;
                if (!Common.RunOnLogonDesktop && !Common.RunOnScrSaverDesktop)
                {
                    if (package.Des == Common.MachineID || package.Des == ID.ALL)
                    {
                        GetNameOfMachineWithClipboardData(package);
                        Clipboard.GetRemoteClipboard(ClipboardPostAction.Mspaint);
                    }
                }

                break;

            case PackageType.CaptureScreenCommand:
                Package.PackageReceived.Clipboard++;
                if (package.Des == Common.MachineID || package.Des == ID.ALL)
                {
                    Common.SendImage(package.Src, Common.CaptureScreen());
                }

                break;

            case PackageType.ClipboardAsk:
                Package.PackageReceived.ClipboardAsk++;
                if (package.Des == Common.MachineID && package.PostAction == ClipboardPostAction.DurableFiles)
                {
                    QueuedFileTransfer.SendDurableOffer((int)package.Machine2, package.Src, package.MachineName);
                    break;
                }
                if (package.Des == Common.MachineID && package.PostAction == ClipboardPostAction.QueuedFiles)
                {
                    Logger.Log("Transfer rejected: the receiving PC uses an incompatible file protocol.");
                    TransferCenter.ReportFailure("File transfer versions are incompatible. Update both PCs.");
                    break;
                }

                if (package.Des == Common.MachineID)
                {
                    _ = Task.Run(() =>
                    {
                        try
                        {
                            System.Threading.Thread thread = Thread.CurrentThread;
                            thread.Name = $"{nameof(PackageType.ClipboardAsk)}.{thread.ManagedThreadId}";
                            Thread.UpdateThreads(thread);

                            string remoteMachine = package.MachineName;
                            using System.Net.Sockets.TcpClient client = Clipboard.ConnectToRemoteClipboardSocket(remoteMachine);
                            bool clientPushData = true;

                            var action = package.PostAction;
                            if (Clipboard.ShakeHand(ref remoteMachine, client.Client, out Stream enStream, out _, ref clientPushData, ref action))
                            {
                                SocketStuff.SendClipboardData(client.Client, enStream, remoteMachine, package.PostAction);
                            }
                        }
                        catch (Exception e)
                        {
                            Logger.Log(e);
                        }
                    });
                }

                break;

            case PackageType.ClipboardDragDrop:
                Package.PackageReceived.ClipboardDragDrop++;
                DragDrop.DragDropStep08(package);
                break;

            case PackageType.ClipboardDragDropOperation:
                Package.PackageReceived.ClipboardDragDrop++;
                if (tcp?.Link is { } endpoint) endpoint.Previews.ReceiveOffer(tcp, endpoint, package);
                else DragDrop.DragDropStep08_2(package);
                break;

            case PackageType.ClipboardDragDropEnd:
                Package.PackageReceived.ClipboardDragDropEnd++;
                // The sender swallowed the cancel click. Clear only its own
                // pending return gesture, and only for a matching live offer.
                if (!DragDrop.ReceiveDragCancellation(package, out bool endedActiveDrag))
                    DragDrop.DragDropStep12(package.Src);
                else if (endedActiveDrag && tcp?.Link?.Received is { } sender)
                    sender.RelativePush.Cancel("Drag cancelled");
                break;

            case PackageType.ClipboardText:
            case PackageType.ClipboardImage:
                Clipboard.clipboardCopiedTime = 0;
                if (package.Type == PackageType.ClipboardImage)
                {
                    Package.PackageReceived.ClipboardImage++;
                }
                else
                {
                    Package.PackageReceived.ClipboardText++;
                }

                if (tcp != null)
                {
                    Clipboard.ReceiveClipboardDataUsingTCP(
                        package,
                        package.Type == PackageType.ClipboardImage,
                        tcp);
                }

                break;

            case PackageType.HideMouse:
                DragDrop.ClosePeerGesture();
                EdgeMotion.Clear();
                Clipboard.HasSwitchedMachineSinceLastCopy = true;
                Common.HideMouseCursor(true);
                Helper.MainFormDotEx(false);
                break;

            default:
                if ((package.Type & PackageType.Matrix) == PackageType.Matrix)
                {
                    Package.PackageReceived.Matrix++;
                    MachineStuff.UpdateMachineMatrix(package);
                    break;
                }
                else
                {
                    // We should never get to this point!
                    Logger.Log("Invalid package received!");
                    return;
                }
        }
    }

    internal static void GetNameOfMachineWithClipboardData(DATA package)
    {
        Clipboard.LastIDWithClipboardData = package.Src;
        List<MachineInf> matchingMachines = MachineStuff.MachinePool.TryFindMachineByID(Clipboard.LastIDWithClipboardData);
        if (matchingMachines.Count >= 1)
        {
            Clipboard.LastMachineWithClipboardData = matchingMachines[0].Name.Trim();
        }

        /*
        lastMachineWithClipboardData =
            Common.GetString(BitConverter.GetBytes(package.machineNameHead));
        lastMachineWithClipboardData +=
            Common.GetString(BitConverter.GetBytes(package.machineNameTail));
        lastMachineWithClipboardData = lastMachineWithClipboardData.Trim();
         * */
    }

    private static void SignalBigClipboardData()
    {
        Logger.LogDebug("SignalBigClipboardData");
        Common.SetToggleIcon(new int[Common.TOGGLE_ICONS_SIZE] { Common.ICON_BIG_CLIPBOARD, -1, Common.ICON_BIG_CLIPBOARD, -1 });
    }
}
