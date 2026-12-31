// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;

using Microsoft.PowerToys.Telemetry;
using MouseWithoutBorders.Class;

// <summary>
//     Drag/Drop implementation.
// </summary>
// <history>
//     2008 created by Truong Do (ductdo).
//     2009-... modified by Truong Do (TruongDo).
//     2023- Included in PowerToys.
// </history>
namespace MouseWithoutBorders.Core;

/* Common.DragDrop.cs
 * Drag&Drop is one complicated implementation of the tool with some tricks.
 *
 * SEQUENCE OF EVENTS:
 * DragDropStep01: MachineX: Remember mouse down state since it could be a start of a dragging
 * DragDropStep02: MachineY: Send a message to the MachineX to ask it to check if it is
 *                           doing drag/drop
 * DragDropStep03: MachineX: Got explorerDragDrop, send WM_CHECK_EXPLORER_DRAG_DROP to its mainForm
 * DragDropStep04: MachineX: Show Mouse Without Borders Helper form at mouse cursor to get DragEnter event.
 * DragDropStepXX: MachineX: Mouse Without Borders Helper: Called by DragEnter, check if dragging a single file,
 *                           remember the file (set as its window caption)
 * DragDropStep05: MachineX: Get the file name from Mouse Without Borders Helper, hide Mouse Without Borders Helper window
 * DragDropStep06: MachineX: Broadcast a message saying that it has some drag file.
 * DragDropStep08: MachineY: Got ClipboardDragDrop, isDropping set, get the MachineX name from the package.
 * DragDropStep09: MachineY: Since isDropping is true, show up the drop form (looks like an icon).
 * DragDropStep10: MachineY: MouseUp, set isDropping to false, hide the drop "icon" and get data.
 * DragDropStep11: MachineX: Mouse move back without drop event, cancelling drag/dop
 *                           SendClipboardBeatDragDropEnd
 * DragDropStep12: MachineY: Hide the drop "icon" when received ClipboardDragDropEnd.
 *
 * FROM VERSION 1.6.3: Drag/Drop is temporary removed, Drop action cannot be done from a lower integrity app to a higher one.
 * We have to run a helper process...
 * http://forums.microsoft.com/MSDN/ShowPost.aspx?PageIndex=1&SiteID=1&PageID=1&PostID=736086
 *
 * 2008.10.28: Trying to restore the Drag/Drop feature by adding the drag/drop helper process. Coming in version
 * 1.6.5
 * */

internal static partial class DragDrop
{
    private static volatile bool isDragging;

    internal static bool IsDragging
    {
        get => DragDrop.isDragging;
        set => DragDrop.isDragging = value;
    }

    internal static void DragDropStep01(int wParam)
    {
        if (wParam is not WM.WM_LBUTTONDOWN and not WM.WM_LBUTTONUP) return;
        if (!Setting.Values.TransferFile)
        {
            return;
        }

        if (wParam == WM.WM_LBUTTONDOWN)
        {
            MouseDown = true;
            DragMachine = MachineStuff.desMachineID;
            MachineStuff.dropMachineID = ID.NONE;
            Logger.LogDebug("DragDropStep01: MouseDown");
        }
        else if (wParam == WM.WM_LBUTTONUP)
        {
            MouseDown = false;
            Logger.LogDebug("DragDropStep01: MouseUp");
        }

    }

    internal static void DragDropStep02()
    {
        if (MachineStuff.desMachineID == Common.MachineID)
        {
            Logger.LogDebug("DragDropStep02: SendCheckExplorerDragDrop sent to myself");
            Common.DoSomethingInUIThread(() =>
            {
                _ = NativeMethods.PostMessage(Common.MainForm.Handle, NativeMethods.WM_CHECK_EXPLORER_DRAG_DROP, (IntPtr)0, (IntPtr)0);
            });
        }
        else
        {
            SendCheckExplorerDragDrop();
            Logger.LogDebug("DragDropStep02: SendCheckExplorerDragDrop sent");
        }
    }

