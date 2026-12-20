// Licensed under the MIT license.
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

internal static partial class Clipboard
{
    internal const int InlineLimit = 3072;
    private const int FileListMarker = 0x4C464C31;
    private static int offeredCopy;
    private static readonly ClipboardOffers Offers = new();

    [DllImport("user32.dll")]
    internal static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardOwner();

    private static uint lastWrite;
    private static void RecordWrite() => Volatile.Write(ref lastWrite, GetClipboardSequenceNumber());

    internal static bool IsOurWrite(uint sequence)
    {
        if (sequence != 0 && Volatile.Read(ref lastWrite) == sequence) return true;
        IntPtr owner = GetClipboardOwner();
        if (owner == IntPtr.Zero) return false;
        _ = NativeMethods.GetWindowThreadProcessId(owner, out var pid);
        return pid == Environment.ProcessId;
    }

    internal static void ClearOldOffer()
    {
        // A request arriving after a remote clipboard update must not
        // retrieve a stale, locally copied file. A live drag owns its path.
        if (!DragDrop.IsDragging && !DragDrop.IsDropping) LastDragDropFile = null;
        Published = null;
        clipboardCopiedTime = 0;
        Offers.Replace(null);
        int old = Interlocked.Exchange(ref offeredCopy, 0);
        if (old > 0)
        {
            QueuedFileTransfer.RevokeOffer(old);
            NotifyRevoked(old);
        }
    }

    // Multiple files and folders use the same single-use offer and receiver
    // validation as a drag. Never put local paths in an input frame.
    internal static void OfferFiles(string[] paths)
    {
        if (!Setting.Values.ShareClipboard || !Setting.Values.TransferFile || (Common.RunWithNoAdminRight && Setting.Values.OneWayClipboardMode)) return;
        ClearOldOffer();
        var links = Common.Sk?.Hub.Active;
        if (links == null) return;
        int id = QueuedFileTransfer.Offer(paths);
        Interlocked.Exchange(ref offeredCopy, id);
        LastDragDropFile = null;
        bool sent = false;
        foreach (var link in links.Where(l => l.Lite && MachineStuff.InMachineMatrix(l.Name)))
        {
            Common.SkSend(new DATA { Type = PackageType.Clipboard, Des = link.Peer, MachineName = Common.MachineName,
                Machine1 = (ID)FileListMarker, Machine2 = (ID)id, Machine3 = (ID)paths.Length }, null, false);
            sent = true;
        }
        if (!sent) Common.ShowToolTip("For multiple files or folders, drag the selection to the other PC or update both PCs.", 4500);
    }

    // A file selection is single use, even when advertised to three peers.
    // Count zero retires just that selection. Older receivers discard an empty
    // list using the existing count check, without requesting a new transfer.
    internal static void OfferConsumed(int id)
    {
        if (id > 0 && Interlocked.CompareExchange(ref offeredCopy, 0, id) == id) NotifyRevoked(id);
    }

    private static void NotifyRevoked(int id)
    {
        try
        {
            var links = Common.Sk?.Hub.Active;
            if (links == null) return;
            foreach (var link in links.Where(l => l.Lite && MachineStuff.InMachineMatrix(l.Name)))
                Common.SkSend(new DATA { Type = PackageType.Clipboard, Des = link.Peer, MachineName = Common.MachineName,
                    Machine1 = (ID)FileListMarker, Machine2 = (ID)id, Machine3 = ID.NONE }, null, false);
        }
        catch (Exception e) { Logger.Log("Clipboard selection expired: " + e.Message); }
    }

    internal static bool NoticeFiles(DATA packet, TcpSk tcp)
    {
        if ((int)packet.Machine1 != FileListMarker) { Offers.Replace(null); return false; }
        if (tcp.Link?.Lite != true || packet.Src != tcp.Link.Peer || packet.Des != Common.MachineID ||
            (int)packet.Machine2 <= 0) return true;
        if (packet.Machine3 == ID.NONE)
        {
            Offers.Revoke(packet.Src, (int)packet.Machine2);
            return true;
        }
        clipboardCopiedTime = 0;
        Offers.Replace((int)packet.Machine3 is >= 1 and <= QueuedFileTransfer.MaxFiles &&
            Setting.Values.TransferFile && Setting.Values.ShareClipboard
            ? new ClipboardOffers.Copy(packet.Src, (int)packet.Machine2, (int)packet.Machine3, Common.GetTick()) : null);
        return true;
    }

