// Licensed under the MIT license.
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using Clipboard = MouseWithoutBorders.Core.Clipboard;
using SocketStatus = MouseWithoutBorders.Class.SocketStatus;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class PortableWireTests
{
    // Use real encrypted streams without starting the global listeners or hooks.
    internal static void WithLoopback(Action<SocketStuff, TcpSk, TcpSk, Socket> check)
    {
        var settings = Setting.Values;
        string? oldKey = Encryption.MyKey;
        uint magic = Encryption.MagicNumber;
        int oldId = Package.PackageID;
        var sent = Package.PackageSent;
        string folder = Directory.CreateTempSubdirectory("portable-wire-").FullName;
        try
        {
            var prefs = Path.Combine(folder, "prefs.json");
            PortableApplication.SaveInitialSettings(prefs, PortableApplication.AppModePortable);
            Setting.Values = new MouseWithoutBorders.Class.Settings(
                new Microsoft.PowerToys.Settings.UI.Library.SettingsUtils(prefs), false);
            Setting.Values.PauseInstantSaving = true;
            Setting.Values.MachineId = 42;
            Encryption.InitEncryption();
            Encryption.MyKey = Encryption.CreateRandomKey();
            Encryption.MagicNumber = Encryption.Get24BitHash(Encryption.MyKey);
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            using var client = new TcpClient();
            client.Connect((IPEndPoint)listener.LocalEndpoint);
            using var server = listener.AcceptSocket();
            client.NoDelay = server.NoDelay = true;
            client.ReceiveTimeout = server.ReceiveTimeout = 5000;
            client.SendTimeout = server.SendTimeout = 5000;
            using var source = new TcpSk(true, client.Client, SocketStatus.Connected, "DEST") { MachineId = 43 };
            using var dest = new TcpSk(false, server, SocketStatus.Connected, "SOURCE") { MachineId = 42 };
            var owner = (SocketStuff)RuntimeHelpers.GetUninitializedObject(typeof(SocketStuff));
            typeof(SocketStuff).GetField("Hub", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(owner, new LiteHub());
            check(owner, source, dest, server);
        }
        finally
        {
            Encryption.MyKey = oldKey;
            Encryption.MagicNumber = magic;
            Package.PackageID = oldId;
            Package.PackageSent = sent;
            Setting.Values = settings;
            Directory.Delete(folder, true);
        }
    }

    [TestMethod]
    [DataRow(2, (int)VK.LCONTROL, 1)]
    [DataRow(3, (int)VK.RSHIFT, 2)]
    public void HeldBeforeHandoffAndReleaseReachThePeerOverTheExistingInputStream(int mode, int key, int mask) =>
        WithLoopback((owner, source, dest, server) =>
        {
            var previous = MachineStuff.desMachineID;
            const BindingFlags fields = BindingFlags.NonPublic;
            var keys = (InputHook.EdgeModifierKeys)typeof(InputHook).GetField("edgeKeys", fields | BindingFlags.Static)!.GetValue(null)!;
            var link = new LiteLink(owner, source, new PacketWindow(), 0);
            typeof(LiteHub).GetField("active", fields | BindingFlags.Instance)!.SetValue(owner.Hub, new[] { link });
            try
            {
                Setting.Values.EasyMouse = mode;
                MachineStuff.desMachineID = (ID)43;
                keys.Set((VK)key, true);
                owner.TcpSend(dest, new DATA { Type = PackageType.Hi, Des = (ID)42, Src = (ID)43, Md = EdgeAccess.Announcement });
                link.Control(SocketStuff.TcpReceiveData(source, out _));
                Assert.IsTrue(link.EdgeKeysCapable);
                link.Start();
                var received = new PeerEdgeKeys();
                bool announced = false;
                DATA ReadInput()
                {
                    for (int i = 0; i < 16; ++i)
                    {
                        var frame = SocketStuff.TcpReceiveData(dest, out _);
                        if (frame.Type != PackageType.Hi) return frame;
                        if (frame.Md.dwFlags != EdgeAccess.KeysTag) continue;
                        if (frame.Md.X == -1) announced = true;
                        else
                        {
                            Assert.IsTrue(announced);
                            Assert.AreEqual((ID)42, frame.Src);
                            Assert.AreEqual((ID)43, frame.Des);
                            received.Update(dest, frame.Md, Environment.TickCount64);
                        }
                    }
                    throw new IOException("No input followed the edge updates.");
                }
                Assert.IsTrue(link.Post(new DATA { Des = (ID)43, Type = PackageType.Mouse,
                    Md = new MOUSEDATA { X = 500, Y = 500, dwFlags = WM.WM_MOUSEMOVE } }));
                Assert.AreEqual(PackageType.Mouse, ReadInput().Type, "Never replay a held key to turn the glow on.");
                Assert.IsTrue(received.Allows(mode, Environment.TickCount64));
                Assert.AreEqual(mask, keys.Mask);
                keys.Set((VK)key, false);
                Assert.IsTrue(link.Post(new DATA { Des = (ID)43, Type = PackageType.Keyboard,
                    Kd = new KEYBDDATA { wVk = key, dwFlags = (int)WM.LLKHF.UP } }));
                Assert.AreEqual(PackageType.Keyboard, ReadInput().Type);
                Assert.IsFalse(received.Allows(mode, Environment.TickCount64));
                Assert.IsFalse(received.Allows(mode, Environment.TickCount64, relative: true));
                link.PostModeNotice(EdgeAccess.Notice(EdgeOptions.Default.Edit(Guid.NewGuid(), 123, activation: mode)));
                Assert.IsTrue(link.Post(new DATA { Des = (ID)43, Type = PackageType.Mouse,
                    Md = new MOUSEDATA { X = 510, Y = 510, dwFlags = WM.WM_MOUSEMOVE } }));
                for (int i = 0; i < 12; ++i)
                {
                    var frame = SocketStuff.TcpReceiveData(dest, out _);
                    Assert.AreEqual(PackageType.Hi, frame.Type, "Mode notice fell behind a later motion.");
                    if (frame.Md.dwFlags != EdgeAccess.EditTag) continue;
                    Assert.AreEqual(mode, frame.Md.WheelDelta);
                    Assert.AreEqual(123, frame.Md.X);
                    Assert.AreEqual(PackageType.Mouse, ReadInput().Type);
                    return;
                }
                Assert.Fail("No fast mode notification.");
            }
            finally
            {
                link.Stop();
                keys.Reset();
                MachineStuff.desMachineID = previous;
            }
        });

    [TestMethod]
    public void NegotiatedMotionKeepsTcpOrderingDuringLossAndEmergencyReturn() =>
        WithLoopback((owner, source, dest, server) =>
        {
            owner.TcpSend(source, new DATA { Type = PackageType.Hello, Src = (ID)42, Des = (ID)43 });
            owner.TcpSend(dest, new DATA { Type = PackageType.Hello, Src = (ID)43, Des = (ID)42 });
            Assert.AreEqual(PackageType.Hello, SocketStuff.TcpReceiveData(source, out _).Type);
            Assert.AreEqual(PackageType.Hello, SocketStuff.TcpReceiveData(dest, out _).Type);
            var link = new LiteLink(owner, source, new PacketWindow(), 0);
            using var position = new ManualResetEventSlim(false);
            using var remote = new LiteMotion(server, dest.OutboundSeed, dest.InboundSeed,
                (_, m) => { if (m.X == 721) position.Set(); });
            void Respond(int command, int token, int port)
            {
                owner.TcpSend(dest, new DATA { Type = PackageType.Hi, Src = (ID)43, Des = (ID)42,
                    Md = new MOUSEDATA { dwFlags = command, X = token, Y = port } });
                link.Control(SocketStuff.TcpReceiveData(source, out _));
            }
            DATA Read()
            {
                for (int i = 0; i < 12; ++i)
                {
                    var frame = SocketStuff.TcpReceiveData(dest, out _);
                    if (frame.Type != PackageType.Hi) return frame;
                    if (frame.Md.dwFlags == LiteLink.Ping) Respond(LiteLink.Pong, frame.Md.X, 0);
                }
                throw new IOException("No input received");
            }
            void PostMouse(int x, int flags) => Assert.IsTrue(link.Post(new DATA { Des = (ID)43,
                Type = PackageType.Mouse, Md = new MOUSEDATA { dwFlags = flags, X = x, Y = 431 } }));
            try
            {
                link.Start();
                var ping = SocketStuff.TcpReceiveData(dest, out _);
                Assert.AreEqual(LiteLink.Ping, ping.Md.dwFlags);
                Assert.AreEqual(0, ping.Md.Y);
                Respond(LiteLink.Pong, ping.Md.X, 0);
                Respond(LiteLink.Ping, 92, remote.Port);
                for (int i = 0; i < 6 && remote.RemotePort == 0; i++)
                {
                    var pulse = SocketStuff.TcpReceiveData(dest, out _);
                    if (pulse.Md.dwFlags != LiteLink.Ping) continue;
                    Respond(LiteLink.Pong, pulse.Md.X, 0);
                    if (pulse.Md.Y > 0) remote.Configure(pulse.Md.Y);
                }
                for (int i = 0; i < 90 && !(link.UdpReady && remote.Ready); i++)
                {
                    remote.Tick();
                    System.Threading.Thread.Sleep(30);
                }
                Assert.IsTrue(link.UdpReady && remote.Ready);
                PostMouse(721, WM.WM_MOUSEMOVE);
                Assert.IsTrue(position.Wait(1500), "No negotiated UDP movement");
                PostMouse(721, WM.WM_LBUTTONDOWN);
                Assert.AreEqual(721, Read().Md.X);
                Assert.AreEqual(WM.WM_LBUTTONDOWN, Read().Md.dwFlags);
                PostMouse(792, WM.WM_MOUSEMOVE);
                Assert.AreEqual(792, Read().Md.X);
                Assert.AreEqual(1L, link.UdpSent, "A drag must stay on TCP");
                var alternate = new LiteLink(owner, source, link.Received, 0);
                Assert.AreEqual(1L, alternate.UdpSent);
                Interlocked.Increment(ref alternate.Received.UdpReceived);
                Assert.AreEqual(1L, link.UdpReceived, "Show traffic on both sockets for this peer.");
                Assert.IsTrue(link.Post(new DATA { Type = PackageType.Keyboard, Des = (ID)43, Kd = new KEYBDDATA { wVk = 65 } }));
                Assert.AreEqual(PackageType.Keyboard, Read().Type);
                link.CancelInput(null);
                Assert.AreEqual(WM.WM_LBUTTONUP, Read().Md.dwFlags);
                Assert.AreEqual((int)WM.LLKHF.UP, Read().Kd.dwFlags & (int)WM.LLKHF.UP);
                Assert.AreEqual(PackageType.HideMouse, Read().Type);
                remote.Dispose();
                System.Threading.Thread.Sleep(1150);
                Assert.IsFalse(link.UdpReady);
                PostMouse(949, WM.WM_MOUSEMOVE);
                Assert.AreEqual(949, Read().Md.X);
                Assert.AreEqual(1L, link.UdpSent);
            }
            finally { link.Stop(); }
        });

    [TestMethod]
    public void EncryptedFramesPreserveKnownLayoutsInBothDirections() =>
        WithLoopback((owner, source, dest, server) =>
        {
            void Exchange(DATA frame, byte[] expected)
            {
                CollectionAssert.AreEqual(expected, frame.Bytes);
                Assert.AreEqual(expected.Length, owner.TcpSend(source, frame));
                var received = SocketStuff.TcpReceiveData(dest, out _);
                CollectionAssert.AreEqual(expected, received.Bytes);
                Assert.AreEqual(expected.Length, owner.TcpSend(dest, received));
                CollectionAssert.AreEqual(expected, SocketStuff.TcpReceiveData(source, out _).Bytes);
            }

            // Fixed little-endian fixtures catch layout changes even when the
            // same code is used at both ends. Headers are type, ID, source,
            // destination. A name occupies another 32 space-padded ASCII bytes.
            Exchange(new DATA { Type = PackageType.Mouse, Id = 1, Src = (ID)42, Des = (ID)43,
                Md = new MOUSEDATA { X = 4567, Y = 60120, dwFlags = WM.WM_MOUSEMOVE } },
                Convert.FromHexString("7b000000010000002a0000002b000000d7110000d8ea00000000000000020000"));
            Exchange(new DATA { Type = PackageType.Keyboard, Id = 2, Src = (ID)42, Des = (ID)43,
                Kd = new KEYBDDATA { wVk = 65, dwFlags = (int)WM.LLKHF.UP } },
                Convert.FromHexString("7a000000020000002a0000002b00000000000000000000004100000080000000"));
            Exchange(new DATA { Type = PackageType.Handshake, Id = 3, Src = (ID)42, Des = (ID)43,
                MachineName = "LITE", Machine2 = (ID)1234 },
                [.. Convert.FromHexString("7e000000030000002a0000002b00000000000000d20400000000000000000000"),
                 .. Encoding.ASCII.GetBytes("LITE".PadRight(32))]);
            Exchange(new DATA { Type = PackageType.ClipboardDragDropOperation, Id = 4, Src = (ID)42, Des = (ID)43,
                Machine2 = (ID)654321, Machine3 = (ID)QueuedFileTransfer.Marker },
                Convert.FromHexString("4b000000040000002a0000002b00000000000000f1fb09003442574d00000000"));

            var frames = new List<DATA>
            {
                new() { Type = PackageType.HandshakeAck, MachineName = "PORTABLE" },
                new() { Type = PackageType.Hi, Md = new MOUSEDATA { dwFlags = LiteLink.Ping } },
                new() { Type = PackageType.Clipboard, MachineName = "TEST" },
            };
            frames.AddRange(Clipboard.InlineFrames(new byte[65], false, (ID)43));
            int id = 4;
            foreach (var frame in frames)
            {
                frame.Id = ++id;
                frame.Src = (ID)42;
                frame.Des = (ID)43;
                Exchange(frame, frame.Bytes);
            }
        });

    [TestMethod]
    public void ClipboardBatchThenStalledSenderPreservesClickAndDragOrder() =>
        WithLoopback((owner, source, dest, server) =>
        {
            var link = new LiteLink(owner, source, new PacketWindow(), 0);
            source.Link = link;
            try
            {
                // 128 full 48-byte payloads, one trailing byte, then the end marker.
                byte[] copy = new byte[6145];
                new Random(127).NextBytes(copy);
                int copyId = Package.PackageID;
                SocketStuff.TcpSendInline(source, link, copy, false);
                for (int offset = 0; offset < copy.Length; offset += 48)
                {
                    var frame = SocketStuff.TcpReceiveData(dest, out _);
                    Assert.AreEqual(PackageType.ClipboardText, frame.Type);
                    Assert.AreEqual((ID)42, frame.Src);
                    Assert.AreEqual((ID)43, frame.Des);
                    Assert.AreEqual(unchecked(++copyId), frame.Id);
                    byte[] payload = new byte[48];
                    Array.Copy(copy, offset, payload, 0, Math.Min(48, copy.Length - offset));
                    CollectionAssert.AreEqual(payload, frame.Bytes[16..]);
                }
                var end = SocketStuff.TcpReceiveData(dest, out _);
                Assert.AreEqual(PackageType.ClipboardDataEnd, end.Type);
                Assert.AreEqual(unchecked(++copyId), end.Id);
                Assert.AreEqual((ID)42, end.Src);
                Assert.AreEqual((ID)43, end.Des);
                CollectionAssert.AreEqual(new byte[48], end.Bytes[16..]);

                // Start the sender only after capture has finished.
                var p = new DATA { Type = PackageType.Mouse, Des = (ID)43, Md = new MOUSEDATA { dwFlags = WM.WM_MOUSEMOVE } };
                for (int i = 0; i < 5000; ++i) { p.Md.X = i; Assert.IsTrue(link.Post(p)); }
                p.Md.dwFlags = WM.WM_LBUTTONDOWN;
                Assert.IsTrue(link.Post(p));
                p.Md.X = 8000;
                p.Md.dwFlags = WM.WM_MOUSEMOVE;
                Assert.IsTrue(link.Post(p));
                p.Md.dwFlags = WM.WM_LBUTTONUP;
                Assert.IsTrue(link.Post(p));
                Assert.AreEqual(4999L, link.Combined);
                link.Start();
                int last = 0, reads = 0;
                foreach (var (flag, x) in new[] { (WM.WM_MOUSEMOVE, 4999), (WM.WM_LBUTTONDOWN, 4999), (WM.WM_MOUSEMOVE, 8000), (WM.WM_LBUTTONUP, 8000) })
                {
                    DATA got;
                    do
                    {
                        Assert.IsTrue(++reads <= 12, "Sender sent only control traffic.");
                        got = SocketStuff.TcpReceiveData(dest, out _);
                    } while (got.Type == PackageType.Hi);
                    Assert.AreEqual(PackageType.Mouse, got.Type);
                    Assert.AreEqual(flag, got.Md.dwFlags);
                    Assert.AreEqual(x, got.Md.X);
                    Assert.AreEqual((ID)42, got.Src);
                    if (last != 0) Assert.AreEqual(unchecked(last + 1), got.Id);
                    last = got.Id;
                }
            }
            finally { link.Stop(); }
        });

    [TestMethod]
    public void PrefixHashesMatchSha256AndBoundSmallFileAllocations()
    {
        foreach (var (size, copies) in new[] { (1024, 128), (16 * 1024 * 1024, 2) })
        {
            byte[] data = new byte[size + 1];
            new Random(127).NextBytes(data);
            string expected = Convert.ToHexString(SHA256.HashData(data.AsSpan(0, size)));
            using var source = new MemoryStream(data);
            // Warm the buffer pool and exclude setup from the allocation check.
            Assert.AreEqual(expected, TransferJournal.HashStream(source, size, default));
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < copies; ++i)
            {
                source.Position = 0;
                if (TransferJournal.HashStream(source, size, default) != expected)
                    Assert.Fail($"Hash mismatch for {size} bytes on pass {i}.");
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.AreEqual((long)size, source.Position);
            // Allow runtime overhead but catch reintroducing a large buffer per read.
            if (size == 1024) Assert.IsTrue(allocated < 512 * 1024, $"Allocated {allocated} bytes for 128 small prefixes.");
        }
    }

    [TestMethod]
    public void LongImageFileNameKeepsAFileHeader()
    {
        byte[] encoded = TransferHeader.EncodeFile(27, @"D:\" + new string('a', 520) + @"\image");
        var expected = new byte[1024];
        Encoding.Unicode.GetBytes(@"27*file\image").CopyTo(expected, 0);
        CollectionAssert.AreEqual(expected, encoded);
        var file = TransferHeader.Parse(expected);
        Assert.AreEqual(27L, file.Length);
        Assert.AreEqual(@"file\image", file.Name);
        Assert.IsFalse(file.IsClipboard);
        CollectionAssert.AreEqual(expected, file.Encode());
    }

    [TestMethod]
    public void TransferRepliesRequireExplicitFeatureFlags()
    {
        using var buffer = new MemoryStream();
        TransferWire.WriteEncoded(buffer, """{"Protocol":2,"Op":"Ok","Offset":1024,"UnknownField":true}"""u8.ToArray());
        TransferWire.Write(buffer, new TransferMessage { Op = "Ok", Offset = 2048, PrefixProgress = true });
        buffer.Position = 0;
        var plain = TransferWire.Read(buffer);
        Assert.AreEqual(1024L, plain.Offset);
        Assert.IsFalse(plain.PrefixProgress);
        Assert.IsFalse(plain.PipelineSupported);
        var progress = TransferWire.Read(buffer);
        Assert.AreEqual(2048L, progress.Offset);
        Assert.IsTrue(progress.PrefixProgress);
        Assert.IsFalse(progress.PipelineSupported);
        Assert.AreEqual(buffer.Length, buffer.Position);
    }
}
