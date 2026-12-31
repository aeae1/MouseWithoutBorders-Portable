// Licensed under the MIT license.
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using Drag = MouseWithoutBorders.Core.DragDrop;
using Mode = MouseWithoutBorders.Core.DragLabMode;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class DragLabTests
{
    private const ID Peer = (ID)43;
    private const int Offer = 71;
    private DragLabOptions previous = DragLabOptions.Default;
    private bool wasDragging;

    [TestInitialize]
    public void Initialize()
    {
        previous = DragLab.Options;
        wasDragging = Drag.IsDragging;
        DragLabMetrics.End("Reset");
        DragLabMetrics.Clear();
    }

    [TestCleanup]
    public void Cleanup()
    {
        DragLabMetrics.End("Finished");
        DragLabMetrics.Clear();
        DragLab.Options = previous;
        Drag.IsDragging = wasDragging;
    }

    private static DragLabRun Begin(Mode mode, int kib = 0, bool sending = true) =>
        DragLabMetrics.Begin(Offer, sending, Peer, new DragLabOptions(mode, kib, 0));

    [TestMethod]
    public void OnlyDetailsModesCanRequestLoadAndOnlyWithinBounds()
    {
        foreach (Mode mode in Enum.GetValues<Mode>())
        {
            bool details = mode is Mode.Original or Mode.Tcp or Mode.Invisible;
            foreach (int kib in new[] { -1, 0, 1, 4096, 4097 })
            foreach (int delay in new[] { -1, 0, 1, 2000, 2001 })
            {
                var options = new DragLabOptions(mode, kib, delay);
                bool valid = kib is >= 0 and <= 4096 && delay is >= 0 and <= 2000 && (details || (kib == 0 && delay == 0));
                Assert.AreEqual(details, options.RequestsDetails);
                Assert.AreEqual(valid, options.Valid);
                DragLab.Options = options;
                var expected = valid ? options : DragLabOptions.Default;
                Assert.AreEqual(expected, DragLab.Options);
                Assert.AreEqual(expected, DragLab.Decode(DragLab.Describe(Offer, options), Offer));
            }
        }
        foreach (int id in new[] { -1, 5, 6, 7 })
        {
            DragLab.Options = new DragLabOptions((Mode)id, 0, 0);
            Assert.AreEqual(DragLabOptions.Default, DragLab.Options);
        }
        var data = DragLab.Describe(Offer, new DragLabOptions(Mode.Tcp, 33, 10));
        Assert.AreEqual(DragLabOptions.Default, DragLab.Decode(data, Offer + 1));
        data.dwFlags = DragLabCompact.Tag;
        Assert.AreEqual(DragLabOptions.Default, DragLab.Decode(data, Offer));
        Assert.AreEqual(DragLabOptions.Default, DragLab.Decode(DragLab.Announcement, 0));
        foreach (int bits in new[] { int.MinValue, 5, 6, 7, int.MaxValue })
            Assert.AreEqual(DragLabOptions.Default, DragLab.Decode(new MOUSEDATA { dwFlags = DragLab.Tag, X = Offer, Y = bits }, Offer));
    }

    [TestMethod, Timeout(30000)]
    public void OfferRequiresNegotiationAndIsConsumedOnlyOnceOnItsOwnLink() =>
        PortableWireTests.WithLoopback((owner, source, dest, socket) =>
        {
            var saved = Common.Sk;
            try
            {
                Common.Sk = owner;
                var link = source.Link = new LiteLink(owner, source, new PacketWindow(), 0);
                const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(LiteHub).GetField("active", instance)!.SetValue(owner.Hub, new[] { link });
                var options = DragLab.Options = new DragLabOptions(Mode.Tcp, 4096, 2000);
                DragLab.StartSending(0, Peer);
                DragLab.StartSending(Offer, ID.ALL);
                DragLab.StartSending(Offer, ID.NONE);
                Assert.IsNull(DragLabMetrics.Active);
                DragLab.StartSending(Offer, Peer);
                Assert.AreEqual(DragLabOptions.Default, DragLab.For(Peer).Options);

                var packet = new DATA { Type = PackageType.ClipboardDragDropOperation, Src = Peer,
                    Des = Common.MachineID, Machine2 = (ID)Offer, Machine3 = (ID)QueuedFileTransfer.Marker };
                void Control(MOUSEDATA md, ID peer = Peer) => link.Control(new DATA
                    { Type = PackageType.Hi, Src = peer, Des = Common.MachineID, Md = md });
                var test = DragLab.Describe(Offer, options);
                Control(DragLab.Announcement, (ID)99);
                Control(test);
                Assert.AreEqual(DragLabOptions.Default, link.TakeTest(packet));
                Control(DragLab.Announcement);
                Assert.IsFalse(link.DragLabReady, "Local hello still pending.");
                typeof(LiteLink).GetMethod("Pulse", instance)!.Invoke(link, [Environment.TickCount64]);
                Assert.IsTrue(link.DragLabReady);
                DragLab.StartSending(Offer, Peer);
                DragLab.Options = DragLabOptions.Default;
                Assert.AreEqual(options, DragLab.For(Peer).Options, "The active offer keeps its initial settings.");
                Assert.IsNull(DragLab.For((ID)99));
                // The writer must send the frozen configuration immediately
                // before the unchanged offer, even if the UI has since reset.
                var outbound = packet.Snapshot();
                outbound.Src = Common.MachineID;
                outbound.Des = Peer;
                typeof(LiteLink).GetMethod("SendOffer", instance)!.Invoke(link, [outbound]);
                DATA frame;
                do { frame = SocketStuff.TcpReceiveData(dest, out _); }
                while (frame.Type == PackageType.Hi && frame.Md.dwFlags != DragLab.Tag);
                Assert.AreEqual(DragLab.Tag, frame.Md.dwFlags);
                Assert.AreEqual(0, frame.Md.X);
                var notice = SocketStuff.TcpReceiveData(dest, out _);
                Assert.AreEqual(PackageType.Hi, notice.Type);
                Assert.AreEqual(options, DragLab.Decode(notice.Md, Offer));
                var offer = SocketStuff.TcpReceiveData(dest, out _);
                Assert.AreEqual(outbound.Type, offer.Type);
                Assert.AreEqual(outbound.Machine2, offer.Machine2);
                Assert.AreEqual(outbound.Machine3, offer.Machine3);

                foreach (var change in new Action<DATA>[]
                {
                    p => p.Type = PackageType.Mouse, p => p.Src = (ID)99, p => p.Des = ID.ALL,
                    p => p.Machine2 = (ID)(Offer + 1), p => p.Machine3 = ID.NONE,
                })
                {
                    var wrong = packet.Snapshot();
                    change(wrong);
                    Control(test);
                    Assert.AreEqual(DragLabOptions.Default, link.TakeTest(wrong));
                    Assert.AreEqual(DragLabOptions.Default, link.TakeTest(packet));
                }
                Control(test);
                Assert.AreEqual(options, link.TakeTest(packet));
                Assert.AreEqual(DragLabOptions.Default, link.TakeTest(packet));
            }
            finally { Common.Sk = saved; }
        });

    [TestMethod, Timeout(30000)]
    public void RealOfferServesAnEncryptedLoadedPreviewOnceAndRemainsAvailableForDrop() =>
        PortableWireTests.WithLoopback((_, source, dest, _) =>
        {
            bool logon = Common.RunOnLogonDesktop, saver = Common.RunOnScrSaverDesktop;
            int offer = 0;
            string path = Path.GetTempFileName();
            try
            {
                Common.RunOnLogonDesktop = Common.RunOnScrSaverDesktop = false;
                Setting.Values.ShareClipboard = Setting.Values.TransferFile = true;
                File.WriteAllText(path, "Content stays at source");
                offer = QueuedFileTransfer.Offer([path]);
                using var session = new FileTransferSession("Preview", 0, false);
                foreach (int kib in new[] { 0, 3 })
                {
                    var options = new DragLabOptions(Mode.Original, kib, 500);
                    var run = DragLabMetrics.Begin(offer, true, Peer, options);
                    var request = new TransferMessage { Op = kib == 0 ? "Preview" : DragLab.LoadOp, Offer = offer, Size = kib * 1024 };
                    if (kib > 0)
                        Assert.ThrowsException<InvalidDataException>(() =>
                            DurableTransfers.ServePreview((ID)99, request, Stream.Null, session));
                    DurableTransfers.ServePreview(Peer, request, source.EncryptedStream, session);
                    if (kib > 0)
                        Assert.ThrowsException<InvalidDataException>(() =>
                            DurableTransfers.ServePreview(Peer, request, Stream.Null, session));
                    run.End("Sent");
                    var receiver = DragLabMetrics.Begin(offer, false, (ID)42, options);
                    var reply = DurableTransfers.ReadPreview(dest.DecryptedStream, receiver, CancellationToken.None);
                    Assert.AreEqual(kib * 1024, reply.Size);
                    Assert.AreEqual(Path.GetFileName(path), reply.PreviewItems.Single().Name);
                    Assert.AreEqual(1, QueuedFileTransfer.PreviewItems(offer).Length);
                    Assert.IsFalse(DragLabMetrics.Report().Contains(Path.GetFileName(path)));
                    receiver.End("Cancelled");
                }
                Assert.AreEqual("Content stays at source", File.ReadAllText(path));
            }
            finally
            {
                Common.RunOnLogonDesktop = logon;
                Common.RunOnScrSaverDesktop = saver;
                if (offer != 0) QueuedFileTransfer.RevokeOffer(offer);
                File.Delete(path);
            }
        });

    [TestMethod]
    public void ReleasingThePhysicalDropCancelsItsReceiverWorkAndPreservesTheOffer()
    {
        var oldDrop = MachineStuff.dropMachineID;
        var oldClipboard = Clipboard.LastIDWithClipboardData;
        try
        {
            Drag.ResetDragForTests();
            var packet = new DATA { Type = PackageType.ClipboardDragDropOperation, Src = Peer,
                Des = Common.MachineID, Machine2 = (ID)Offer, Machine3 = (ID)QueuedFileTransfer.Marker };
            var options = new DragLabOptions(Mode.Invisible, 4096, 2000);
            long now = Environment.TickCount64;
            Assert.IsTrue(Drag.TryBeginDrop(packet, now, out _, out _, options));
            var run = DragLab.For(Peer);
            Assert.AreEqual(options, run.Options);
            Assert.IsTrue(DragLab.Invisible);
            using var pending = new CancellationTokenSource();
            Assert.IsTrue(run.RegisterPreview(pending));
            Assert.IsTrue(Drag.TryReleaseDrop(default, now + 1, false, out var source, out int id));
            Assert.AreEqual(Peer, source);
            Assert.AreEqual(Offer, id);
            Assert.IsTrue(pending.IsCancellationRequested);
            Assert.IsFalse(run.Current);
            Assert.IsFalse(DragLab.Invisible);
            Assert.IsNull(DragLab.For(Peer));
        }
        finally
        {
            Drag.ResetDragForTests();
            MachineStuff.dropMachineID = oldDrop;
            Clipboard.LastIDWithClipboardData = oldClipboard;
        }
    }

    [TestMethod]
    public void ForcedTcpIsScopedToLiveSourceMotionAndInvisibleOnlyToTheReceiver()
    {
        Drag.IsDragging = false;
        var source = Begin(Mode.Tcp);
        Assert.IsFalse(DragLab.ForceTcp(source));
        Drag.IsDragging = true;
        Assert.IsTrue(DragLab.ForceTcp(DragLab.For(Peer)));
        Assert.IsFalse(DragLab.ForceTcp(DragLab.For((ID)99)));
        Assert.IsFalse(DragLab.ForceTcp(Begin(Mode.Tcp, sending: false)));
        Assert.IsFalse(DragLab.ForceTcp(source));
        Assert.IsFalse(DragLab.ForceTcp(Begin(Mode.Original)));
        Begin(Mode.Invisible);
        Assert.IsFalse(DragLab.Invisible);
        var receiver = Begin(Mode.Invisible, sending: false);
        Assert.IsTrue(DragLab.Invisible);
        receiver.End("Cancelled");
        Assert.IsFalse(DragLab.Invisible);
        var resumed = Begin(Mode.Tcp);
        Drag.IsDragging = false;
        Assert.IsFalse(DragLab.ForceTcp(resumed));
    }

    [TestMethod]
    public void ClaimRequiresExactSourceOfferAndByteCountAndCannotBeReplayed()
    {
        Assert.IsFalse(DragLab.Claim(Begin(Mode.Original), Peer, Offer, 0));
        Assert.IsFalse(DragLab.Claim(Begin(Mode.Compact, 1), Peer, Offer, 1024));
        Assert.IsFalse(DragLab.Claim(Begin(Mode.Tcp, 1, false), Peer, Offer, 1024));
        var source = Begin(Mode.Invisible, 1);
        Assert.IsFalse(DragLab.Claim(source, ID.ALL, Offer, 1024));
        Assert.IsFalse(DragLab.Claim(source, (ID)99, Offer, 1024));
        Assert.IsFalse(DragLab.Claim(source, Peer, Offer + 1, 1024));
        foreach (int size in new[] { -1, 0, 1, 1023, 1025, int.MaxValue })
            Assert.IsFalse(DragLab.Claim(source, Peer, Offer, size));
        Assert.IsTrue(DragLab.Claim(source, Peer, Offer, 1024));
        Assert.IsFalse(DragLab.Claim(source, Peer, Offer, 1024));
        var stale = Begin(Mode.Tcp, 1);
        var active = Begin(Mode.Tcp, 1);
        Assert.IsFalse(DragLab.Claim(stale, Peer, Offer, 1024));
        active.End("Released");
        Assert.IsFalse(DragLab.Claim(active, Peer, Offer, 1024));
    }

    private sealed class Fragmented(byte[] bytes) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 503));
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, 503)]);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(33)]
    [DataRow(4096)]
    public void SyntheticLoadIsZeroFilledAndFramedEvenOnShortReads(int kib)
    {
        int size = kib * 1024, framed = size + FileTransferEngine.PaddingLength(size);
        using var output = new MemoryStream(framed + 2048);
        var source = Begin(Mode.Original, kib);
        Assert.IsTrue(DragLab.Claim(source, Peer, Offer, size));
        TransferWire.Write(output, new TransferMessage { Op = "Ok", Size = size, Names = ["example.bin"] });
        int start = (int)output.Position;
        DragLab.Payload(output, source, size, CancellationToken.None);
        Assert.AreEqual((long)start + framed, output.Length);
        Assert.IsFalse(output.GetBuffer().AsSpan(start, framed).ContainsAnyExcept((byte)0));
        output.WriteByte(0xAB);
        using var input = new Fragmented(output.GetBuffer());
        var reply = DurableTransfers.ReadPreview(input, Begin(Mode.Original, kib, false), CancellationToken.None);
        Assert.AreEqual("example.bin", reply.Names.Single());
        Assert.AreEqual((long)start + framed, input.Position);
        Assert.AreEqual(0xAB, input.ReadByte());
        foreach (var row in DragLabMetrics.Rows()) StringAssert.Contains(row.Details, $"extra bytes {size}");
    }

    [TestMethod]
    public void BadSizeShortBodyShortPaddingAndDamagedPaddingAreRejected()
    {
        const int size = 33 * 1024;
        var receiver = Begin(Mode.Tcp, 33, false);
        using var wrong = new MemoryStream();
        TransferWire.Write(wrong, new TransferMessage { Op = "Ok", Size = size + 1 });
        wrong.Position = 0;
        Assert.ThrowsException<InvalidDataException>(() => DurableTransfers.ReadPreview(wrong, receiver, CancellationToken.None));
        using var input = new MemoryStream(new byte[size + FileTransferEngine.PaddingLength(size)]);
        void Read(int n) => DragLab.Payload(input, receiver, n, CancellationToken.None);
        foreach (int n in new[] { int.MinValue, 0, 1, size - 1, size + 1, 4096 * 1024 + 1, int.MaxValue })
            Assert.ThrowsException<InvalidDataException>(() => Read(n));
        Assert.AreEqual(0L, input.Position);
        input.Position = input.Length - 1;
        input.WriteByte(1);
        input.Position = 0;
        Assert.ThrowsException<InvalidDataException>(() => Read(size));
        foreach (long length in new[] { input.Length - 1, size - 1L, 0L })
        {
            input.Position = 0;
            input.SetLength(length);
            Assert.ThrowsException<EndOfStreamException>(() => Read(size));
        }
    }

    private sealed class Interrupt(Action stop) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            base.Write(buffer, offset, count);
            stop();
        }
    }

    [TestMethod]
    public void CancelledAndSupersededLoadsStopBeforeWritingFurtherChunks()
    {
        const int size = 4096 * 1024;
        using var cancel = new CancellationTokenSource();
        using var output = new Interrupt(cancel.Cancel);
        var run = Begin(Mode.Original, 4096);
        Assert.ThrowsException<OperationCanceledException>(() => DragLab.Payload(output, run, size, cancel.Token));
        Assert.IsTrue(output.Length is > 0 and < size);
        StringAssert.Contains(run.Snapshot().Details, $"extra bytes {output.Length}");
        using var replacement = new Interrupt(() => Begin(Mode.Original, 4096));
        Assert.ThrowsException<OperationCanceledException>(() => DragLab.Payload(replacement, run, size, CancellationToken.None));
        Assert.IsTrue(replacement.Length is > 0 and < size);
        using var empty = new MemoryStream();
        var receiver = Begin(Mode.Original, 4096, false);
        Assert.ThrowsException<OperationCanceledException>(() => DragLab.Payload(empty, receiver, size, cancel.Token));
        Assert.AreEqual(0L, empty.Position);
    }
}
