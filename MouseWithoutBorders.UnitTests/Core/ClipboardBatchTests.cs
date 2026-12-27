// Licensed under the MIT license.
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using Clipboard = MouseWithoutBorders.Core.Clipboard;
using SocketStatus = MouseWithoutBorders.Class.SocketStatus;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class ClipboardBatchTests
{
    // Count calls at the encrypted stream boundary. TCP itself can split or
    // merge writes, so the number of reads would be an unreliable assertion.
    private sealed class Counter(TcpSk session, Stream output) : MemoryStream
    {
        internal readonly List<int> Sizes = new();

        public override void Write(ReadOnlySpan<byte> bytes)
        {
            Assert.IsTrue(Monitor.IsEntered(session));
            Sizes.Add(bytes.Length);
            output.Write(bytes);
        }
    }

    [TestMethod]
    public void EncryptedBatchesPreserveFramesPaddingAndNextInput()
    {
        var settings = Setting.Values;
        var key = Encryption.MyKey;
        var magic = Encryption.MagicNumber;
        var sent = Package.PackageSent;
        int oldId = Package.PackageID;
        string folder = Directory.CreateTempSubdirectory("clipboard-batch-").FullName;
        try
        {
            string prefs = Path.Combine(folder, "test.json");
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
            using var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true, SendTimeout = 5000 };
            client.Connect((IPEndPoint)listener.LocalEndpoint);
            using var socket = listener.AcceptSocket();
            socket.ReceiveTimeout = 5000;
            socket.ReceiveBufferSize = 128 * 1024;
            using var source = new TcpSk(true, client.Client, SocketStatus.Connected, "DEST") { MachineId = 43 };
            using var dest = new TcpSk(false, socket, SocketStatus.Connected, "SOURCE") { MachineId = 42 };
            var writer = (SocketStuff)RuntimeHelpers.GetUninitializedObject(typeof(SocketStuff));
            var link = new LiteLink(writer, source, new PacketWindow(), 0);
            using var encrypted = source.EncryptedStream;
            var counter = new Counter(source, encrypted);
            typeof(TcpSk).GetField("encryptedStream", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(source, counter);

            // An unattached or closed link cannot send even a single frame.
            SocketStuff.TcpSendInline(source, link, [1], false);
            source.Link = link;
            source.Status = SocketStatus.ForceClosed;
            SocketStuff.TcpSendInline(source, link, [2], false);
            Assert.AreEqual(0, counter.Sizes.Count);
            source.Status = SocketStatus.Connected;

            int id = Package.PackageID = 100;
            void Check(int length, bool image, params int[] sizes)
            {
                byte[] payload = new byte[length];
                new Random(length).NextBytes(payload);
                payload[^1] = 0xA5;
                counter.Sizes.Clear();
                SocketStuff.TcpSendInline(source, link, payload, image);
                CollectionAssert.AreEqual(sizes, counter.Sizes);
                foreach (var frame in Clipboard.InlineFrames(payload, image, (ID)43))
                {
                    frame.Id = ++id;
                    frame.Src = (ID)42;
                    CollectionAssert.AreEqual(frame.Bytes, SocketStuff.TcpReceiveData(dest, out _).Bytes);
                }
            }

            Check(1, false, 128);
            Check(3072, true, 4160);
            Check(6096, false, 8192); // End marker fills the batch exactly.
            Check(6097, false, 8192, 64);
            Check(16384, false, 8192, 8192, 5568);
            Assert.AreEqual(id, Package.PackageID);
            var up = new DATA { Type = PackageType.Mouse, Src = (ID)42, Des = (ID)43,
                Md = new MOUSEDATA { dwFlags = WM.WM_LBUTTONUP } };
            writer.TcpSend(source, up);
            CollectionAssert.AreEqual(up.Bytes, SocketStuff.TcpReceiveData(dest, out _).Bytes);
        }
        finally
        {
            Package.PackageID = oldId;
            Package.PackageSent = sent;
            Encryption.MyKey = key;
            Encryption.MagicNumber = magic;
            Setting.Values = settings;
            Directory.Delete(folder, true);
        }
    }
}
