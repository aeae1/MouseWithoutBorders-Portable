// Licensed under the MIT license.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using MouseWithoutBorders.Class;

namespace MouseWithoutBorders.Core;

internal static partial class Clipboard
{
    internal const int InlineLimit = 3072;
    private const int FileListMarker = 0x4C464C31;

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
        // A clipboard change invalidates delayed text/image requests. An
        // active drag owns its path independently of the clipboard.
        if (!DragDrop.IsDragging && !DragDrop.IsDropping) LastDragDropFile = null;
        Published = null;
        clipboardCopiedTime = 0;
    }

    // Older peers mark file selections and revocations in the same packet
    // type used to announce a large text or image copy. Ignore both.
    internal static bool IsLegacyFileList(DATA packet) => (int)packet.Machine1 == FileListMarker;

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