    internal static void DragDropStep03(DATA package)
    {
        if (Common.RunOnLogonDesktop || Common.RunOnScrSaverDesktop)
        {
            return;
        }

        if (package.Des == Common.MachineID || package.Des == ID.ALL)
        {
            Logger.LogDebug("DragDropStep03: ExplorerDragDrop Received.");
            MachineStuff.dropMachineID = package.Src; // Drop machine is the machine that sent ExplorerDragDrop
            if (MouseDown || IsDropping)
            {
                Logger.LogDebug("DragDropStep03: Mouse is down, check if dragging...sending WM_CHECK_EXPLORER_DRAG_DROP to myself...");
                Common.DoSomethingInUIThread(() =>
                {
                    _ = NativeMethods.PostMessage(Common.MainForm.Handle, NativeMethods.WM_CHECK_EXPLORER_DRAG_DROP, (IntPtr)0, (IntPtr)0);
                });
            }
        }
    }

    private static int dragDropStep05ExCalledByIpc;
    internal static long LastCaptureMs { get; private set; } = -1;

    internal static void DragDropStep04()
    {
        if (!IsDropping)
        {
            IntPtr h = Helper.HelperWindow;
            if (h != IntPtr.Zero)
            {
                long probe = DragTiming.Now;
                long captureStart = Environment.TickCount64;
                ForgetRemoteTarget(h);
                _ = Interlocked.Exchange(ref dragDropStep05ExCalledByIpc, 0);

                Common.MainForm.Hide();
                Common.MainFormVisible = false;

                Point p = default;

                // NativeMethods.SetWindowText(h, "");
                _ = NativeMethods.SetWindowPos(h, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, NativeMethods.SWP_SHOWWINDOW);

                for (int i = -10; i < 10; i++)
                {
                    if (dragDropStep05ExCalledByIpc > 0)
                    {
                        Logger.LogDebug("DragDropStep04: DragDropStep05ExCalledByIpc.");
                        break;
                    }

                    _ = NativeMethods.GetCursorPos(ref p);
                    Logger.LogDebug("DragDropStep04: Moving Mouse Without Borders Helper to (" + p.X.ToString(CultureInfo.CurrentCulture) + ", " + p.Y.ToString(CultureInfo.CurrentCulture) + ")");
                    _ = NativeMethods.SetWindowPos(h, NativeMethods.HWND_TOPMOST, p.X - 100 + i, p.Y - 100 + i, 200, 200, 0);
                    _ = NativeMethods.PostMessage(h, 0x000F, IntPtr.Zero, IntPtr.Zero); // WM_PAINT
                    Thread.Sleep(20);
                    Application.DoEvents();

                    // if (GetText(h).Length > 1) break;
                }
                LastCaptureMs = Environment.TickCount64 - captureStart;
                if (DragTiming.Active is { Sending: true } run && run.Started >= probe) run.Probe(probe);
            }
            else
            {
                Logger.LogDebug("DragDropStep04: Mouse without Borders Helper not found!");
            }
        }
        else
        {
            Logger.LogDebug("DragDropStep04: IsDropping == true, skip checking");
        }

        Logger.LogDebug("DragDropStep04: Got WM_CHECK_EXPLORER_DRAG_DROP, done with processing jump to DragDropStep05...");
    }

    private static int offeredFiles;
    private static int incomingFiles;
    private static ID incomingFileSource;
    internal static long PreviewStartedAt { get; private set; }
    internal static (ID Source, int Offer)? CurrentPreview
    {
        get
        {
            lock (cancelSync) return IsDropping ? (incomingFileSource, incomingFiles) : null;
        }
    }

    internal static bool IsIncomingOffer(int id) => IsDropping && incomingFiles == id;

    internal static void OfferAccepted(int id)
    {
        lock (cancelSync)
        {
            if (offeredFiles != id) return;
            EndSending("Accepted");
            IsDragging = false;
        }
    }

