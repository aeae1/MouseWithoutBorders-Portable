// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

// A switch from a controlled PC sends ExplorerDragDrop followed by HideMouse.
// Explorer needs the injected left button to stay down until OLE sees the helper.
// Other buttons and keys must still be released immediately on the switch.
internal sealed class RemoteDrag
{
    private DATA request;
    private object owner;
    private long requestedAt;
    private static int serial;
    private static int currentPress;
    private int press;
    internal bool Capturing => ticket != 0;
    internal static void NewPress() => Interlocked.Increment(ref currentPress);
    internal static int Press => Volatile.Read(ref currentPress);
    private static RemoteDrag active;
    private readonly object gate;
    private int ticket;
    private IntPtr window;
    private Action<bool> finish;

    internal RemoteDrag(object gate) => this.gate = gate;

    // Request.Src is the destination of the file, which might be a third PC.
    // The authenticated connection, not that field, owns the pressed button.
    internal void Disconnect(object stream)
    {
        if (ReferenceEquals(owner, stream)) Interrupt();
    }

    internal void Arm(DATA packet, long now, object stream = null)
    {
        if (ticket != 0) return;
        owner = stream;
        press = Press;
        request = packet.Snapshot();
        requestedAt = now;
    }

    // Called under the same peer gate as input delivery and disconnect.
    internal int Begin(HeldInput held, long now, Action<bool> release)
    {
        if (ticket != 0) return 0;
        var probe = request;
        request = null;
        if (probe == null || press != Press || now - requestedAt > 1000 || !held.LeftDown ||
            Interlocked.CompareExchange(ref active, this, null) != null) return 0;
        held.TakeLeft();
        request = probe;
        finish = release;
        ticket = Interlocked.Increment(ref serial);
        if (ticket == 0) ticket = Interlocked.Increment(ref serial);
        return ticket;
    }

    internal void Start(int id)
    {
        // Never wait for a UI thread, Explorer or the helper on the TCP reader.
        _ = Task.Delay(500).ContinueWith(_ => Complete(id, true), TaskScheduler.Default);
        _ = Task.Run(() =>
        {
            try
            {
                var target = Helper.HelperWindow;
                Point point = default;
                if (target == IntPtr.Zero || !NativeMethods.GetCursorPos(ref point)) { Complete(id, true); return; }
                lock (gate)
                {
                    if (ticket != id || press != Press) return;
                    window = target;
                    // Only the live owner can replace the helper ticket. Never
                    // hold the peer gate across synchronous window positioning.
                    DragDrop.SetRemoteTicket(target, id);
                    DragDrop.SetSelectionTicket(target, SelectionBridge.HelperToken((owner as TcpSk)?.Link, request));
                }
                DragDrop.PositionRemoteTarget(target, point, id, () => Volatile.Read(ref ticket) == id && press == Press);
                if (Volatile.Read(ref ticket) != id) DragDrop.HideRemoteTarget(target, id);
            }
            catch (Exception error) { Logger.Log(error); Complete(id, true); }
        });
    }

    internal void Interrupt()
    {
        request = null;
        if (ticket != 0) Complete(ticket, false);
    }

    internal DATA Complete(int id, bool hide)
    {
        lock (gate)
        {
            if (id == 0 || ticket != id) return null;
            var probe = request;
            var release = finish;
            var target = window;
            ticket = 0;
            request = null;
            finish = null;
            window = IntPtr.Zero;
            // A physical click on this PC may take over the native left
            // button while OLE is pending. Its own up must finish that click.
            try
            {
                if (press == Press) release(hide);
                else probe = null;
            }
            finally
            {
                Interlocked.CompareExchange(ref active, null, this);
                if (target != IntPtr.Zero) DragDrop.HideRemoteTarget(target, id);
            }
            return probe;
        }
    }

    internal static DATA Capture(int id) => Volatile.Read(ref active)?.Complete(id, true);
}

internal static partial class DragDrop
{
    private const string RemoteTargetProperty = "MWB.Portable.DragTicket";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetProp(IntPtr window, string name, IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetProp(IntPtr window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr RemoveProp(IntPtr window, string name);

    internal static int RemoteTicket(IntPtr window) => GetProp(window, RemoteTargetProperty).ToInt32();
    internal static void ForgetRemoteTarget(IntPtr window) => RemoveProp(window, RemoteTargetProperty);
    internal static void HideRemoteTarget(IntPtr window, int id) =>
        NativeMethods.PostMessage(window, SharedConst.END_REMOTE_DRAG, (IntPtr)id, IntPtr.Zero);

    internal static void SetRemoteTicket(IntPtr window, int ticket)
    {
        if (!SetProp(window, RemoteTargetProperty, (IntPtr)ticket))
            throw new InvalidOperationException("The file drag helper is unavailable.");
    }

    internal static void PositionRemoteTarget(IntPtr window, Point cursor, int ticket, Func<bool> current)
    {
        const uint noActivate = 0x10;
        if (!current() || RemoteTicket(window) != ticket) return;
        if (!NativeMethods.SetWindowPos(window, NativeMethods.HWND_TOPMOST, cursor.X - 100, cursor.Y - 100,
                200, 200, NativeMethods.SWP_SHOWWINDOW | noActivate))
            throw new InvalidOperationException("Unable to show the file drag helper.");
        // The controller has stopped sending motion to this PC. A small tagged
        // inward movement makes OLE retest the window under a stationary pointer.
        if (!current() || RemoteTicket(window) != ticket) return;
        var bounds = Screen.FromPoint(cursor).Bounds;
        InputSimulation.MoveMouseRelative(cursor.X < bounds.Left + bounds.Width / 2 ? 2 : -2,
            cursor.Y < bounds.Top + bounds.Height / 2 ? 2 : -2);
    }

    private static int lastRemoteOffer;

    internal static void RemoteFiles(int ticket, string[] paths)
    {
        // End the native drag over a non-accepting target before accessing disk.
        int press = RemoteDrag.Press;
        var probe = RemoteDrag.Capture(ticket);
        if (probe == null || paths == null || paths.Length == 0) return;
        if (!LocalSelection.Valid(paths)) { RejectSelection(LocalSelection.RejectionReason(paths)); return; }
        try
        {
            SelectionBridge.ModeChanged();
            int offer = QueuedFileTransfer.Offer(paths);
            lock (cancelSync)
            {
                if (press != RemoteDrag.Press || dragCancelledUntilPress || MouseDown || IsDropping)
                {
                    QueuedFileTransfer.RevokeOffer(offer);
                    return;
                }
                lastRemoteOffer = offeredFiles = offer;
                IsDragging = true;
                Clipboard.LastDragDropFile = paths[0];
                MachineStuff.dropMachineID = probe.Src;
            }
            SendClipboardBeatDragDrop();
            bool tagged = probe.Machine4 == (ID)ReturnDragMarker;
            Common.SkSend(new DATA
            {
                Type = PackageType.ClipboardDragDropOperation, Src = Common.MachineID, Des = probe.Src,
                Machine1 = tagged ? probe.Machine1 : ID.NONE, Machine2 = (ID)offer,
                Machine3 = (ID)QueuedFileTransfer.Marker, Machine4 = tagged ? probe.Machine4 : ID.NONE,
            }, null, false);
        }
        catch (Exception error)
        {
            Logger.Log(error);
            RejectSelection(error.Message);
        }
    }
}
