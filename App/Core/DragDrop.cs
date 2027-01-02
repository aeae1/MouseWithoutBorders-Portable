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
 * DragDropFiles: MachineX: Validate the helper selection against the original press,
 *                          advertise it while held, then finish the native drag.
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

    private static bool FileDragEnabled => Clipboard.CanReceive && Setting.Values.TransferFile;
    private static bool CanOfferFiles => Clipboard.CanShare && Setting.Values.TransferFile;

    internal static void DragDropStep01(int wParam)
    {
        if (wParam == WM.WM_LBUTTONUP)
        {
            // A setting can change between the press and the release.
            lock (cancelSync) MouseDown = false;
        }
        else if (wParam == WM.WM_LBUTTONDOWN)
        {
            bool enabled = FileDragEnabled;
            lock (cancelSync)
            {
                DragMachine = enabled ? MachineStuff.desMachineID : ID.NONE;
                MachineStuff.dropMachineID = ID.NONE;
                MouseDown = enabled;
            }
        }
    }

    private static void QueueLocalProbe(int press)
    {
        Common.DoSomethingInUIThread(() =>
        {
            _ = NativeMethods.PostMessage(Common.MainForm.Handle, NativeMethods.WM_CHECK_EXPLORER_DRAG_DROP, (IntPtr)press, IntPtr.Zero);
        });
    }

    internal static bool CanProbeLocal => MouseDown && CanOfferFiles;

    internal static void DragDropStep02(DATA visit)
    {
        if (!MouseDown || !FileDragEnabled) return;
        if (MachineStuff.desMachineID == Common.MachineID)
        {
            if (CanProbeLocal) QueueLocalProbe(RemoteDrag.Press);
        }
        else SendCheckExplorerDragDrop(visit);
    }

    internal static void DragDropStep03(DATA package)
    {
        if (!CanOfferFiles) return;

        if (package.Des == Common.MachineID || package.Des == ID.ALL)
        {
            Logger.LogDebug("DragDropStep03: ExplorerDragDrop Received.");
            MachineStuff.dropMachineID = package.Src; // Drop machine is the machine that sent ExplorerDragDrop
            if (MouseDown || IsDropping)
            {
                Logger.LogDebug("DragDropStep03: Mouse is down, check if dragging...sending WM_CHECK_EXPLORER_DRAG_DROP to myself...");
                QueueLocalProbe(RemoteDrag.Press);
            }
        }
    }

    private static int dragDropStep05ExCalledByIpc;
    internal static long LastCaptureMs { get; private set; } = -1;

    internal static void DragDropStep04(int press)
    {
        if (!CurrentLocalPress(press)) return;
        if (!IsDropping)
        {
            IntPtr h = Helper.HelperWindow;
            if (h != IntPtr.Zero)
            {
                long probe = DragTiming.Now;
                long captureStart = Environment.TickCount64;
                if (!SetLocalPress(h, press)) return;
                _ = Interlocked.Exchange(ref dragDropStep05ExCalledByIpc, 0);

                Common.MainForm.Hide();
                Common.MainFormVisible = false;

                Point p = default;

                // NativeMethods.SetWindowText(h, "");
                _ = NativeMethods.SetWindowPos(h, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, NativeMethods.SWP_SHOWWINDOW);

                for (int i = -10; i < 10; i++)
                {
                    if (Volatile.Read(ref dragDropStep05ExCalledByIpc) != 0 || press != RemoteDrag.Press || dragCancelledUntilPress)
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

    private static bool CurrentLocalPress(int press) =>
        press != 0 && press == RemoteDrag.Press && !dragCancelledUntilPress && CanOfferFiles;

    // Offer() can wait for the filesystem. Revalidate the press and destination
    // after it returns, under the same lock as cancellation and a fresh press.
    internal static bool TryStartLocalOffer(int press, int offer, string firstPath)
    {
        if (!CanOfferFiles) return false;
        lock (cancelSync)
        {
            ID target = MachineStuff.dropMachineID;
            if (target == ID.NONE) target = MachineStuff.newDesMachineID;
            if (press == 0 || press != RemoteDrag.Press || dragCancelledUntilPress || !MouseDown || IsDragging || IsDropping ||
                target is ID.NONE or ID.ALL || target == Common.MachineID) return false;

            MachineStuff.dropMachineID = target;
            Clipboard.LastDragDropFile = firstPath;
            offeredFiles = offer;
            IsDragging = true;
            MouseDown = false;
            return true;
        }
    }

    internal static void DragDropFiles(int press, string[] paths)
    {
        if (press == 0 || press != RemoteDrag.Press) return;
        Interlocked.Exchange(ref dragDropStep05ExCalledByIpc, 1);
        try
        {
            if (!CurrentLocalPress(press) || !MouseDown || IsDragging || IsDropping) return;
            if (!LocalSelection.Valid(paths))
            {
                RejectSelection(LocalSelection.RejectionReason(paths));
                return;
            }

            // Offer validates every file and folder before publishing the selection.
            int offer = QueuedFileTransfer.Offer(paths);
            if (!TryStartLocalOffer(press, offer, paths[0]))
            {
                QueuedFileTransfer.RevokeOffer(offer);
                return;
            }
            SendClipboardBeatDragDrop();
            SendDropBegin(press, offer);
        }
        catch (Exception error)
        {
            if (!CurrentLocalPress(press)) return;
            Logger.Log(error);
            RejectSelection(TransferErrors.Describe(error));
        }
        finally
        {
            // Finish the native Explorer drag even if the physical up arrived
            // too early to transfer. A delayed cleanup cannot release a new press.
            var form = Common.MainForm;
            if (press == RemoteDrag.Press && form != null && form.IsHandleCreated)
                _ = NativeMethods.PostMessage(form.Handle, NativeMethods.WM_HIDE_DD_HELPER, (IntPtr)1, (IntPtr)press);
        }
    }

    internal static void DragDropStep08(DATA package)
    {
        Receiver.GetNameOfMachineWithClipboardData(package);
        Logger.LogDebug("DragDropStep08: ClipboardDragDrop Received. machine with drag file was set");
    }

    internal static PreviewTicket DragDropStep08_2(DATA package, bool compact = false)
    {
        if (package.Des != Common.MachineID || !FileDragEnabled) return null;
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
        else if (wParam == WM.WM_LBUTTONUP)
        {
            if (fromPeer) ClosePeerGesture();
            if (pendingReturn == null && !IsDropping && !IsDragging) return;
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

    private static void SendCheckExplorerDragDrop(DATA visit)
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

        if (visit != null && visit.Machine4 == (ID)ForwardDragMarker)
        {
            package.Machine1 = visit.Machine1;
            package.Machine4 = visit.Machine4;
        }
        else MarkReturnProbe(package, Environment.TickCount64);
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
        else IsDropping = true;
    }

    private static void SendClipboardBeatDragDrop()
    {
        Common.SendPackage(ID.ALL, PackageType.ClipboardDragDrop);
    }

    private static void SendDropBegin(int press = 0, int offer = 0)
    {
        Logger.LogDebug("SendDropBegin...");
        DATA packet;
        lock (cancelSync)
        {
            if (dragCancelledUntilPress || (press != 0 &&
                (press != RemoteDrag.Press || !IsDragging || offeredFiles != offer))) return;
            // Keep the offer identity if cancellation races the actual send.
            // The receiver can then reject a late begin for that cancelled offer.
            packet = new DATA { Type = PackageType.ClipboardDragDropOperation,
                Des = MachineStuff.dropMachineID, Src = IsDragging ? Common.MachineID : incomingFileSource,
                Machine2 = (ID)(IsDragging ? offeredFiles : incomingFiles),
                Machine3 = (ID)QueuedFileTransfer.Marker };
            if (packet.Src is ID.NONE or ID.ALL || (int)packet.Machine2 <= 0) return;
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

    internal static volatile bool MouseDown;
}
