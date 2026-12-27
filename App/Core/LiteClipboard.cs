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
    // Compatibility routing for older peers and all PNG clipboard traffic.
    internal const int InlineTextLimit = 16 * 1024;
    internal const int InlineCharacterLimit = 256 * 1024;
    internal static string RouteFor(int bytes, bool image, int characters) =>
        bytes > AutomaticLimit ? "On switch" :
        (image ? bytes <= InlineLimit : bytes <= InlineTextLimit && characters <= InlineCharacterLimit) ? "Inline" : "Background";

    internal const int AutoInlineBytes = 64 * 1024;
    internal static string NewRoute(int bytes, string requested) => requested switch
    {
        "Background" or "Persistent" => requested,
        "Inline" when bytes <= ClipboardInline.TextLimit => "Inline", // explicit benchmark
        _ => bytes <= AutoInlineBytes ? "Inline" : "Persistent",
    };

    internal static bool CanReceive => Setting.Values.ShareClipboard && !Common.RunOnLogonDesktop && !Common.RunOnScrSaverDesktop;
    internal static bool CanShare => Setting.Values.ShareClipboard &&
        !(Common.RunWithNoAdminRight && Setting.Values.OneWayClipboardMode) &&
        !Common.RunOnLogonDesktop && !Common.RunOnScrSaverDesktop;

    private const int FileListMarker = 0x4C464C31;

    [DllImport("user32.dll")]
    internal static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardOwner();

    private static uint lastWrite;
    private static uint RecordWrite()
    {
        uint sequence = GetClipboardSequenceNumber();
        Volatile.Write(ref lastWrite, sequence);
        return sequence;
    }

    internal static bool IsOurWrite(uint sequence)
    {
        if (sequence != 0 && Volatile.Read(ref lastWrite) == sequence) return true;
        IntPtr owner = GetClipboardOwner();
        if (owner == IntPtr.Zero) return false;
        _ = NativeMethods.GetWindowThreadProcessId(owner, out var pid);
        return pid == Environment.ProcessId;
    }

    // Older peers mark file selections and revocations in the same packet
    // type used to announce a large text or image copy. Ignore both.
    internal static bool IsLegacyFileList(DATA packet) => (int)packet.Machine1 == FileListMarker;

    // One cancellable background connection per peer, separate from input.
    internal static void PushClipboard(LiteLink link, CopyData copy)
    {
        if (!link.Alive || !copy.Available) return;
        double start = ProbeHistory.Clock;
        string name = MachineStuff.NameFromID(link.Peer);
        try
        {
            using var client = ConnectToRemoteClipboardSocket(name, copy.Token);
            using var cancel = copy.Token.Register(client.Dispose);
            bool push = true;
            var action = ClipboardPostAction.Other;
            if (!ShakeHand(ref name, client.Client, out var encrypted, out _, ref push, ref action)
                || !link.Alive || MachineStuff.MachinePool.ResolveID(name) != link.Peer)
                throw new IOException("Clipboard handshake failed.");
            WriteCopy(encrypted, copy, name);
            ClipboardActivity.Record("Background", "Sent", copy.Bytes.Length, start);
        }
        catch (Exception e)
        {
            if (!copy.Available || !link.Alive)
            {
                ClipboardActivity.Record("Background", "Superseded", copy.Bytes.Length, start);
                return;
            }
            ClipboardActivity.Record("On switch", "Fallback " + e.GetType().Name, copy.Bytes.Length, start);
            ClipboardTrial.Fallback(copy);
            Common.SendPackage(link.Peer, PackageType.Clipboard);
        }
    }

    internal static void WriteCopy(Stream output, CopyData copy, string peer)
    {
        if (!copy.Available) throw new OperationCanceledException();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(copy.Token);
        output.Write(new TransferHeader(copy.Bytes.Length, copy.Image ? "image" : "text").Encode());
        const int slice = 64 * 1024;
        for (int offset = 0; offset < copy.Bytes.Length; offset += slice)
        {
            if (!copy.Available) throw new OperationCanceledException();
            TransferPacing.WriteClipboard(output, copy.Bytes.AsSpan(offset, Math.Min(slice, copy.Bytes.Length - offset)), lifetime.Token, peer);
        }
        if (!copy.Available) throw new OperationCanceledException();
        FileTransferEngine.WritePadding(output, copy.Bytes.Length);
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
