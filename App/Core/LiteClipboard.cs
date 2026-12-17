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
    private static readonly object Offers = new();
    private static (ID Source, int Offer, int Count, long Time) pendingCopy;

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

    private static void ClearOldOffer()
    {
        int old = Interlocked.Exchange(ref offeredCopy, 0);
        if (old > 0) QueuedFileTransfer.RevokeOffer(old);
        lock (Offers) pendingCopy = default;
    }

    // Multiple files and folders use the same single-use offer and receiver
    // validation as a drag. Never put local paths in an input frame.
    internal static void OfferFiles(string[] paths)
    {
        if (!Setting.Values.ShareClipboard || !Setting.Values.TransferFile) return;
        ClearOldOffer();
        var links = Common.Sk?.Hub.Active;
        if (links == null) return;
        int id = QueuedFileTransfer.Offer(paths);
        Interlocked.Exchange(ref offeredCopy, id);
        LastDragDropFile = null;
        LastClipboardData = null;
        lastClipboardObject = null;
        bool sent = false;
        foreach (var link in links.Where(l => l.Lite && MachineStuff.InMachineMatrix(l.Name)))
        {
            Common.SkSend(new DATA { Type = PackageType.Clipboard, Des = link.Peer, MachineName = Common.MachineName,
                Machine1 = (ID)FileListMarker, Machine2 = (ID)id, Machine3 = (ID)paths.Length }, null, false);
            sent = true;
        }
        if (!sent) Common.ShowToolTip("For multiple files or folders, drag the selection to the other PC or use Lite on both PCs.", 4500);
    }

    internal static bool NoticeFiles(DATA packet, TcpSk tcp)
    {
        lock (Offers)
        {
            pendingCopy = default;
            if ((int)packet.Machine1 != FileListMarker) return false;
            clipboardCopiedTime = 0;
            if (tcp.Link?.Lite == true && packet.Src == tcp.Link.Peer && packet.Des == Common.MachineID &&
                (int)packet.Machine2 > 0 && (int)packet.Machine3 is >= 1 and <= QueuedFileTransfer.MaxFiles &&
                Setting.Values.TransferFile && Setting.Values.ShareClipboard)
                pendingCopy = (packet.Src, (int)packet.Machine2, (int)packet.Machine3, Common.GetTick());
            return true;
        }
    }

    internal static bool TryReceiveFiles(ID source, ID destination)
    {
        (ID Source, int Offer, int Count, long Time) copy;
        lock (Offers)
        {
            copy = pendingCopy;
            if (copy.Offer == 0 || (source != ID.NONE && copy.Source != source) || destination != Common.MachineID) return false;
            pendingCopy = default;
        }
        if (Common.GetTick() - copy.Time > BIG_CLIPBOARD_DATA_TIMEOUT || !Setting.Values.TransferFile || !Setting.Values.ShareClipboard) return true;
        _ = Task.Run(() =>
        {
            var peer = MachineStuff.NameFromID(copy.Source);
            try
            {
                if (!Common.IsConnectedTo(copy.Source) || MachineStuff.MachinePool.ResolveID(peer) != copy.Source) return;
                var destination = TransferReceivePreferences.PrepareFallback(Setting.Values.DefaultReceivingFolder, TransferReceivePreferences.DesktopFolder);
                var preparation = DurableTransfers.BeginPreparation(copy.Offer, peer, false);
                try { DurableTransfers.RequestPreparedOffer(preparation, destination); }
                catch (Exception e) { preparation.Fail(e); throw; }
            }
            catch (Exception e) { Common.ShowToolTip(e.Message, 5000, ToolTipIcon.Error); }
        });
        return true;
    }

    // Run on a background worker. A large copy cannot monopolize the input socket.
    internal static void PushClipboard(LiteLink link, byte[] bytes, bool image)
    {
        if (!link.Alive || !Setting.Values.ShareClipboard || (Common.RunWithNoAdminRight && Setting.Values.OneWayClipboardMode)) return;
        if (bytes.Length <= InlineLimit)
        {
            foreach (var frame in InlineFrames(bytes, image, link.Peer))
                if (!link.Alive || !link.Post(frame)) return;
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
            if (!Setting.Values.ShareClipboard || (Common.RunWithNoAdminRight && Setting.Values.OneWayClipboardMode)) return;
            encrypted.Write(new TransferHeader(bytes.Length, image ? "image" : "text").Encode());
            encrypted.Write(bytes);
            FileTransferEngine.WritePadding(encrypted, bytes.Length);
            encrypted.Flush();
        }
        catch (Exception e)
        {
            Logger.Log("Using clipboard pull on switch: " + e.Message);
            if (link.Alive && ReferenceEquals(bytes, LastClipboardData)) Common.SendPackage(link.Peer, PackageType.Clipboard);
        }
    }

    internal static System.Collections.Generic.IEnumerable<DATA> InlineFrames(byte[] bytes, bool image, ID peer)
    {
        for (int offset = 0; offset < bytes.Length; offset += DATA_SIZE)
        {
            byte[] frame = new byte[Package.PACKAGE_SIZE_EX];
            Array.Copy(bytes, offset, frame, frame.Length - DATA_SIZE, Math.Min(bytes.Length - offset, DATA_SIZE));
            yield return new DATA(frame) { Id = Interlocked.Increment(ref Package.PackageID), Des = peer,
                Type = image ? PackageType.ClipboardImage : PackageType.ClipboardText };
        }
        yield return new DATA { Id = Interlocked.Increment(ref Package.PackageID), Des = peer, Type = PackageType.ClipboardDataEnd };
    }
}