    internal static void RejectSelection(string reason)
    {
        // The helper already hid its drop target. Stop probing the same
        // selection without cancelling a different offer or a live drag.
        Interlocked.Exchange(ref dragDropStep05ExCalledByIpc, 1);
        TransferCenter.ReportFailure(reason);
    }

    internal static void DragDropFiles(string[] paths)
    {
        try
        {
            if (dragCancelledUntilPress) return;
            int offer = QueuedFileTransfer.Offer(paths);
            lock (cancelSync)
            {
                if (dragCancelledUntilPress) { QueuedFileTransfer.RevokeOffer(offer); return; }
                offeredFiles = offer;
            }
            DragDropStep05Ex(paths[0]);
        }
        catch (Exception error)
        {
            Logger.Log(error);
            RejectSelection(TransferErrors.Describe(error));
        }
    }

    internal static void DragDropStep05Ex(string dragFileName)
    {
        if (dragCancelledUntilPress) return;
        Logger.LogDebug("DragDropStep05 called.");

        _ = Interlocked.Exchange(ref dragDropStep05ExCalledByIpc, 1);

        if (Common.RunOnLogonDesktop || Common.RunOnScrSaverDesktop)
        {
            return;
        }

        if (!IsDropping)
        {
            _ = Launch.ImpersonateLoggedOnUserAndDoSomething(() =>
            {
                if (!string.IsNullOrEmpty(dragFileName) && (File.Exists(dragFileName) || Directory.Exists(dragFileName)))
                {
                    Clipboard.LastDragDropFile = dragFileName;
                    /*
                     * possibleDropMachineID is used as desID sent in DragDropStep06();
                     * */
                    if (MachineStuff.dropMachineID == ID.NONE)
                    {
                        MachineStuff.dropMachineID = MachineStuff.newDesMachineID;
                    }

                    DragDropStep06();
                    Logger.LogDebug("DragDropStep05: File dragging: " + dragFileName);
                    _ = NativeMethods.PostMessage(Common.MainForm.Handle, NativeMethods.WM_HIDE_DD_HELPER, (IntPtr)1, (IntPtr)0);
                }
                else
                {
                    Logger.LogDebug("DragDropStep05: File not found: [" + dragFileName + "]");
                    _ = NativeMethods.PostMessage(Common.MainForm.Handle, NativeMethods.WM_HIDE_DD_HELPER, (IntPtr)0, (IntPtr)0);
                }

                Logger.LogDebug("DragDropStep05: WM_HIDE_DDHelper sent");
            });
        }
        else
        {
            Logger.LogDebug("DragDropStep05: IsDropping == true, change drop machine...");
            lock (cancelSync)
            {
                RetirePreview("Switched");
                IsDropping = false;
            }
            Common.MainFormVisible = true; // WM_HIDE_DRAG_DROP
            SendDropBegin(); // To dropMachineID set in DragDropStep03
        }

        MouseDown = false;
    }

    private static void DragDropStep06()
    {
        lock (cancelSync)
        {
            if (dragCancelledUntilPress) return;
            IsDragging = true;
        }
        Logger.LogDebug("DragDropStep06: SendClipboardBeatDragDrop");
        SendClipboardBeatDragDrop();
        SendDropBegin();
    }

    internal static void DragDropStep08(DATA package)
    {
        Receiver.GetNameOfMachineWithClipboardData(package);
        Logger.LogDebug("DragDropStep08: ClipboardDragDrop Received. machine with drag file was set");
    }

    internal static PreviewTicket DragDropStep08_2(DATA package, bool compact = false)
    {
        if (package.Des != Common.MachineID || Common.RunOnLogonDesktop || Common.RunOnScrSaverDesktop) return null;
        if (!TryBeginDrop(package, Environment.TickCount64, out int offer, out var released, compact, out var ticket)) return null;
        if (released.HasValue)
        {
            DragDropStep10(package.Src, offer, released.Value);
            return null;
        }
        SchedulePreview();
        if (ticket is { Compact: false })
        {
            var source = MachineStuff.MachinePool.TryFindMachineByID(package.Src);
            if (source.Count > 0 && ticket.Current) DurableTransfers.Preview(source[0].Name.Trim(), ticket);
        }
        Logger.LogDebug("DragDropStep08_2: ClipboardDragDropOperation Received. IsDropping set");
        // A standby may publish another visit before the network reader
        // resumes. Bind subsequent parts to exactly the visit started here.
        return ticket;
    }

