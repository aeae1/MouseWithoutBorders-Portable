// Licensed under the MIT license.
using System;
using System.IO;
using System.Threading;

namespace MouseWithoutBorders.Core;

internal enum DragLabMode { Original, Generic, Compact, Tcp, Invisible }

internal sealed record DragLabOptions(DragLabMode Mode, int PayloadKiB, int DelayMs)
{
    internal static readonly DragLabOptions Default = new(DragLabMode.Original, 0, 0);
    internal bool RequestsDetails => Mode is DragLabMode.Original or DragLabMode.Tcp or DragLabMode.Invisible;
    internal bool Valid => (uint)Mode <= (uint)DragLabMode.Invisible &&
        PayloadKiB is >= 0 and <= DragLab.MaxKiB && DelayMs is >= 0 and <= DragLab.MaxDelay &&
        (RequestsDetails || (PayloadKiB == 0 && DelayMs == 0));
}

// Session only. Each drag captures the source PC's settings once. In particular
// a late reply, an unrelated peer or editing the tab cannot retarget a test.
internal static class DragLab
{
    internal const int MaxKiB = 4096, MaxDelay = 2000;
    internal const int Tag = 0x444C4231; // DLB1
    internal const string LoadOp = "PreviewLab1";
    private static volatile DragLabOptions options = DragLabOptions.Default;
    internal static DragLabOptions Options
    {
        get => options;
        set => options = value is { Valid: true } ? value : DragLabOptions.Default;
    }

    internal static MOUSEDATA Announcement => new() { dwFlags = Tag, Y = 1 };
    internal static MOUSEDATA Describe(int offer, DragLabOptions test) => new()
    {
        dwFlags = Tag, X = offer, Y = (test.PayloadKiB << 3) | (int)test.Mode, WheelDelta = test.DelayMs,
    };

    internal static DragLabOptions Decode(MOUSEDATA data, int offer)
    {
        if (data.dwFlags != Tag || offer <= 0 || offer != data.X) return DragLabOptions.Default;
        var test = new DragLabOptions((DragLabMode)(data.Y & 7), data.Y >> 3, data.WheelDelta);
        return test.Valid ? test : DragLabOptions.Default;
    }

    internal static void StartSending(int offer, ID peer)
    {
        if (offer <= 0 || peer is ID.NONE or ID.ALL) return;
        bool ready = false;
        if (Common.Sk?.Hub.Active is { } routes)
            foreach (var link in routes)
                if (link.Peer == peer && link.Alive && link.DragLabReady) { ready = true; break; }
        var run = DragLabMetrics.Begin(offer, true, peer, ready ? Options : DragLabOptions.Default);
        if (!ready) run.SetNote("Peer has not announced Drag Lab. Using A.");
    }

    internal static DragLabRun For(ID peer) => DragLabMetrics.Active is { } run && run.Peer == peer ? run : null;
    internal static bool ForceTcp(DragLabRun run) =>
        run is { Current: true, Sending: true, Options.Mode: DragLabMode.Tcp } && DragDrop.IsDragging;
    internal static bool Invisible => DragLabMetrics.Active is { Sending: false, Options.Mode: DragLabMode.Invisible };

    internal static void CompactReceived(ID peer, int offer, TransferPreviewItem[] items, int count)
    {
        if (For(peer) is not { Sending: false, Options.Mode: DragLabMode.Compact } run || run.Offer != offer) return;
        Details(run, items, count);
    }

    internal static void Details(DragLabRun run, TransferPreviewItem[] items, int count)
    {
        if (!run.Current) { run.LateReply(); return; }
        long start = DragLabMetrics.Now;
        Common.DoSomethingInUIThread(() =>
        {
            if (!run.Current || DragDrop.CurrentPreview != (run.Peer, run.Offer)) { run.LateReply(); return; }
            run.MetadataUi(start);
            run.Metadata();
            if (run.Options.Mode != DragLabMode.Invisible)
                TransferDragVisual.SetFiles(run.Peer, run.Offer, items, count);
        });
    }

    // Only the local source can opt into a synthetic response. Another lab
    // peer cannot request more, repeat a request, or select a different offer.
    internal static bool Claim(DragLabRun run, ID peer, int offer, int bytes) =>
        run is { Sending: true, Options.Valid: true } && run.Peer == peer && run.Offer == offer &&
        bytes > 0 && run.Options.PayloadKiB * 1024 == bytes && run.TryClaimPayload();

    private static readonly byte[] zeros = new byte[32 * 1024];

    // Encrypted, separate preview socket. Never enqueue this on the input
    // stream. No file reads, giant strings, temporary files or transfer jobs.
    internal static void Payload(Stream stream, DragLabRun run, int bytes, CancellationToken token)
    {
        if (bytes <= 0 || bytes > MaxKiB * 1024 || bytes != run.Options.PayloadKiB * 1024)
            throw new InvalidDataException("Unexpected preview load.");
        byte[] buffer = run.Sending ? zeros : new byte[zeros.Length];
        for (int offset = 0; offset < bytes;)
        {
            token.ThrowIfCancellationRequested();
            if (!run.Current) throw new OperationCanceledException();
            int length = Math.Min(buffer.Length, bytes - offset);
            if (run.Sending) stream.Write(buffer, 0, length);
            else stream.ReadExactly(buffer, 0, length);
            offset += length;
            run.Bytes(-1, offset);
        }
        if (run.Sending) FileTransferEngine.WritePadding(stream, bytes);
        else FileTransferEngine.ReadPadding(stream, bytes);
    }
}

internal sealed partial class LiteLink
{
    private volatile bool labCapable, labAnnounced;
    private MOUSEDATA nextTest;
    internal bool DragLabReady => labCapable && labAnnounced;
    internal DragLabOptions TakeTest(DATA packet)
    {
        var test = nextTest;
        nextTest = default;
        return packet.Type == PackageType.ClipboardDragDropOperation && labCapable && packet.Src == Peer && packet.Des == Common.MachineID &&
            packet.Machine3 == (ID)QueuedFileTransfer.Marker
            ? DragLab.Decode(test, (int)packet.Machine2) : DragLabOptions.Default;
    }

    private void ReadTest(MOUSEDATA data)
    {
        if (data.X == 0 && data.Y == 1 && data.WheelDelta == 0) labCapable = true;
        nextTest = labCapable && data.X > 0 ? data : default;
    }

    private void SendOffer(DATA packet)
    {
        var run = DragLab.For(Peer);
        bool test = DragLabReady && run is { Current: true, Sending: true } && packet.Des == Peer &&
            packet.Src == Common.MachineID && packet.Machine3 == (ID)QueuedFileTransfer.Marker &&
            run.Offer == (int)packet.Machine2 && run.Options != DragLabOptions.Default;
        if (test)
            owner.TcpSend(tcp, new DATA { Type = PackageType.Hi, Des = Peer, Md = DragLab.Describe(run.Offer, run.Options) });
        owner.TcpSend(tcp, packet);
        if (!test || run.Options.Mode != DragLabMode.Compact || !run.Current) return;
        int bytes = DragLabCompact.Send(tcp, this, run.Offer);
        run.Bytes(bytes, 0);
        if (bytes == 0) run.SetNote("Compact details unavailable. Using generic icon.");
    }
}
