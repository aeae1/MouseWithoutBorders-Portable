// Licensed under the MIT license.
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using Drag = MouseWithoutBorders.Core.DragDrop;
using Clipboard = MouseWithoutBorders.Core.Clipboard;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class PreviewStreamTests
{
    private const ID A = (ID)42, B = (ID)43, C = (ID)44;
    private static DATA Offer(int id, int sequence = 37) => new()
    {
        Type = PackageType.ClipboardDragDropOperation, Id = sequence, Src = A, Des = B,
        Machine2 = (ID)id, Machine3 = (ID)QueuedFileTransfer.Marker,
    };
    private static DATA Announce(ID peer = A, ID local = B) => new()
    {
        Type = PackageType.Hi, Src = peer, Des = local, Md = PreviewStream.Announcement,
    };

    private static void Exercise(Action<SocketStuff, TcpSk, TcpSk, int> exercise) =>
        PortableWireTests.WithLoopback((owner, source, dest, _) =>
        {
            bool logon = Common.RunOnLogonDesktop, saver = Common.RunOnScrSaverDesktop;
            var drop = MachineStuff.dropMachineID;
            var clipboard = Clipboard.LastIDWithClipboardData;
            int offer = 0;
            string file = Path.GetTempFileName();
            try
            {
                Drag.ResetDragForTests();
                Common.RunOnLogonDesktop = Common.RunOnScrSaverDesktop = false;
                Setting.Values.ShareClipboard = Setting.Values.TransferFile = true;
                offer = QueuedFileTransfer.Offer([file]);
                source.Link = new LiteLink(owner, source, new PacketWindow(), 0);
                dest.Link = new LiteLink(owner, dest, new PacketWindow(), 0);
                source.Link.Control(new DATA { Type = PackageType.Hi, Src = B, Des = A,
                    Md = new MOUSEDATA { dwFlags = LiteLink.Ping, WheelDelta = ClipboardProtocol.Enabled } });
                exercise(owner, source, dest, offer);
            }
            finally
            {
                Drag.ResetDragForTests();
                Clipboard.LastIDWithClipboardData = clipboard;
                MachineStuff.dropMachineID = drop;
                if (offer != 0) QueuedFileTransfer.RevokeOffer(offer);
                File.Delete(file);
                Common.RunOnLogonDesktop = logon;
                Common.RunOnScrSaverDesktop = saver;
            }
        });

    private static string CurrentReport()
    {
        var report = new StringBuilder();
        DragTiming.Active.Append(report);
        return report.ToString();
    }

    [TestMethod]
    public void DragProbesAndOffersIdentifyPcsWithoutTheLocalDisplayName()
    {
        foreach (var type in new[] { PackageType.ExplorerDragDrop, PackageType.ClipboardDragDropOperation })
        {
            var packet = Offer(77);
            packet.Type = type;
            packet.Machine1 = (ID)51;
            packet.Machine4 = (ID)Drag.ReturnDragMarker;
            var idsOnly = packet.Bytes;
            Assert.AreEqual((int)Package.PACKAGE_SIZE, idsOnly.Length);
            packet.MachineName = "LOCAL-PC";
            CollectionAssert.AreEqual(idsOnly, packet.Bytes);
        }
    }

    [TestMethod, Timeout(30000)]
    public void DirectVisitUsesCompactPreviewOverEncryptedLinkAndPreservesMouseRelease() =>
        Exercise((owner, source, dest, id) =>
        {
            source.Link.Control(Announce(B, A));
            var descriptor = QueuedFileTransfer.TryPreview(id);
            int length = descriptor.Body.Length;
            void Mouse(int flags) => owner.TcpSend(source, new DATA { Type = PackageType.Mouse, Des = B,
                Md = new MOUSEDATA { dwFlags = flags, X = 123, Y = 234 } });
            owner.TcpSend(source, Announce());
            Mouse(WM.WM_MOUSEMOVE);
            source.Link.Previews.Send(owner, source, source.Link, Offer(id), true);
            Mouse(WM.WM_LBUTTONUP);
            Setting.Values.MachineId = (int)B;

            var reader = new TcpDragReader(dest);
            void Process() => Receiver.ProcessPackage(reader.Read(out _), dest, reader);
            Process();
            var move = reader.Read(out _);
            Assert.AreEqual(WM.WM_MOUSEMOVE, move.Md.dwFlags);
            Assert.IsTrue(SpinWait.SpinUntil(() => dest.BackingSocket.Available >= Package.PACKAGE_SIZE_EX, 5000));
            Assert.IsTrue(reader.TakeFollowing(move).IsEmpty);
            Process(); // header buffered by read-ahead
            Process(); // unchanged offer
            Assert.IsNotNull(Drag.CompactTicket(A, id));
            for (int n = 0; n < length; n += PreviewStream.DataBytes) Process();
            Assert.IsNull(Drag.CompactTicket(A, id));
            StringAssert.Contains(CurrentReport(), $"Compact · preview bytes {length}");
            Assert.AreEqual(WM.WM_LBUTTONUP, reader.Read(out _).Md.dwFlags);
            Assert.IsTrue(Drag.TryReleaseDrop(default, Environment.TickCount64, true, out var peer, out int actual));
            Assert.AreEqual(A, peer);
            Assert.AreEqual(id, actual);
            Assert.AreEqual(1, QueuedFileTransfer.PreviewItems(id).Length);
        });

    [TestMethod, Timeout(30000)]
    public void OldPeersReconnectedLinksAndForwardedOffersGetTheOriginalPacket() =>
        Exercise((owner, source, dest, id) =>
        {
            var packet = Offer(id);
            packet.Machine1 = (ID)51;
            packet.Machine4 = (ID)Drag.ReturnDragMarker;
            void Legacy(bool announced)
            {
                source.Link.Previews.Send(owner, source, source.Link, packet, announced);
                var ordinary = SocketStuff.TcpReceiveData(dest, out _);
                CollectionAssert.AreEqual(packet.Bytes, ordinary.Bytes);
            }
            Legacy(true); // No capability from the other end.
            source.Link.Control(Announce(C, A));
            Legacy(true);
            source.Link.Control(Announce(B, A));
            Legacy(false); // Our own announcement has not gone out yet.
            packet.Src = C; // A forwards C's original ID to B.
            Legacy(true);
            packet.Src = A;
            source.Link = new LiteLink(owner, source, source.Link.Received, 1);
            Legacy(true);
            owner.TcpSend(source, new DATA { Type = PackageType.ByeBye, Des = B });
            Assert.AreEqual(PackageType.ByeBye, SocketStuff.TcpReceiveData(dest, out _).Type);
        });

    [TestMethod, Timeout(30000)]
    public void RevokedAndDisabledPreviewsSendNoDetailsAndLeaveTheNextFrameIntact() =>
        Exercise((owner, source, dest, id) =>
        {
            source.Link.Control(Announce(B, A));
            Setting.Values.TransferFile = false;
            source.Link.Previews.Send(owner, source, source.Link, Offer(id), true);
            Setting.Values.TransferFile = true;
            QueuedFileTransfer.RevokeOffer(id);
            source.Link.Previews.Send(owner, source, source.Link, Offer(id, 38), true);
            owner.TcpSend(source, new DATA { Type = PackageType.Keyboard, Des = B });
            for (int i = 0; i < 2; i++)
            {
                var header = SocketStuff.TcpReceiveData(dest, out _);
                Assert.AreEqual(PreviewStream.Header, header.Md.dwFlags);
                Assert.AreEqual(0, header.Md.X);
                CollectionAssert.AreEqual(Offer(id, 37 + i).Bytes, SocketStuff.TcpReceiveData(dest, out _).Bytes);
            }
            Assert.AreEqual(PackageType.Keyboard, SocketStuff.TcpReceiveData(dest, out _).Type);
        });

    [TestMethod, Timeout(30000)]
    public void MaximumUnicodePreviewAndCancellationOnEncryptedStreamNeverConsumeAKey() =>
        Exercise((owner, source, dest, id) =>
        {
            var preview = CompactPreview.Prepare([new() { Name = new string('界', 255) }]);
            var packet = Offer(id);
            owner.TcpSend(source, Announce());
            SocketStuff.TcpSendPreview(source, source.Link, packet, preview);
            owner.TcpSend(source, new DATA { Type = PackageType.Keyboard, Des = B });
            Setting.Values.MachineId = (int)B;
            void Process() => Receiver.ProcessPackage(SocketStuff.TcpReceiveData(dest, out _), dest);
            Process(); Process(); Process();
            Assert.IsNotNull(Drag.CompactTicket(A, id));
            Process();
            Assert.IsTrue(Drag.HandleCancelMouse(WM.WM_RBUTTONDOWN, _ => { }, () => { }));
            for (int n = 1; n < PreviewStream.MaxParts; n++) Process();
            Assert.AreEqual(PackageType.Keyboard, SocketStuff.TcpReceiveData(dest, out _).Type);
            Assert.IsNull(Drag.CurrentPreview);
            Assert.IsNull(DragTiming.Active);
        });

    [TestMethod, Timeout(30000)]
    public void MissingDamagedOrLatePartsLeaveGenericPreviewAndDontAffectNextVisit() =>
        Exercise((owner, source, dest, id) =>
        {
            var preview = CompactPreview.Prepare([new() { Name = "one-long-filename.txt" }]);
            Setting.Values.MachineId = (int)B;
            var link = dest.Link;
            link.Control(Announce());
            var packet = Offer(id);
            DATA Part(int index)
            {
                var p = PreviewStream.Describe(packet, preview);
                PreviewStream.FillPart(p, preview.Body, index);
                return p;
            }
            void Start(int sequence, bool damage = false)
            {
                packet.Id = sequence;
                var header = PreviewStream.Describe(packet, preview);
                if (damage) header.Md.WheelDelta ^= 1;
                link.Control(header);
                link.Previews.ReceiveOffer(dest, link, packet);
                Assert.IsNotNull(Drag.CompactTicket(A, id));
            }
            Start(1);
            var late = Part(1);
            link.Control(Part(0));
            Start(2);
            link.Control(late);
            link.Control(Part(1)); // missing first part
            Assert.IsNotNull(Drag.CompactTicket(A, id));
            Start(3, true);
            link.Control(Part(0)); link.Control(Part(1));
            Assert.IsNotNull(Drag.CompactTicket(A, id));
            Start(4);
            link.Control(Part(0));
            Setting.Values.TransferFile = false;
            link.Control(Part(1));
            Setting.Values.TransferFile = true;
            Assert.IsNotNull(Drag.CompactTicket(A, id));
            Start(5);
            link.Control(Part(0)); link.Control(Part(1));
            Assert.IsNull(Drag.CompactTicket(A, id));
            StringAssert.Contains(CurrentReport(), "Compact · preview bytes");
            Assert.IsTrue(Drag.TryReleaseDrop(default, 0, true, out _, out int actual));
            Assert.AreEqual(id, actual);
        });
}
