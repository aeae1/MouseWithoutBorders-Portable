// Licensed under the MIT license.
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using Clipboard = MouseWithoutBorders.Core.Clipboard;
using SocketStatus = MouseWithoutBorders.Class.SocketStatus;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class PortableWireTests
{
    // Exercise the actual sender, control frames, key derivation and both
    // transports on loopback without installing global hooks or injecting input.
    [TestMethod]
    public void NegotiatedMotionKeepsTcpOrderingDuringLossAndEmergencyReturn()
    {
        var settings = Setting.Values;
        string? oldKey = Encryption.MyKey;
        uint magic = Encryption.MagicNumber;
        int oldId = Package.PackageID;
        string folder = Directory.CreateTempSubdirectory("portable-motion-").FullName;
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
            var source = new TcpSk(true, client.Client, SocketStatus.Connected, "DEST") { MachineId = 43 };
            var dest = new TcpSk(false, server, SocketStatus.Connected, "SOURCE") { MachineId = 42 };
            var owner = (SocketStuff)RuntimeHelpers.GetUninitializedObject(typeof(SocketStuff));
            typeof(SocketStuff).GetField("Hub", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(owner, new LiteHub());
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
        }
        finally
        {
            Encryption.MyKey = oldKey;
            Encryption.MagicNumber = magic;
            Package.PackageID = oldId;
            Setting.Values = settings;
            Directory.Delete(folder, true);
        }
    }

    // Compare identical in-memory prefix reads, excluding startup and disk I/O.
    // Timing is informational. Only test content and small-file allocation.
    private static void ComparePrefixReads(Type previousJournal)
    {
        var baseline = previousJournal.GetMethod("HashStream", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<Stream, long, CancellationToken, string>>();
        var lines = new List<string>();
        foreach (var (size, copies) in new[] { (1024, 128), (16 * 1024 * 1024, 2) })
        {
            using var source = new MemoryStream(new byte[size]);
            (string Hash, long Bytes, double Milliseconds) Measure(Func<Stream, long, CancellationToken, string> read)
            {
                source.Position = 0;
                string hash = read(source, size, default);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < copies; ++i)
                {
                    source.Position = 0;
                    hash = read(source, size, default);
                }
                return (hash, GC.GetAllocatedBytesForCurrentThread() - before, clock.Elapsed.TotalMilliseconds);
            }
            var old = Measure(baseline);
            var current = Measure(TransferJournal.HashStream);
            Assert.AreEqual(old.Hash, current.Hash);
            if (size == 1024) Assert.IsTrue(current.Bytes < old.Bytes / 2);
            lines.Add($"{copies} x {size} bytes, 1.2.0 allocated {old.Bytes} B in {old.Milliseconds:F2} ms, current allocated {current.Bytes} B in {current.Milliseconds:F2} ms");
        }
        var dir = Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS");
        if (!string.IsNullOrEmpty(dir))
            File.WriteAllLines(Path.Combine(dir, "..", "mwb-settings-stage-prefix.txt"), lines);
    }

    // The Windows workflow compiles the untouched release in its own folder.
    // Load it separately so both ends use their real packet/stream implementations.
    [TestMethod]
    public void ExchangeFramesWithPortable111() => ExchangeFrames("MWB_COMPAT_DLL", new Version(1, 1, 1, 0));

    [TestMethod]
    public void ExchangeFramesWithPortable120() => ExchangeFrames("MWB_COMPAT_120_DLL", new Version(1, 2, 0, 0));

    [TestMethod]
    public void ExchangeFramesWithPortable121() => ExchangeFrames("MWB_COMPAT_121_DLL", new Version(1, 2, 1, 0));

    private static void ExchangeFrames(string variable, Version version)
    {
        string? path = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrEmpty(path)) { Assert.Inconclusive($"Set {variable} to the {version} assembly."); return; }
        var context = new AssemblyLoadContext("Portable" + version, isCollectible: true);
        string? previous = Encryption.MyKey;
        uint magic = Encryption.MagicNumber;
        try
        {
            context.Resolving += (scope, name) =>
            {
                string candidate = Path.Combine(Path.GetDirectoryName(path)!, name.Name + ".dll");
                return File.Exists(candidate) ? scope.LoadFromAssemblyPath(candidate) : null;
            };
            var assembly = context.LoadFromAssemblyPath(path);
            Assert.AreEqual(version, assembly.GetName().Version);
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Static;
            Type Old(string name) => assembly.GetType("MouseWithoutBorders." + name, true)!;
            if (version == new Version(1, 2, 0, 0)) ComparePrefixReads(Old("Core.TransferJournal"));
            var crypto = Old("Core.Encryption");
            Encryption.InitEncryption();
            Encryption.MyKey = Encryption.CreateRandomKey();
            Encryption.MagicNumber = Encryption.Get24BitHash(Encryption.MyKey);
            crypto.GetMethod("InitEncryption", hidden)!.Invoke(null, null);
            crypto.GetProperty("MyKey", hidden)!.SetValue(null, Encryption.MyKey);
            crypto.GetProperty("MagicNumber", hidden)!.SetValue(null, Encryption.MagicNumber);

            using var server = new TcpListener(IPAddress.Loopback, 0);
            server.Start();
            using var client = new TcpClient(AddressFamily.InterNetwork);
            client.Connect((IPEndPoint)server.LocalEndpoint);
            using var socket = server.AcceptSocket();
            client.ReceiveTimeout = socket.ReceiveTimeout = 5000;
            client.SendTimeout = socket.SendTimeout = 5000;
            var lite = new TcpSk(true, client.Client, SocketStatus.Connected, "Portable");
            var other = Activator.CreateInstance(Old("Class.TcpSk"), false, socket,
                Enum.ToObject(Old("Class.SocketStatus"), 9), "Lite", null)!;
            var sockets = Old("Class.SocketStuff");
            var receive = sockets.GetMethod("TcpReceiveData", hidden)!;
            var write = sockets.GetMethod("TcpSend", BindingFlags.NonPublic | BindingFlags.Instance)!;
            // Only use the framing methods. Constructors would start global listeners and hooks.
            var portableWriter = RuntimeHelpers.GetUninitializedObject(sockets);
            var liteWriter = (SocketStuff)RuntimeHelpers.GetUninitializedObject(typeof(SocketStuff));
            var frames = new List<DATA>
            {
                new() { Type = PackageType.Handshake, MachineName = "LITE", Machine2 = (ID)1234 },
                new() { Type = PackageType.HandshakeAck, MachineName = "PORTABLE" },
                new() { Type = PackageType.Hi, Md = new MOUSEDATA { dwFlags = LiteLink.Ping } },
                new() { Type = PackageType.Mouse, Md = new MOUSEDATA { X = 4567, Y = 60120, dwFlags = WM.WM_MOUSEMOVE } },
                new() { Type = PackageType.Keyboard, Kd = new KEYBDDATA { wVk = 65, dwFlags = 128 } },
                new() { Type = PackageType.Clipboard, MachineName = "TEST" },
                new() { Type = PackageType.ClipboardDragDropOperation, Machine2 = (ID)654321, Machine3 = (ID)QueuedFileTransfer.Marker },
            };
            frames.AddRange(Clipboard.InlineFrames(new byte[65], false, (ID)43));
            int id = 0;
            foreach (var p in frames)
            {
                p.Id = ++id; p.Src = (ID)42; p.Des = (ID)43;
                byte[] expected = p.Bytes;
                liteWriter.TcpSend(lite, p);
                object old = receive.Invoke(null, new object[] { other, 0 })!;
                CollectionAssert.AreEqual(expected, (byte[])old.GetType().GetProperty("Bytes", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(old)!);
                write.Invoke(portableWriter, new[] { other, old });
                DATA roundTrip = SocketStuff.TcpReceiveData(lite, out _);
                CollectionAssert.AreEqual(expected, roundTrip.Bytes);
            }

            // Send a real burst through the production Lite worker to the
            // original Portable reader. Simulate a stalled writer by starting
            // the consumer only after capture finishes.
            var settings = Setting.Values;
            int oldId = Package.PackageID;
            string folder = Directory.CreateTempSubdirectory("lite-send-").FullName;
            try
            {
                string prefs = Path.Combine(folder, "test.json");
                PortableApplication.SaveInitialSettings(prefs, PortableApplication.AppModePortable);
                Setting.Values = new MouseWithoutBorders.Class.Settings(
                    new Microsoft.PowerToys.Settings.UI.Library.SettingsUtils(prefs), false);
                Setting.Values.PauseInstantSaving = true;
                Setting.Values.MachineId = 42;
                lite.MachineId = 43;
                typeof(SocketStuff).GetField("Hub", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(liteWriter, new LiteHub());
                var link = new LiteLink(liteWriter, lite, new PacketWindow(), 0);
                try
                {
                    // The older reader must parse a full batch and its partial
                    // successor before returning to the normal input stream.
                    lite.Link = link;
                    byte[] copy = new byte[6145];
                    new Random(127).NextBytes(copy);
                    int copyId = Package.PackageID;
                    SocketStuff.TcpSendInline(lite, link, copy, false);
                    foreach (var expected in Clipboard.InlineFrames(copy, false, (ID)43))
                    {
                        expected.Src = (ID)42;
                        expected.Id = unchecked(++copyId);
                        object raw = receive.Invoke(null, new object[] { other, 0 })!;
                        CollectionAssert.AreEqual(expected.Bytes, (byte[])raw.GetType()
                            .GetProperty("Bytes", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(raw)!);
                    }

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
                            var raw = receive.Invoke(null, new object[] { other, 0 })!;
                            got = new DATA((byte[])raw.GetType().GetProperty("Bytes", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(raw)!);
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
            }
            finally
            {
                Setting.Values = settings;
                Package.PackageID = oldId;
                Directory.Delete(folder, true);
            }

            // A long parent path is shortened to a file-prefixed leaf.
            // Even a leaf named "image" must remain a file on both old readers.
            var oldHeader = Old("Core.TransferHeader");
            var longHeader = TransferHeader.EncodeFile(27, @"D:\" + new string('a', 520) + @"\image");
            var oldFile = oldHeader.GetMethod("Parse", hidden)!.Invoke(null, new object[] { longHeader })!;
            var encoded = (byte[])oldHeader.GetMethod("Encode", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(oldFile, null)!;
            var file = TransferHeader.Parse(encoded);
            Assert.AreEqual(27L, file.Length);
            Assert.AreEqual(@"file\image", file.Name);
            Assert.IsFalse(file.IsClipboard);

            // Portable ignores unknown optional fields. Older replies also
            // cannot accidentally enable the sender's resume keepalives.
            using var buffer = new MemoryStream();
            TransferWire.Write(buffer, new TransferMessage { Op = "Ok", Offset = 1024, PrefixProgress = true });
            buffer.Position = 0;
            var wire = Old("Core.TransferWire");
            var reply = wire.GetMethod("Read", hidden)!.Invoke(null, new object[] { buffer })!;
            buffer.SetLength(0);
            wire.GetMethod("Write", hidden)!.Invoke(null, new[] { buffer, reply });
            buffer.Position = 0;
            var result = TransferWire.Read(buffer);
            Assert.AreEqual(1024L, result.Offset);
            Assert.AreEqual(version.Minor >= 2, result.PrefixProgress);
        }
        finally
        {
            Encryption.MyKey = previous;
            Encryption.MagicNumber = magic;
            context.Unload();
        }
    }
}
