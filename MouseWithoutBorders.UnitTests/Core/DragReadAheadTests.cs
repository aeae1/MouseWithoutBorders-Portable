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
        var settings = Setting.Values;
        // The production receive path also updates transfer pacing. Restore
        // the session so the next test does not inherit a simulated busy user.
        const System.Reflection.BindingFlags counters = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var activity = typeof(LinkMetrics).GetField("lastInput", counters)!;
        var before = activity.GetValue(null);
        long mouseBefore = LinkMetrics.Mouse;
        string folder = Directory.CreateTempSubdirectory("drag-backlog-").FullName;
        try
        {
            var prefs = Path.Combine(folder, "prefs.json");
            PortableApplication.SaveInitialSettings(prefs, PortableApplication.AppModePortable);
            Setting.Values = new MouseWithoutBorders.Class.Settings(
                new Microsoft.PowerToys.Settings.UI.Library.SettingsUtils(prefs), false);
            Setting.Values.PauseInstantSaving = true;
            Setting.Values.MachineId = 43;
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
            typeof(SocketStuff).GetField("Hub", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!.SetValue(writer, new LiteHub());
            var reader = new TcpDragReader(dest);
            var window = new PacketWindow();
            var delivered = new List<DATA>();
            var releases = new List<int>();
            // Exercise the production read, duplicate and ordering paths without
            // injecting global mouse input on the hosted desktop.
            void Deliver(DATA packet, TcpSk stream)
            {
                delivered.Add(packet);
                if (InputQueue.Move(packet)) System.Threading.Thread.Sleep(2);
            }
            void Release(MOUSEDATA mouse) => releases.Add(mouse.dwFlags);
            dest.Link = new LiteLink(writer, dest, window, 0, Deliver, Release);
            void Dispatch() => Receiver.ProcessPackage(reader.Read(out _), dest, reader);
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
            Dispatch();
            Assert.AreEqual(WM.WM_LBUTTONDOWN, delivered.Single().Md.dwFlags);

            // A remaining 32 bytes could be just half of an extended packet.
            Mouse(WM.WM_MOUSEMOVE, 1);
            Mouse(WM.WM_MOUSEMOVE, 2);
            WaitForBytes(2 * Package.PACKAGE_SIZE);
            var first = reader.Read(out int bytes);
            Assert.AreEqual((int)Package.PACKAGE_SIZE, bytes);
            Assert.AreEqual(1, first.Md.X);
            Assert.IsTrue(reader.TakeFollowing(first).IsEmpty);
            Assert.AreEqual((int)Package.PACKAGE_SIZE, socket.Available);
            Receiver.ProcessPackage(first, dest, reader);
            Assert.AreEqual(1, delivered[^1].Md.X);

            // Pause the consumer until a full backlog, release, ping and extended frame are queued.
            const int last = 522;
            for (int x = 3; x <= last; x++) Mouse(WM.WM_MOUSEMOVE, x);
            Mouse(WM.WM_LBUTTONUP, last);
            Send(new DATA { Type = PackageType.Hi, Md = new MOUSEDATA { dwFlags = LiteLink.Ping, X = 91 } });
            Send(new DATA { Type = PackageType.Hello, MachineName = "AFTER-DRAG" });
            WaitForBytes((last - 1 + 2) * Package.PACKAGE_SIZE + Package.PACKAGE_SIZE_EX);

            for (int batch = 1; batch <= 9; batch++)
            {
                Dispatch();
                Assert.AreEqual(Math.Min(last, 1 + batch * TcpDragReader.MaxBatch), delivered[^1].Md.X);
                Assert.AreEqual(delivered[^1].Md.X + 1, delivered[^1].Id);
            }
            Assert.AreEqual(11, delivered.Count, "Down, the initial move and nine straight batches.");
            Assert.AreEqual(512L, window.DragCombined);
            Dispatch();
            Assert.AreEqual(WM.WM_LBUTTONUP, delivered[^1].Md.dwFlags);
            Assert.AreEqual(last, delivered[^1].Md.X);
            Assert.IsFalse(window.Held.LeftDown);
            var ping = reader.Read(out _);
            Assert.AreEqual(PackageType.Hi, ping.Type);
            Assert.AreEqual(LiteLink.Ping, ping.Md.dwFlags);
            Assert.AreEqual(91, ping.Md.X);
            var hello = reader.Read(out _);
            Assert.AreEqual(PackageType.Hello, hello.Type);
            Assert.AreEqual("AFTER-DRAG", hello.MachineName);

            // A tiny initial move, a threshold crossing and an immediate return.
            delivered.Clear();
            Mouse(WM.WM_LBUTTONDOWN, 0);
            foreach (int x in new[] { 1, 32, 2048, 8192, 2048, 32, 1 }) Mouse(WM.WM_MOUSEMOVE, x);
            Mouse(WM.WM_MOUSEWHEEL, 1);
            Mouse(WM.WM_RBUTTONDOWN, 1);
            foreach (int x in new[] { 10, 20, 30, 40, 50 }) Mouse(WM.WM_MOUSEMOVE, x);
            Mouse(WM.WM_RBUTTONUP, 50);
            WaitForBytes(16 * Package.PACKAGE_SIZE);
            for (int i = 0; i < 11; i++) Dispatch();
            CollectionAssert.AreEqual(new[] { 0, 1, 8192, 1, 1, 1, 10, 20, 30, 40, 50, 50 },
                delivered.Select(d => d.Md.X).ToArray());
            Assert.AreEqual(WM.WM_MOUSEWHEEL, delivered[4].Md.dwFlags);
            Assert.AreEqual(WM.WM_RBUTTONDOWN, delivered[5].Md.dwFlags);
            Assert.AreEqual(WM.WM_RBUTTONUP, delivered[^1].Md.dwFlags);
            Assert.IsTrue(window.Held.LeftOnly);

            // Take over on the second socket. Closing the old socket must not
            // release this drag; closing the current one releases exactly once.
            using var standby = new TcpSk(true, null, SocketStatus.Connected, "SOURCE") { MachineId = 42 };
            standby.Link = new LiteLink(writer, standby, window, 0, Deliver, Release);
            standby.Link.Receive(Move(++id));
            Assert.IsTrue(window.CanCombineDrag(standby));
            dest.Link.Stop();
            Assert.AreEqual(0, releases.Count);
            Assert.IsTrue(window.Held.LeftDown);
            standby.Link.Stop();
            standby.Link.Stop();
            CollectionAssert.AreEqual(new[] { WM.WM_LBUTTONUP }, releases);
            Assert.IsFalse(window.Held.LeftDown);
            Assert.IsFalse(window.LastDragPosition.HasValue);
        }
        finally
        {
            Encryption.MyKey = oldKey;
            Encryption.MagicNumber = magic;
            Package.PackageSent = sent;
            activity.SetValue(null, before);
            typeof(LinkMetrics).GetField("mouse", counters)!.SetValue(null, mouseBefore);
            Setting.Values = settings;
            Directory.Delete(folder, true);
        }
    }

    private static DATA Move(int id, int flag = WM.WM_MOUSEMOVE) => new()
    {
        Id = id, Type = PackageType.Mouse, Src = (ID)42, Des = (ID)43,
        Md = new MOUSEDATA { X = 100, Y = 200, dwFlags = flag },
    };

    [TestMethod]
    public void FineSamplesSurviveAndLargeBatchesKeepTurnsAndExtremaInOrder()
    {
        static DATA At(int id, int x, int y)
        {
            var point = Move(id);
            point.Md.X = x;
            point.Md.Y = y;
            return point;
        }
        var origin = At(0, 0, 0).Md;
        var fine = new[] { At(1, 1, 0), At(2, 2, 0), At(3, 3, 0) };
        Assert.AreEqual(3, TcpDragReader.KeepPath(origin, fine));

        // The largest cross product here exceeds Int32.MaxValue.
        var elbow = new[] { At(1, 0, 2), At(2, 0, 65535), At(3, 1, 65535), At(4, 65535, 65535) };
        Assert.AreEqual(2, TcpDragReader.KeepPath(origin, elbow));
        Assert.AreEqual(2, elbow[0].Id);
        Assert.AreEqual(4, elbow[1].Id);

        var cross = new[] { At(1, 0, 32768), At(2, 65535, 32768), At(3, 32768, 0),
            At(4, 32768, 65535), At(5, 500, 400), At(6, 32768, 32768) };
        int kept = TcpDragReader.KeepPath(At(0, 32768, 32768).Md, cross);
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 6 }, cross.Take(kept).Select(p => p.Id).ToArray());
    }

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
        window.LastDragPosition = Move(2).Md;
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
        Assert.IsTrue(window.Accept(17, false));
        var result = window.AcceptDrag(Move(10), [Move(11), Move(12), Move(13), Move(14), Move(15), Move(16), Move(17)]);
        Assert.AreEqual(1, result.Length);
        Assert.AreEqual(16, result[0].Id);
        Assert.AreEqual(4L, window.DragCombined);
        Assert.IsFalse(window.Accept(11, false));
        Assert.IsTrue(window.AcceptDrag(Move(12), [Move(13), Move(14)]).IsEmpty);
        Assert.IsTrue(window.Accept(18, true));
    }
}
