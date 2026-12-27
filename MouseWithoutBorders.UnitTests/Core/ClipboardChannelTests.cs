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
public sealed class ClipboardChannelTests
{
    [TestMethod, Timeout(45000)]
    public void EncryptedCopiesReuseReconnectAndSupportOneShotWithoutReplayingALostReceipt()
    {
        var prior = Clipboard.Published;
        var key = Encryption.MyKey;
        bool share = Setting.Values.ShareClipboard;
        bool logon = Common.RunOnLogonDesktop, saver = Common.RunOnScrSaverDesktop;
        long transferred = LinkMetrics.Bytes;
        try
        {
            Encryption.InitEncryption();
            Encryption.MyKey = Encryption.CreateRandomKey();
            Common.RunOnLogonDesktop = Common.RunOnScrSaverDesktop = false;
            Setting.Values.ShareClipboard = true;
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            using var tcp = new TcpSk(true, null!, SocketStatus.Connected, "Peer") { MachineId = 43 };
            var owner = (SocketStuff)RuntimeHelpers.GetUninitializedObject(typeof(SocketStuff));
            var link = new LiteLink(owner, tcp, new PacketWindow(), 0);
            var readers = new List<Task>();
            var delivered = new List<int>();

            // Replace only connection establishment. Use the product encryptors,
            // sender, paced writes, receiver and receipts on a real socket.
            ClipboardChannel.Connection Connect(LiteLink _, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
                client.Connect((IPEndPoint)listener.LocalEndpoint);
                var server = listener.AcceptSocket();
                client.SendTimeout = client.ReceiveTimeout = server.SendTimeout = server.ReceiveTimeout = 10000;
                server.NoDelay = true;
                int index = readers.Count;
                readers.Add(Task.Run(() =>
                {
                    using var socket = server;
                    using var output = Encryption.GetEncryptedStream(new NetworkStream(socket));
                    using var input = Encryption.GetDecryptedStream(new NetworkStream(socket));
                    // Close the first connection after three acknowledgments to
                    // force a stale-socket recovery before the fourth payload.
                    for (int i = 0; i < (index == 0 ? 3 : 1); i++)
                    {
                        bool again = ClipboardChannel.ReceiveOne(input, output,
                            id => Clipboard.Published?.Id == id, (id, bytes, image, route, ms) =>
                            {
                                Assert.IsFalse(image);
                                Assert.IsTrue(ms >= 0);
                                Assert.AreEqual(id == 5 ? "Background" : "Persistent", route);
                                Assert.IsTrue(bytes.AsSpan().SequenceEqual(Clipboard.Published!.Bytes));
                                lock (delivered) delivered.Add(id);
                            });
                        Assert.AreEqual(index != 2, again);
                    }
                }));
                return new ClipboardChannel.Connection(client,
                    Encryption.GetEncryptedStream(new NetworkStream(client.Client)),
                    Encryption.GetDecryptedStream(new NetworkStream(client.Client)));
            }

            using var channel = new ClipboardChannel(Connect);
            void Send(int id, int length, bool reuse = true)
            {
                var bytes = new byte[length];
                new Random(id).NextBytes(bytes);
                var copy = Clipboard.Published = new Clipboard.CopyData(bytes, false) { Id = id };
                channel.Send(link, copy, reuse);
            }
            Assert.ThrowsException<OperationCanceledException>(() => Send(1, 17));
            Assert.AreEqual(0, readers.Count, "An older peer must not receive a stream handshake.");
            link.Control(new DATA { Type = PackageType.Hi, Src = (ID)43, Des = Common.MachineID,
                Md = new MOUSEDATA { dwFlags = LiteLink.Ping, WheelDelta = ClipboardProtocol.Enabled } });
            Send(1, 17);
            Send(2, 8 * 1024 * 1024 + 13);
            Send(3, 64 * 1024);
            Assert.AreEqual(1, readers.Count);
            readers[0].GetAwaiter().GetResult();
            Send(4, 1);
            Send(5, 65, reuse: false);
            Assert.AreEqual(3, readers.Count);
            Task.WaitAll(readers.ToArray());
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5 }, delivered);