    private static int previewPending;
    private static long previewQueued;
    private static DragSample previewSample;

    private static void SchedulePreview()
    {
        var form = Common.MainForm;
        if (form == null || form.IsDisposed || !form.IsHandleCreated) return;
        if (Interlocked.Exchange(ref previewPending, 1) != 0) return;
        previewSample = DragTiming.Active;
        previewQueued = DragTiming.Now;
        try
        {
            form.BeginInvoke(new Action(() =>
            {
                // MoveImage reads the latest position. Never coalesce button events.
                var sample = previewSample;
                long queued = previewQueued;
                Volatile.Write(ref previewPending, 0);
                sample?.Ui(queued);
                TransferDragVisual.MoveImage();
            }));
        }
        catch (InvalidOperationException) { Volatile.Write(ref previewPending, 0); }
    }

    internal static void DragDropStep09(int wParam, Point? position = null, bool fromPeer = false)
    {
        if (wParam == WM.WM_MOUSEMOVE && IsDropping)
        {
            SchedulePreview();
        }
        else if (wParam == WM.WM_LBUTTONUP && (pendingReturn != null || IsDropping || IsDragging))
        {
            // Hit-test on the actual release, never on the later network reply.
            var target = IsDragging && !IsDropping ? default : TransferDropDestination.Capture(position ?? Cursor.Position);
            if (TryReleaseDrop(target, Environment.TickCount64, fromPeer, out var source, out int offer))
                DragDropStep10(source, offer, target);
        }
    }

    private static void DragDropStep10(ID sourceId, int offer, TransferDropDestination.Drop drop)
    {
        Logger.LogDebug("DragDropStep10: Hide the form and get data...");

        Common.DoSomethingInUIThread(() =>
        {
            _ = NativeMethods.PostMessage(Common.MainForm.Handle, NativeMethods.WM_HIDE_DRAG_DROP, (IntPtr)0, (IntPtr)0);
        });

        PowerToysTelemetry.Log.WriteEvent(new MouseWithoutBorders.Telemetry.MouseWithoutBordersDragAndDropEvent());
        if (offer != 0)
        {
            Common.DoSomethingInUIThread(() =>
            {
                try
                {
                    var sources = MachineStuff.MachinePool.TryFindMachineByID(sourceId);
                    if (sources.Count == 0) throw new IOException("The sending PC disconnected.");
                    string peer = sources[0].Name.Trim();
                    string folder = TransferDropDestination.Resolve(drop);
                    if (folder == null || WasDragCancelled(sourceId, offer)) return;
                    var preparation = DurableTransfers.BeginPreparation(offer, peer, false);
                    _ = System.Threading.Tasks.Task.Run(() =>
                    {
                        try
                        {
                            preparation.Token.ThrowIfCancellationRequested();
                            DurableTransfers.RequestPreparedOffer(preparation, folder);
                        }
                        catch (Exception error) { preparation.Fail(error); Logger.Log("Transfer unavailable: " + error.Message); }
                    });
                }
                catch (Exception error) { Logger.Log(error); TransferCenter.ReportFailure(TransferErrors.Describe(error)); }
            });
        }
        else Clipboard.GetRemoteClipboard(ClipboardPostAction.Desktop);
    }

