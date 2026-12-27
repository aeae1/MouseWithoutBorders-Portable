// Licensed under the MIT license.
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using SocketStatus = MouseWithoutBorders.Class.SocketStatus;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class DragReadAheadTests
{
    [TestMethod]
    public void EncryptedDragBacklogDrainsInBoundedBatchesWithoutLosingReleaseOrControlFrames()
    {
        var oldKey = Encryption.MyKey;
        var magic = Encryption.MagicNumber;
        var sent = Package.PackageSent;
        try
        {
            Encryption.InitEncryption();
            Encryption.MyKey = Encryption.CreateRandomKey();
            Encryption.MagicNumber = Encryption.Get24BitHash(Encryption.MyKey);
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            using var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true, SendTimeout = 5000 };
            client.Connect((IPEndPoint)listener.LocalEndpoint);
            using var socket = listener.AcceptSocket();
            socket.ReceiveTimeout = 5000;
            socket.ReceiveBufferSize = 128 * 1024;
            using var source = new TcpSk(true, client.Client, SocketStatus.Connected, "DEST") { MachineId = 43 };
            using var dest = new TcpSk(false, socket, SocketStatus.Connected, "SOURCE") { MachineId = 42 };
            var writer = (SocketStuff)RuntimeHelpers.GetUninitializedObject(typeof(SocketStuff));
            var reader = new TcpDragReader(dest);
            int id = 0;
            void Send(DATA frame)
            {
                frame.Id = ++id;
                frame.Src = (ID)42;
                frame.Des = (ID)43;
                writer.TcpSend(source, frame);
            }
            void Mouse(int flags, int x) => Send(new DATA { Type = PackageType.Mouse,
                Md = new MOUSEDATA { dwFlags = flags, X = x, Y = 123 } });
            void WaitForBytes(int count) =>
                Assert.IsTrue(SpinWait.SpinUntil(() => socket.Available >= count, 5000), "Loopback preload timed out.");

            Mouse(WM.WM_LBUTTONDOWN, 0);
            Assert.AreEqual(WM.WM_LBUTTONDOWN, reader.Read(out _).Md.dwFlags);

            // A remaining 32 bytes could be just half of an extended packet.
            Mouse(WM.WM_MOUSEMOVE, 1);
            Mouse(WM.WM_MOUSEMOVE, 2);
            WaitForBytes(2 * Package.PACKAGE_SIZE);
            var first = reader.Read(out int bytes);
            Assert.AreEqual((int)Package.PACKAGE_SIZE, bytes);
            Assert.AreEqual(1, first.Md.X);
            Assert.IsTrue(reader.TakeFollowing(first).IsEmpty);
            Assert.AreEqual((int)Package.PACKAGE_SIZE, socket.Available);

            // Pause the consumer until a full backlog, release, ping and extended frame are queued.
            const int last = 522;
            for (int x = 3; x <= last; x++) Mouse(WM.WM_MOUSEMOVE, x);
            Mouse(WM.WM_LBUTTONUP, last);
            Send(new DATA { Type = PackageType.Hi, Md = new MOUSEDATA { dwFlags = LiteLink.Ping, X = 91 } });
            Send(new DATA { Type = PackageType.Hello, MachineName = "AFTER-DRAG" });
            WaitForBytes((last - 1 + 2) * Package.PACKAGE_SIZE + Package.PACKAGE_SIZE_EX);

            var window = new PacketWindow();
            int expected = 2, batches = 0;
            void CheckMove(DATA move)
            {
                Assert.IsTrue(InputQueue.Move(move));
                Assert.AreEqual(expected + 1, move.Id);
                Assert.AreEqual(expected++, move.Md.X);
            }
            while (expected <= last)
            {
                first = reader.Read(out _);
                CheckMove(first);
                var more = reader.TakeFollowing(first);
                Assert.IsTrue(more.Length <= 63);
                foreach (var move in more) CheckMove(move);
                var newest = window.AcceptLatest(first, more);
                Assert.AreEqual(expected - 1, newest.Md.X);
                // Simulate a busy desktop without injecting global input.
                System.Threading.Thread.Sleep(2);
                batches++;
            }
            Assert.AreEqual(9, batches, "521 queued moves should require only nine injection calls.");
            Assert.AreEqual(512L, window.DragCombined);
            var release = reader.Read(out _);
            Assert.AreEqual(WM.WM_LBUTTONUP, release.Md.dwFlags);
            Assert.AreEqual(last, release.Md.X);
            var ping = reader.Read(out _);
            Assert.AreEqual(PackageType.Hi, ping.Type);
            Assert.AreEqual(LiteLink.Ping, ping.Md.dwFlags);
            Assert.AreEqual(91, ping.Md.X);
            var hello = reader.Read(out _);
            Assert.AreEqual(PackageType.Hello, hello.Type);
            Assert.AreEqual("AFTER-DRAG", hello.MachineName);
        }
        finally
        {
            Encryption.MyKey = oldKey;
            Encryption.MagicNumber = magic;
            Package.PackageSent = sent;
        }
    }

    private static DATA Move(int id, int flag = WM.WM_MOUSEMOVE) => new()
    {
        Id = id, Type = PackageType.Mouse, Src = (ID)42, Des = (ID)43,
        Md = new MOUSEDATA { X = 100, Y = 200, dwFlags = flag },
    };

    [TestMethod]
    public void DragBatchStopsAtEveryNonMoveRouteChangeAndRelativeDelta()
    {
        var first = Move(10);
        Assert.IsTrue(TcpDragReader.CanFollow(first, Move(11)));
        foreach (int flag in new[] { WM.WM_LBUTTONDOWN, WM.WM_LBUTTONUP, WM.WM_RBUTTONDOWN,
            WM.WM_MBUTTONUP, WM.WM_XBUTTONUP, WM.WM_MOUSEWHEEL, WM.WM_MOUSEHWHEEL })
            Assert.IsFalse(TcpDragReader.CanFollow(first, Move(11, flag)));
        foreach (var type in new[] { PackageType.Keyboard, PackageType.Hi, PackageType.ClipboardText,
            PackageType.HideMouse, PackageType.ExplorerDragDrop, PackageType.NextMachine, PackageType.ByeBye })
        {
            var next = Move(11);
            next.Type = type;
            Assert.IsFalse(TcpDragReader.CanFollow(first, next));
        }
        var other = Move(11);
        other.Src = (ID)90;
        Assert.IsFalse(TcpDragReader.CanFollow(first, other));
        other = Move(11);
        other.Des = ID.ALL;
        Assert.IsFalse(TcpDragReader.CanFollow(first, other));
        other = Move(11);
        other.Md.X = -100001;
        Assert.IsFalse(TcpDragReader.CanFollow(first, other));
        Assert.IsFalse(TcpDragReader.CanFollow(first, Move(10)));
        Assert.IsFalse(TcpDragReader.CanFollow(first, Move(9)));
        Assert.IsTrue(TcpDragReader.CanFollow(Move(int.MaxValue), Move(int.MinValue)));
    }

    [TestMethod]
    public void OnlyAnEstablishedLeftDragOnTheOwningStreamCanCombine()
    {
        var window = new PacketWindow();
        var stream = new object();
        window.Held.Track(Move(1, WM.WM_LBUTTONDOWN), stream);
        Assert.IsFalse(window.CanCombineDrag(stream));
        window.DragMoved = true;
        Assert.IsTrue(window.CanCombineDrag(stream));
        Assert.IsFalse(window.CanCombineDrag(new object()));
        window.Held.Track(Move(2, WM.WM_LBUTTONUP), stream);
        Assert.IsFalse(window.CanCombineDrag(stream));
        window.Held.Track(Move(3, WM.WM_RBUTTONDOWN), stream);
        Assert.IsFalse(window.CanCombineDrag(stream));
        window.Held.Clear();
        Assert.IsFalse(window.CanCombineDrag(stream));
    }

    [TestMethod]
    public void SharedDuplicateWindowKeepsNewestAcceptedPositionAndCountsOnlySupersededMoves()
    {
        var window = new PacketWindow();
        Assert.IsTrue(window.Accept(10, true));
        Assert.IsTrue(window.Accept(14, false));
        var result = window.AcceptLatest(Move(10), [Move(11), Move(12), Move(13), Move(14)]);
        Assert.AreEqual(13, result.Id);
        Assert.AreEqual(2L, window.DragCombined);
        Assert.IsFalse(window.Accept(11, false));
        Assert.IsNull(window.AcceptLatest(Move(12), [Move(13), Move(14)]));
        Assert.IsTrue(window.Accept(15, true));
    }
}
