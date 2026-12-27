// Licensed under the MIT license.
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using Clipboard = MouseWithoutBorders.Core.Clipboard;
using SocketStatus = MouseWithoutBorders.Class.SocketStatus;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class ClipboardInlineTests
{
    private const int Slice = ClipboardInline.Slice;

    [TestMethod]
    public void ModernRouteUsesPackedByteLimitWithoutChangingLegacyInlineRules()
    {
        foreach (int delta in new[] { -1, 0, 1 })
        {
            int length = 4 * 1024 * 1024 + delta;
            Assert.AreEqual(delta <= 0 ? "Inline" : "Persistent", Clipboard.NewRoute(length, "Inline"));
            Assert.AreEqual("Persistent", Clipboard.NewRoute(length, "Auto"));
            Assert.AreEqual(delta <= 0 ? "Inline" : "Persistent", Clipboard.NewRoute(65536 + delta, "Auto"));
            foreach (string request in new[] { "Persistent", "Background" })
                Assert.AreEqual(request, Clipboard.NewRoute(length, request));
            Assert.AreEqual("Background", Clipboard.RouteFor(length, false, 1));
        }
    }

    private static DATA Header(int id, int total, int offset, byte[] bytes) => new()
    {
        Type = PackageType.Hi, Src = (ID)42, Des = (ID)43, Id = id,
        Md = new MOUSEDATA { dwFlags = ClipboardInline.Tag, X = total, Y = offset,
            WheelDelta = BinaryPrimitives.ReadInt32LittleEndian(SHA256.HashData(bytes)) },
    };

    [TestMethod]
    public void DisabledAndSupersededCopiesDoNotLeaveBytesOrDeliverPartialSelections()
    {
        var ids = new List<int>();
        var receiver = new ClipboardInline((_, id, _, _, _, _) => ids.Add(id), (_, _) => true);
        var bytes = new byte[Slice];
        const int total = 3 * Slice;
        using var stream = new MemoryStream(new byte[8 * Slice]);
        void Read(int id, int offset, bool enabled) =>
            receiver.ReadSlice(stream, (ID)42, Header(id, total, offset, bytes), enabled);
        Read(1, 0, true);
        Read(1, Slice, false);
        Read(1, 2 * Slice, true);
        Read(2, 0, false);
        Read(3, 0, true);
        Read(4, 0, true);
        Read(4, Slice, true);
        Read(4, 2 * Slice, true);
        Assert.AreEqual(stream.Length, stream.Position);
        CollectionAssert.AreEqual(new[] { 4 }, ids);
    }

    [TestMethod]
    public void MalformedSizesOffsetsPayloadsAndShortReadsFailClosed()
    {
        var receiver = new ClipboardInline((_, _, _, _, _, _) => Assert.Fail("Corrupt data reached the clipboard."), (_, _) => true);
        byte[] bytes = new byte[Slice];
        using var stream = new MemoryStream(bytes);
        void Reject(DATA header) => Assert.ThrowsException<InvalidDataException>(() =>
            receiver.ReadSlice(stream, (ID)42, header, true));
        foreach (int length in new[] { int.MinValue, -3073, 0, 4 * 1024 * 1024 + 1, int.MaxValue })
            Reject(Header(1, length, 0, bytes));
        Reject(Header(0, 1, 0, bytes));
        Reject(Header(1, 1, -1, bytes));
        Reject(Header(1, 1, 1, bytes));
        Reject(Header(1, Slice + 1, Slice, bytes));
        Assert.AreEqual(0L, stream.Position);
        receiver.ReadSlice(stream, (ID)42, Header(1, 3 * Slice, 0, bytes), true);
        Reject(Header(2, 3 * Slice, Slice, bytes));
        Reject(Header(1, 3 * Slice + 1, Slice, bytes));
        Reject(Header(1, 3 * Slice, 2 * Slice, bytes));
        var shortHeader = Header(2, 1, 0, [42]);
        Assert.ThrowsException<EndOfStreamException>(() => receiver.ReadSlice(stream, (ID)42, shortHeader, true));
        stream.Position = 0;
        Reject(shortHeader); // Incorrect body.
        bytes[0] = 42;
        bytes[31] = 1;
        stream.Position = 0;
        Reject(shortHeader); // Incorrect padding.
    }

    [TestMethod, Timeout(45000)]
    public void EncryptedFourMiBCopyYieldsToDragPingAndReleaseAndRequiresNegotiation()
    {
        var settings = Setting.Values;
        var original = Clipboard.Published;
        var key = Encryption.MyKey;
        var magic = Encryption.MagicNumber;
        var sent = Package.PackageSent;
        bool logon = Common.RunOnLogonDesktop, saver = Common.RunOnScrSaverDesktop;
        string folder = Directory.CreateTempSubdirectory("clipboard-inline-").FullName;
        try
        {
            string prefs = Path.Combine(folder, "test.json");
            PortableApplication.SaveInitialSettings(prefs, PortableApplication.AppModePortable);
            Setting.Values = new MouseWithoutBorders.Class.Settings(
                new Microsoft.PowerToys.Settings.UI.Library.SettingsUtils(prefs), false);
            Setting.Values.PauseInstantSaving = true;
            Setting.Values.ShareClipboard = true;
            Setting.Values.MachineId = 42;
            Common.RunOnLogonDesktop = Common.RunOnScrSaverDesktop = false;
            Encryption.InitEncryption();
            Encryption.MyKey = Encryption.CreateRandomKey();
            Encryption.MagicNumber = Encryption.Get24BitHash(Encryption.MyKey);
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            using var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true, SendTimeout = 5000 };
            client.Connect((IPEndPoint)listener.LocalEndpoint);
            using var socket = listener.AcceptSocket();
            socket.ReceiveTimeout = 5000;
            using var source = new TcpSk(true, client.Client, SocketStatus.Connected, "DEST") { MachineId = 43 };
            using var dest = new TcpSk(false, socket, SocketStatus.Connected, "SOURCE") { MachineId = 42 };
            var owner = (SocketStuff)RuntimeHelpers.GetUninitializedObject(typeof(SocketStuff));
            source.Link = new LiteLink(owner, source, new PacketWindow(), 0);
            dest.Link = new LiteLink(owner, dest, new PacketWindow(), 0);
            var reader = new TcpDragReader(dest);
            var received = new List<(int Id, bool Image, byte[] Bytes)>();
            var receiver = new ClipboardInline((peer, id, bytes, image, route, _) =>
            {
                Assert.AreEqual((ID)42, peer);
                Assert.AreEqual("Inline", route);
                received.Add((id, image, bytes));
            }, (peer, id) => peer == (ID)42 && id is 10 or 11 or 12);
            void Enable(LiteLink link)
            {
                link.Control(new DATA { Type = PackageType.Hi, Src = link.Peer, Des = Common.MachineID,
                    Md = new MOUSEDATA { dwFlags = LiteLink.Ping, WheelDelta = ClipboardProtocol.Enabled } });
                Assert.IsTrue(link.ClipboardReady);
            }

            byte[] data = new byte[4 * 1024 * 1024];
            new Random(42).NextBytes(data);
            var copy = Clipboard.Published = new Clipboard.CopyData(data, false) { Id = 10 };
            var writer = new ClipboardInline.Sender(copy);
            Assert.IsFalse(writer.SendNext(source, source.Link));
            Assert.AreEqual(0, socket.Available, "No extended frame without negotiation.");
            source.Link.Control(new DATA { Type = PackageType.Hi, Src = (ID)43, Des = (ID)42,
                Md = new MOUSEDATA { dwFlags = LiteLink.Ping, WheelDelta = ClipboardProtocol.Disabled } });
            Assert.IsTrue(source.Link.ClipboardReady);
            Assert.IsFalse(writer.SendNext(source, source.Link));
            Assert.AreEqual(0, socket.Available, "A peer that disabled sharing must not receive payloads.");
            Enable(source.Link);
            Setting.Values.MachineId = 43;
            var unexpected = Header(1, 1, 0, [42]);
            Assert.ThrowsException<InvalidDataException>(() => receiver.Receive(dest, dest.Link, unexpected));
            Enable(dest.Link);
            unexpected.Src = (ID)99;
            Assert.ThrowsException<InvalidDataException>(() => receiver.Receive(dest, dest.Link, unexpected));

            void SendInput(PackageType type, int flag, int id)
            {
                owner.TcpSend(source, new DATA { Type = type, Id = id, Src = (ID)42, Des = (ID)43,
                    Md = new MOUSEDATA { dwFlags = flag, X = 123, Y = 234 } });
            }
            int slices = 0;
            for (int offset = 0; offset < data.Length; offset += Slice)
            {
                Setting.Values.MachineId = 42;
                if (offset == 0) SendInput(PackageType.Mouse, WM.WM_MOUSEMOVE, 1);
                Assert.AreEqual(offset + Slice < data.Length, writer.SendNext(source, source.Link));
                slices++;
                Setting.Values.MachineId = 43;
                if (offset == 0)
                {
                    var move = reader.Read(out _);
                    Assert.AreEqual(WM.WM_MOUSEMOVE, move.Md.dwFlags);
                    Assert.IsTrue(SpinWait.SpinUntil(() => socket.Available >= Package.PACKAGE_SIZE_EX, 5000));
                    Assert.IsTrue(reader.TakeFollowing(move).IsEmpty);
                }
                var header = reader.Read(out _);
                Assert.AreEqual(offset, header.Md.Y);
                receiver.Receive(dest, dest.Link, header);
                if (slices is 1 or 2)
                {
                    int flag = slices == 1 ? LiteLink.Ping : WM.WM_LBUTTONUP;
                    SendInput(slices == 1 ? PackageType.Hi : PackageType.Mouse, flag, slices + 1);
                    Assert.AreEqual(flag, reader.Read(out _).Md.dwFlags);
                    Assert.AreEqual(0, received.Count);
                }
            }
            Assert.AreEqual(515, slices);
            var result = received.Single();
            Assert.AreEqual(10, result.Id);
            Assert.IsFalse(result.Image);
            Assert.IsTrue(data.AsSpan().SequenceEqual(result.Bytes));
            Assert.IsFalse(writer.SendNext(source, source.Link));

            // Stop a partial copy and immediately start an image with an unaligned tail.
            Setting.Values.MachineId = 42;
            var partial = Clipboard.Published = new Clipboard.CopyData(data, false) { Id = 11 };
            var interrupted = new ClipboardInline.Sender(partial);
            Assert.IsTrue(interrupted.SendNext(source, source.Link));
            partial.Cancel();
            Assert.IsFalse(interrupted.SendNext(source, source.Link));
            var image = Clipboard.Published = new Clipboard.CopyData([1, 2, 3], true) { Id = 12 };
            Assert.IsFalse(new ClipboardInline.Sender(image).SendNext(source, source.Link));
            SendInput(PackageType.Mouse, WM.WM_LBUTTONUP, 4);
            Setting.Values.MachineId = 43;
            receiver.Receive(dest, dest.Link, reader.Read(out _));
            receiver.Receive(dest, dest.Link, reader.Read(out _));
            Assert.AreEqual(2, received.Count);
            Assert.AreEqual(12, received[^1].Id);
            Assert.IsTrue(received[^1].Image);
            CollectionAssert.AreEqual(image.Bytes, received[^1].Bytes);
            Assert.AreEqual(WM.WM_LBUTTONUP, reader.Read(out _).Md.dwFlags);

            // Exercise the production control dispatcher with a peer that
            // switched sharing off between publication and receipt.
            Setting.Values.MachineId = 42;
            var stale = Clipboard.Published = new Clipboard.CopyData([4, 5], false) { Id = 13 };
            Assert.IsFalse(new ClipboardInline.Sender(stale).SendNext(source, source.Link));
            SendInput(PackageType.Hi, LiteLink.Ping, 5);
            Setting.Values.MachineId = 43;
            Setting.Values.ShareClipboard = false;
            var disabled = reader.Read(out _);
            Assert.AreEqual(ClipboardInline.Tag, disabled.Md.dwFlags);
            Receiver.ProcessPackage(disabled, dest, reader);
            Assert.AreEqual(LiteLink.Ping, reader.Read(out _).Md.dwFlags);
        }
        finally
        {
            Clipboard.Published = original;
            Package.PackageSent = sent;
            Encryption.MyKey = key;
            Encryption.MagicNumber = magic;
            Common.RunOnLogonDesktop = logon;
            Common.RunOnScrSaverDesktop = saver;
            Setting.Values = settings;
            Directory.Delete(folder, true);
        }
    }
}
