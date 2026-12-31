// Licensed under the MIT license.
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using Drag = MouseWithoutBorders.Core.DragDrop;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class DragLabCompactTests
{
    private static DATA Header(byte[] body, int total = 1) => new()
    {
        Type = PackageType.Hi, Id = 11,
        Md = new MOUSEDATA { dwFlags = DragLabCompact.Tag, X = body.Length, Y = total,
            WheelDelta = BinaryPrimitives.ReadInt32LittleEndian(SHA256.HashData(body)) },
    };

    private static TransferPreviewItem[] Read(byte[] body, int total = 1)
    {
        byte[] padded = new byte[ClipboardInline.Padded(body.Length)];
        body.CopyTo(padded, 0);
        using var stream = new MemoryStream(padded);
        var items = DragLabCompact.Read(stream, Header(body, total));
        Assert.AreEqual(stream.Length, stream.Position);
        return items;
    }

    [TestMethod]
    public void FullUnicodeLeafOrAtMostThreeTypesEvenForTheLargestSelection()
    {
        string name = new('界', 255);
        byte[] single = DragLabCompact.Encode([new() { Name = name, IsDirectory = true }]);
        Assert.AreEqual(766, single.Length);
        var folder = Read(single).Single();
        Assert.IsTrue(folder.IsDirectory);
        Assert.AreEqual(name, folder.Name);
        var items = Enumerable.Range(0, QueuedFileTransfer.MaxFiles)
            .Select(i => new TransferPreviewItem { Name = $"private-{i}.txt" }).ToArray();
        items[^2] = new() { Name = "private.png" };
        items[^1] = new() { Name = "private", IsDirectory = true };
        byte[] stack = DragLabCompact.Encode(items);
        Assert.IsTrue(stack.Length < 32);
        Assert.IsFalse(Encoding.UTF8.GetString(stack).Contains("private"));
        var icons = Read(stack, items.Length);
        Assert.IsTrue(icons[0].IsDirectory);
        CollectionAssert.AreEqual(new[] { "folder", "file.txt", "file.png" }, icons.Select(x => x.Name).ToArray());
        Assert.AreEqual(0, DragLabCompact.Encode([]).Length);
        Assert.AreEqual(0, DragLabCompact.Encode([new() { Name = @"C:\secret\name.txt" }]).Length);
        Assert.AreEqual(0, DragLabCompact.Encode([new() { Name = "\ud800" }]).Length);
    }

    [TestMethod]
    public void InvalidFramesFailClosedAndInvalidNamesKeepTheGenericIcon()
    {
        using var stream = new MemoryStream(new byte[32]);
        foreach (int length in new[] { int.MinValue, 0, 1, 769, int.MaxValue })
        {
            var invalid = Header([1, 2]);
            invalid.Md.X = length;
            Assert.ThrowsException<InvalidDataException>(() => DragLabCompact.Read(stream, invalid));
        }
        foreach (int total in new[] { 0, 257 })
            Assert.ThrowsException<InvalidDataException>(() => DragLabCompact.Read(stream, Header([1, 2], total)));
        Assert.AreEqual(0L, stream.Position);
        Assert.ThrowsException<InvalidDataException>(() => DragLabCompact.Read(stream, Header([1, 2])));
        Assert.ThrowsException<EndOfStreamException>(() => DragLabCompact.Read(stream, Header([0, 0])));
        stream.Position = 31;
        stream.WriteByte(5);
        stream.Position = 0;
        Assert.ThrowsException<InvalidDataException>(() => DragLabCompact.Read(stream, Header([0, 0])));
        foreach (string text in new[] { @"f..\secret", "ffoo\0fbar", "fNUL", "d.", "xfile" })
            Assert.AreEqual(0, Read(Encoding.UTF8.GetBytes(text)).Length);
        Assert.AreEqual(0, Read([(byte)'f', 255]).Length);
        Assert.AreEqual(0, Read("ffile\0ffile\0ffile\0ffile"u8.ToArray(), 4).Length);
    }

    [TestMethod, Timeout(30000)]
    public void EncryptedReadAheadStopsForPreviewAndResumesAtReleaseEvenIfCancelled() =>
        PortableWireTests.WithLoopback((owner, source, dest, socket) =>
        {
            bool logon = Common.RunOnLogonDesktop, saver = Common.RunOnScrSaverDesktop;
            int offer = 0;
            string path = Path.GetTempFileName();
            try
            {
                Common.RunOnLogonDesktop = Common.RunOnScrSaverDesktop = false;
                Setting.Values.ShareClipboard = Setting.Values.TransferFile = true;
                offer = QueuedFileTransfer.Offer([path]);
                source.Link = new LiteLink(owner, source, new PacketWindow(), 0);
                dest.Link = new LiteLink(owner, dest, new PacketWindow(), 0);
                Assert.AreEqual(0, DragLabCompact.Send(source, source.Link, offer));
                source.Link.Control(new DATA { Type = PackageType.Hi, Src = (ID)43, Des = (ID)42,
                    Md = new MOUSEDATA { dwFlags = LiteLink.Ping, WheelDelta = ClipboardProtocol.Enabled } });
                void Mouse(int flags) => owner.TcpSend(source, new DATA { Type = PackageType.Mouse, Des = (ID)43,
                    Md = new MOUSEDATA { dwFlags = flags, X = 123, Y = 234 } });
                Mouse(WM.WM_MOUSEMOVE);
                int size = DragLabCompact.Send(source, source.Link, offer);
                Assert.IsTrue(size > 0);
                Assert.AreEqual(size, DragLabCompact.Send(source, source.Link, offer));
                Assert.AreEqual(size, DragLabCompact.Send(source, source.Link, offer));
                QueuedFileTransfer.RevokeOffer(offer);
                Assert.AreEqual(0, DragLabCompact.Send(source, source.Link, offer));
                Mouse(WM.WM_LBUTTONUP);

                Setting.Values.MachineId = 43;
                var reader = new TcpDragReader(dest);
                var move = reader.Read(out _);
                Assert.AreEqual(WM.WM_MOUSEMOVE, move.Md.dwFlags);
                Assert.IsTrue(SpinWait.SpinUntil(() => socket.Available >= Package.PACKAGE_SIZE_EX, 5000));
                Assert.IsTrue(reader.TakeFollowing(move).IsEmpty);
                Drag.SetDragForTests((ID)42, offer, false);
                int deliveries = 0;
                void Preview(ID peer, int id, TransferPreviewItem[] icons, int total)
                {
                    Assert.AreEqual((ID)42, peer);
                    Assert.AreEqual(offer, id);
                    Assert.AreEqual(1, total);
                    Assert.AreEqual(Path.GetFileName(path), icons.Single().Name);
                    deliveries++;
                }
                var header = reader.Read(out _);
                Assert.AreEqual(size, header.Md.X);
                Assert.ThrowsException<InvalidDataException>(() => DragLabCompact.Receive(dest, dest.Link, header, false, Preview));
                var oldLink = new LiteLink(owner, dest, dest.Link.Received, 0);
                Assert.ThrowsException<InvalidDataException>(() => DragLabCompact.Receive(dest, oldLink, header, true, Preview));
                var forged = header.Snapshot();
                forged.Src = (ID)99;
                Assert.ThrowsException<InvalidDataException>(() => DragLabCompact.Receive(dest, dest.Link, forged, true, Preview));
                DragLabCompact.Receive(dest, dest.Link, header, true, Preview);
                Assert.AreEqual(1, deliveries);
                Drag.ResetDragForTests();
                DragLabCompact.Receive(dest, dest.Link, reader.Read(out _), true, Preview);
                Drag.SetDragForTests((ID)42, offer, false);
                Setting.Values.TransferFile = false;
                DragLabCompact.Receive(dest, dest.Link, reader.Read(out _), true, Preview);
                Assert.AreEqual(1, deliveries);
                Assert.AreEqual(WM.WM_LBUTTONUP, reader.Read(out _).Md.dwFlags);
            }
            finally
            {
                Common.RunOnLogonDesktop = logon;
                Common.RunOnScrSaverDesktop = saver;
                Drag.ResetDragForTests();
                QueuedFileTransfer.RevokeOffer(offer);
                File.Delete(path);
            }
        });
}
