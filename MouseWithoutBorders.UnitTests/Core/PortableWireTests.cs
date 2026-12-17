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
    // The Windows workflow compiles the untouched release in its own folder.
    // Load it separately so both ends use their real packet/stream implementations.
    [TestMethod]
    public void ExchangeFramesWithPortable111()
    {
        string? path = Environment.GetEnvironmentVariable("MWB_COMPAT_DLL");
        if (string.IsNullOrEmpty(path)) { Assert.Inconclusive("Set MWB_COMPAT_DLL to the 1.1.1 assembly."); return; }
        var context = new AssemblyLoadContext("Portable111", isCollectible: true);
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
            Assert.AreEqual(new Version(1, 1, 1, 0), assembly.GetName().Version);
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Static;
            Type Old(string name) => assembly.GetType("MouseWithoutBorders." + name, true)!;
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
            Assert.IsFalse(result.PrefixProgress);
        }
        finally
        {
            Encryption.MyKey = previous;
            Encryption.MagicNumber = magic;
            context.Unload();
        }
    }
}