            // READY followed by EOF means an ambiguous completion. Never
            // attempt another upload, even if the original payload is current.
            int attempts = 0;
            using var lost = new ClipboardChannel((_, _) =>
            {
                attempts++;
                return new ClipboardChannel.Connection(new TcpClient(), new MemoryStream(), new MemoryStream(Record(5, 3)));
            });
            Assert.ThrowsException<EndOfStreamException>(() => lost.Send(link, Clipboard.Published!, true));
            Assert.AreEqual(1, attempts);
        }
        finally
        {
            Clipboard.Published = prior;
            Encryption.MyKey = key;
            Setting.Values.ShareClipboard = share;
            Common.RunOnLogonDesktop = logon;
            Common.RunOnScrSaverDesktop = saver;
            typeof(LinkMetrics).GetField("bytes", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, transferred);
        }
    }

    private static byte[] Record(int id, byte op)
    {
        byte[] bytes = new byte[32];
        "MWBCLIP1"u8.CopyTo(bytes);
        BitConverter.GetBytes(id).CopyTo(bytes, 8);
        bytes[12] = op;
        return bytes;
    }

    // TCP may deliver arbitrary short reads between pauses. Simulate that
    // view of the stream, including closure partway through a large item.
    private sealed class Fragmented(byte[] frame) : MemoryStream(frame, writable: false)
    {
        private int calls;
        private int Fragment(int size)
        {
            if (++calls % 211 == 0) System.Threading.Thread.Sleep(3);
            return Math.Min(size, 1 + calls * 173 % 1400);
        }

        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Fragment(count));
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Fragment(buffer.Length)]);
    }

    [TestMethod]
    public void FragmentedReadsSurvivePausesAndClosedStreamDoesNotCommit()
    {
        var bytes = new byte[1_000_001];
        new Random(42).NextBytes(bytes);
        byte[] frame = [.. Record(42, 2), .. new TransferHeader(bytes.Length, "text").Encode(), .. bytes, .. new byte[31]];
        int deliveries = 0;
        void Deliver(int id, byte[] data, bool image, string route, double ms)
        {
            Assert.AreEqual(42, id);
            Assert.IsFalse(image);
            CollectionAssert.AreEqual(bytes, data);
            deliveries++;
        }
        using var broken = new Fragmented(frame[..^12345]);
        using var replies = new MemoryStream();
        Assert.ThrowsException<EndOfStreamException>(() => ClipboardChannel.ReceiveOne(broken, replies, _ => true, Deliver));
        Assert.AreEqual(0, deliveries);
        CollectionAssert.AreEqual(Record(42, 3), replies.ToArray());
        using var complete = new Fragmented(frame);
        Assert.IsTrue(ClipboardChannel.ReceiveOne(complete, replies, _ => true, Deliver));
        Assert.AreEqual(1, deliveries);
        Assert.AreEqual(complete.Length, complete.Position);
    }

    [TestMethod]
    public void NeverDeliverFilesInvalidLengthsDamagedPaddingOrSupersededBytes()
    {
        static bool Receive(byte[] payload, Func<int, bool>? expected = null)
        {
            using var input = new MemoryStream(payload);
            return ClipboardChannel.ReceiveOne(input, Stream.Null, expected ?? (_ => true),
                (_, _, _, _, _) => Assert.Fail("An incomplete or invalid message reached the clipboard."));
        }

        byte[] request = Record(42, 2);
        Assert.IsFalse(Receive(request, _ => false));
        Assert.ThrowsException<InvalidDataException>(() => Receive(Record(0, 1)));
        Assert.ThrowsException<InvalidDataException>(() => Receive(Record(42, 3)));
        foreach (var header in new[]
        {
            new TransferHeader(1, "data.txt"), new TransferHeader(0, "text"),
            new TransferHeader(68 * 1024 * 1024 + 1, "text"), new TransferHeader(50 * 1024 * 1024 + 1, "image"),
        })
            Assert.ThrowsException<InvalidDataException>(() => Receive([.. request, .. header.Encode()]));

        byte[] frame = [.. request, .. new TransferHeader(1, "text").Encode(), 42, .. new byte[31]];
        int checks = 0;
        Assert.IsFalse(Receive(frame, _ => ++checks < 3));
        Assert.ThrowsException<EndOfStreamException>(() => Receive(frame[..^1]));
        frame[^1] = 1;
        Assert.ThrowsException<InvalidDataException>(() => Receive(frame));
        Assert.ThrowsException<InvalidDataException>(() => ClipboardChannel.Begin(
            Stream.Null, new MemoryStream(Record(43, 3)), 42, true));
    }
}