    internal static bool TryReceiveFiles(ID source, ID destination)
    {
        if (destination != Common.MachineID || !Offers.Request(source, out var copy)) return false;
        if (copy == null) return true; // already prompting, or reserved behind the current prompt
        _ = Task.Run(async () =>
        {
            while (copy != null)
            {
                try
                {
                    await TransferDialogs.DispatchAsync(Common.MainForm,
                        () => Offers.Current(copy, Common.GetTick()) && !DurableTransfers.IsStopping,
                        () => ConfirmFiles(copy));
                }
                catch (InvalidOperationException) when (Common.MainForm is not { IsHandleCreated: true, Disposing: false }) { }
                catch (Exception e) { Common.ShowToolTip(e.Message, 5000, ToolTipIcon.Error); }
                finally { copy = Offers.Finish(copy); }
            }
        });
        return true;
    }

    private static void ConfirmFiles(ClipboardOffers.Copy copy)
    {
        bool Valid() => !DurableTransfers.IsStopping && Offers.Current(copy, Common.GetTick()) && Setting.Values.TransferFile &&
            Setting.Values.ShareClipboard && Common.IsConnectedTo(copy.Source);
        if (!Valid()) return;
        var peer = MachineStuff.NameFromID(copy.Source);
        if (MachineStuff.MachinePool.ResolveID(peer) != copy.Source) return;
        string configured = Setting.Values.DefaultReceivingFolder;
        string desktop = TransferReceivePreferences.DesktopFolder;
        string folder = TransferReceivePreferences.ResolveFolder(configured, desktop);
        var answer = TransferDialogs.Ask($"Receive {copy.Count} copied item(s) from {peer}? Folders include their contents.\n\nSave to\n{folder}",
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return;
        if (!Valid() || MachineStuff.MachinePool.ResolveID(peer) != copy.Source)
        {
            Common.ShowToolTip("That selection expired or was replaced. Copy the files again if needed.", 4500);
            return;
        }
        var preparation = DurableTransfers.BeginPreparation(copy.Offer, peer, false);
        // Release the prompt slot immediately. A slow manifest handshake
        // must not let another pending selection time out behind it.
        _ = Task.Run(() =>
        {
            try
            {
                var destination = TransferReceivePreferences.PrepareFallback(configured, desktop);
                DurableTransfers.RequestPreparedOffer(preparation, destination);
            }
            catch (Exception e) { preparation.Fail(e); Common.ShowToolTip(e.Message, 5000, ToolTipIcon.Error); }
        });
    }

    // Run on a background worker. A large copy cannot monopolize the input socket.
    internal static void PushClipboard(LiteLink link, byte[] bytes, bool image)
    {
        if (!link.Alive || !ReferenceEquals(bytes, Published?.Bytes) || !Setting.Values.ShareClipboard || (Common.RunWithNoAdminRight && Setting.Values.OneWayClipboardMode)) return;
        if (bytes.Length <= InlineLimit)
        {
            link.PostCopy(bytes, image);
            return;
        }
        string name = MachineStuff.NameFromID(link.Peer);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var client = ConnectToRemoteClipboardSocket(name, timeout.Token);
            bool push = true;
            var action = ClipboardPostAction.Other;
            if (!ShakeHand(ref name, client.Client, out var encrypted, out _, ref push, ref action)
                || !link.Alive || MachineStuff.MachinePool.ResolveID(name) != link.Peer)
                throw new IOException("Clipboard handshake failed.");
            if (!ReferenceEquals(bytes, Published?.Bytes) || !Setting.Values.ShareClipboard || (Common.RunWithNoAdminRight && Setting.Values.OneWayClipboardMode)) return;
            encrypted.Write(new TransferHeader(bytes.Length, image ? "image" : "text").Encode());
            encrypted.Write(bytes);
            FileTransferEngine.WritePadding(encrypted, bytes.Length);
            encrypted.Flush();
        }
        catch (Exception e)
        {
            Logger.Log("Using clipboard pull on switch: " + e.Message);
            if (link.Alive && ReferenceEquals(bytes, Published?.Bytes)) Common.SendPackage(link.Peer, PackageType.Clipboard);
        }
    }

    internal static System.Collections.Generic.IEnumerable<DATA> InlineFrames(byte[] bytes, bool image, ID peer)
    {
        for (int offset = 0; offset < bytes.Length; offset += DATA_SIZE)
        {
            byte[] frame = new byte[Package.PACKAGE_SIZE_EX];
            Array.Copy(bytes, offset, frame, frame.Length - DATA_SIZE, Math.Min(bytes.Length - offset, DATA_SIZE));
            yield return new DATA(frame) { Des = peer,
                Type = image ? PackageType.ClipboardImage : PackageType.ClipboardText };
        }
        yield return new DATA { Des = peer, Type = PackageType.ClipboardDataEnd };
    }
}