    internal static void DragDropStep11()
    {
        CancelPendingReturn();
        Logger.LogDebug("DragDropStep11: Mouse drag coming back, canceling drag/drop");
        SendClipboardBeatDragDropEnd();
        lock (cancelSync)
        {
            RetirePreview("Returned");
            EndSending("Returned");
            IsDropping = false;
            IsDragging = false;
            DragMachine = (ID)1;
            Clipboard.LastIDWithClipboardData = ID.NONE;
            Clipboard.LastDragDropFile = null;
            MouseDown = false;
        }
    }

    internal static void DragDropStep12(ID peer = ID.NONE)
    {
        CancelPendingReturn(peer);
        Logger.LogDebug("DragDropStep12: ClipboardDragDropEnd received");
        lock (cancelSync)
        {
            RetirePreview("Left");
            IsDropping = false;
            Clipboard.LastIDWithClipboardData = ID.NONE;
        }

        Common.DoSomethingInUIThread(() =>
        {
            _ = NativeMethods.PostMessage(Common.MainForm.Handle, NativeMethods.WM_HIDE_DRAG_DROP, (IntPtr)0, (IntPtr)0);
        });
    }

    private static void SendCheckExplorerDragDrop()
    {
        DATA package = new();
        package.Type = PackageType.ExplorerDragDrop;

        /*
         * package.src = newDesMachineID:
         * sent from the master machine but the src must be the
         * new des machine since the previous des machine will get this and set
         * to possibleDropMachineID in DragDropStep3()
         * */
        package.Src = MachineStuff.newDesMachineID;

        package.Des = MachineStuff.desMachineID;
        package.MachineName = Common.MachineName;

        MarkReturnProbe(package, Environment.TickCount64);
        Common.SkSend(package, null, false);
    }

    internal static void ChangeDropMachine()
    {
        // desMachineID = current drop machine
        // newDesMachineID = new drop machine

        // 1. Cancelling dropping in current drop machine
        if (MachineStuff.dropMachineID == Common.MachineID)
        {
            // Drag/Drop coming through me
            lock (cancelSync)
            {
                RetirePreview("Switched");
                IsDropping = false;
            }
        }
        else
        {
            // Drag/Drop coming back
            SendClipboardBeatDragDropEnd();
        }

        // 2. SendClipboardBeatDragDrop to new drop machine
        // new drop machine is not me
        if (MachineStuff.newDesMachineID != Common.MachineID)
        {
            MachineStuff.dropMachineID = MachineStuff.newDesMachineID;
            SendDropBegin();
        }

        // New drop machine is me
        else
        {
            IsDropping = true;
        }
    }

    private static void SendClipboardBeatDragDrop()
    {
        Common.SendPackage(ID.ALL, PackageType.ClipboardDragDrop);
    }

    private static void SendDropBegin()
    {
        Logger.LogDebug("SendDropBegin...");
        DATA packet;
        lock (cancelSync)
        {
            if (dragCancelledUntilPress) return;
            // Keep the offer identity if cancellation races the actual send.
            // The receiver can then reject a late begin for that cancelled offer.
            packet = new DATA { Type = PackageType.ClipboardDragDropOperation,
                Des = MachineStuff.dropMachineID, Src = IsDragging ? Common.MachineID : incomingFileSource,
                MachineName = Common.MachineName,
                Machine2 = (ID)(IsDragging ? offeredFiles : incomingFiles),
                Machine3 = (ID)QueuedFileTransfer.Marker };
            if (IsDragging) BeginSending(offeredFiles, packet.Des);
        }
        Common.SkSend(packet, null, false);
    }

    private static void SendClipboardBeatDragDropEnd()
    {
        if (MachineStuff.desMachineID != Common.MachineID)
        {
            Common.SendPackage(MachineStuff.desMachineID, PackageType.ClipboardDragDropEnd);
        }
    }

    private static volatile bool isDropping;
    private static ID dragMachine;

    internal static ID DragMachine
    {
        get => DragDrop.dragMachine;
        set => DragDrop.dragMachine = value;
    }

    internal static bool IsDropping
    {
        get => DragDrop.isDropping;
        set => DragDrop.isDropping = value;
    }

    internal static bool MouseDown { get; set; }
}
