// Licensed under the MIT license.
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class TransferPacingIntegrationTests
{
    private const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;
    private static readonly FieldInfo LastInput = typeof(LinkMetrics).GetField("lastInput", PrivateStatic)!;
    private readonly object? previousInput = LastInput.GetValue(null);
    private readonly long previousBytes = LinkMetrics.Bytes;

    [TestCleanup]
    public void RestoreMetrics()
    {
        LastInput.SetValue(null, previousInput);
        typeof(LinkMetrics).GetField("bytes", PrivateStatic)!.SetValue(null, previousBytes);
    }

    [TestMethod]
    public void FullAndPartialChunksPreservePayloadPaddingAndFollowingMessage()
    {
        byte[] payload = new byte[TransferWire.Chunk + 64 * 1024 + 13];
        new Random(42).NextBytes(payload);
        using var file = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);

        for (int offset = 0; offset < payload.Length; offset += TransferWire.Chunk)
        {
            int size = Math.Min(TransferWire.Chunk, payload.Length - offset);
            TransferWire.Write(file, new TransferMessage { Op = "Chunk", Offset = offset, Size = size });
            LinkMetrics.Input(PackageType.Keyboard);
            TransferPacing.Write(file, payload.AsSpan(offset, size), CancellationToken.None, "PEER");
            FileTransferEngine.WritePadding(file, size);
        }
        TransferWire.Write(file, new TransferMessage { Op = "Finish" });
        Assert.AreEqual((long)payload.Length, LinkMetrics.Bytes - previousBytes);

        file.Position = 0;
        byte[] received = new byte[payload.Length];
        foreach (int offset in new[] { 0, TransferWire.Chunk })
        {
            var chunk = TransferWire.Read(file);
            Assert.AreEqual("Chunk", chunk.Op);
            Assert.AreEqual((long)offset, chunk.Offset);
            Assert.AreEqual(Math.Min(TransferWire.Chunk, payload.Length - offset), chunk.Size);
            file.ReadExactly(received.AsSpan(offset, chunk.Size));
            FileTransferEngine.ReadPadding(file, chunk.Size);
        }
        Assert.IsTrue(payload.AsSpan().SequenceEqual(received));
        Assert.AreEqual("Finish", TransferWire.Read(file).Op);
        Assert.AreEqual(file.Length, file.Position);
    }

    [TestMethod]
    public async Task BusyLoopbackReusesEachFileSenderAcrossAcknowledgedChunks()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, stop.Token);
        using var server = await listener.AcceptTcpClientAsync(stop.Token);
        // Closing both sockets also interrupts synchronous frame reads on timeout.
        using var close = stop.Token.Register(() => { client.Dispose(); server.Dispose(); });

        var chunks = Enumerable.Range(0, 4).Select(i => new byte[128 * 1024 + i]).ToArray();
        var random = new Random(44);
        foreach (byte[] chunk in chunks) random.NextBytes(chunk);

        void Exchange(TcpClient endpoint, bool sendFirst)
        {
            endpoint.NoDelay = true;
            using var stream = endpoint.GetStream();
            using var sender = new TransferPacing.FileSender(sendFirst ? "SERVER" : "CLIENT");
            long sent = 0, received = 0;
            for (int i = 0; i < chunks.Length; i++)
            {
                byte[] chunk = chunks[i];
                if (sendFirst == (i % 2 == 0))
                {
                    TransferWire.Write(stream, new TransferMessage { Op = "Chunk", Offset = sent, Size = chunk.Length });
                    LinkMetrics.Input(PackageType.Keyboard);
                    sender.Write(stream, chunk, stop.Token);
                    FileTransferEngine.WritePadding(stream, chunk.Length);
                    sent += chunk.Length;
                    var ack = TransferWire.Read(stream);
                    Assert.AreEqual("Ok", ack.Op);
                    Assert.AreEqual(sent, ack.Offset);
                }
                else
                {
                    var header = TransferWire.Read(stream);
                    Assert.AreEqual("Chunk", header.Op);
                    Assert.AreEqual(received, header.Offset);
                    Assert.AreEqual(chunk.Length, header.Size);
                    byte[] bytes = new byte[header.Size];
                    stream.ReadExactly(bytes);
                    FileTransferEngine.ReadPadding(stream, bytes.Length);
                    Assert.IsTrue(chunk.AsSpan().SequenceEqual(bytes));
                    received += bytes.Length;
                    TransferWire.Write(stream, new TransferMessage { Op = "Ok", Offset = received });
                }
            }
        }

        await Task.WhenAll(Task.Run(() => Exchange(client, true)), Task.Run(() => Exchange(server, false)))
            .WaitAsync(TimeSpan.FromSeconds(20));
        Assert.AreEqual(chunks.Sum(chunk => (long)chunk.Length), LinkMetrics.Bytes - previousBytes);
    }

    [TestMethod]
    public void CancellationAfterFirstSliceStopsBeforeWritingOrCountingAnother()
    {
        byte[] payload = new byte[TransferWire.Chunk];
        new Random(43).NextBytes(payload);
        using var stop = new CancellationTokenSource();
        using var output = new CancelAfterWrite(stop);
        LinkMetrics.Input(PackageType.Keyboard);
        var error = Assert.ThrowsException<OperationCanceledException>(() =>
            TransferPacing.Write(output, payload, stop.Token, "PEER"));

        Assert.AreEqual(stop.Token, error.CancellationToken);
        Assert.IsTrue(output.Length > 0 && output.Length < payload.Length);
        Assert.AreEqual(output.Length, LinkMetrics.Bytes - previousBytes);
        Assert.IsTrue(payload.AsSpan(0, (int)output.Length).SequenceEqual(output.ToArray()));
    }

    private sealed class CancelAfterWrite(CancellationTokenSource stop) : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Assert.IsFalse(stop.IsCancellationRequested, "Another slice was written after cancellation.");
            base.Write(buffer);
            stop.Cancel();
        }
    }
}
