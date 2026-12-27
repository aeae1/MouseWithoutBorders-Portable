// Licensed under the MIT license.
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class PipelineLoopbackTests
{
    [TestMethod, Timeout(45000)]
    [DataRow(0)]
    [DataRow(65537)]
    public async Task TwoFullChunksAndTailCommitOnceEvenAfterALostAcknowledgement(int prefix)
    {
        var settings = Setting.Values;
        long transferred = LinkMetrics.Bytes;
        bool logon = Common.RunOnLogonDesktop, saver = Common.RunOnScrSaverDesktop;
        var folder = Directory.CreateTempSubdirectory("mwb-pipeline-");
        try
        {
            string prefs = Path.Combine(folder.FullName, "prefs.json");
            PortableApplication.SaveInitialSettings(prefs, PortableApplication.AppModePortable);
            Setting.Values = new MouseWithoutBorders.Class.Settings(
                new Microsoft.PowerToys.Settings.UI.Library.SettingsUtils(prefs), false);
            Common.RunOnLogonDesktop = Common.RunOnScrSaverDesktop = false;
            Setting.Values.PauseInstantSaving = true;
            Setting.Values.ShareClipboard = true;
            Setting.Values.TransferFile = true;
            FileTransferRegistry.ResumeAccepting();

            byte[] bytes = RandomNumberGenerator.GetBytes(prefix + 2 * TransferWire.Chunk + 137);
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            var receiver = new TransferJob
            {
                Name = "pipeline.bin", Peer = "PEER", Folder = folder.FullName, Length = bytes.Length, Protocol = 2,
            };
            var sender = new TransferJob
            {
                Id = receiver.Id, Name = receiver.Name, Peer = receiver.Peer, Length = receiver.Length,
                Sending = true, Protocol = 2, State = "Transferring",
            };
            DurableTransfers.ConfigureForTests(Path.Combine(folder.FullName, "journal.json"), receiver);

            TransferMessage Begin(Stream output, Stream input, int expected)
            {
                TransferWire.Write(output, new TransferMessage { Op = "Begin", Id = sender.Id, Hash = hash });
                var reply = DurableTransfers.ReadReply(input);
                Assert.AreEqual(2, reply.Protocol);
                Assert.AreEqual("Ok", reply.Op, reply.Error);
                Assert.IsTrue(reply.PipelineSupported);
                Assert.AreEqual((long)expected, reply.Offset);
                Assert.AreEqual(Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0, expected))), reply.Hash);
                return reply;
            }

            if (prefix > 0)
            {
                // Leave the first receipt unread. A half-close lets the receiver
                // finish flushing this unaligned prefix before it sees EOF.
                await Exchange((output, input, _) =>
                {
                    Begin(output, input, 0);
                    var data = bytes.AsSpan(0, prefix);
                    TransferWire.Write(output, new TransferMessage
                    {
                        Op = "Chunk", Id = sender.Id, Size = prefix, Hash = Convert.ToHexString(SHA256.HashData(data)),
                    });
                    output.Write(data);
                    FileTransferEngine.WritePadding(output, prefix);
                });
                Assert.AreEqual(0L, sender.Bytes);
                Assert.AreEqual("Waiting", receiver.State);
                Assert.AreEqual((long)prefix, receiver.Bytes);
                Assert.AreEqual((long)prefix, new FileInfo(receiver.Partial).Length);
                Assert.AreEqual(0, folder.GetFiles("*.bin").Length);
            }

            await Exchange((output, input, token) =>
            {
                var reply = Begin(output, input, prefix);
                using var source = new MemoryStream(bytes, writable: false);
                source.Position = sender.Bytes = reply.Offset;
                Assert.IsTrue(DurableTransfers.SendChunks(sender, source, output, input, reply.Offset,
                    reply.PipelineSupported, token, () => { }));
                Assert.AreEqual(sender.Length, sender.Bytes);
                TransferWire.Write(output, new TransferMessage { Op = "Finish", Id = sender.Id });
                var receipt = DurableTransfers.ReadReply(input);
                Assert.AreEqual("Ok", receipt.Op, receipt.Error);
                Assert.AreEqual("Completed", receipt.State);
                Assert.AreEqual(sender.Length, receipt.Offset);
            });

            Assert.AreEqual("Completed", receiver.State);
            Assert.IsFalse(File.Exists(receiver.Partial));
            using var saved = folder.GetFiles("*.bin").Single().OpenRead();
            Assert.AreEqual(receiver.Length, saved.Length);
            Assert.AreEqual(hash, Convert.ToHexString(SHA256.HashData(saved)));
        }
        finally
        {
            DurableTransfers.ResetAfterTests();
            Setting.Values = settings;
            Common.RunOnLogonDesktop = logon;
            Common.RunOnScrSaverDesktop = saver;
            typeof(LinkMetrics).GetField("bytes", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, transferred);
            folder.Delete(true);
        }
    }

    private static async Task Exchange(Action<Stream, Stream, CancellationToken> work)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, deadline.Token);
        using var peer = await listener.AcceptTcpClientAsync(deadline.Token);
        using var close = deadline.Token.Register(() => { client.Dispose(); peer.Dispose(); });
        client.NoDelay = peer.NoDelay = true;
        client.SendBufferSize = 256 * 1024;
        client.ReceiveTimeout = client.SendTimeout = peer.ReceiveTimeout = peer.SendTimeout = 10000;
        using var forward = Aes.Create();
        using var reverse = Aes.Create();
        forward.Padding = reverse.Padding = PaddingMode.Zeros;
        var send = new CryptoStream(client.GetStream(), forward.CreateEncryptor(), CryptoStreamMode.Write, true);
        var replies = new CryptoStream(client.GetStream(), reverse.CreateDecryptor(), CryptoStreamMode.Read, true);
        var receive = new CryptoStream(peer.GetStream(), forward.CreateDecryptor(), CryptoStreamMode.Read, true);
        var output = new CryptoStream(peer.GetStream(), reverse.CreateEncryptor(), CryptoStreamMode.Write, true);
        var server = Task.Run(() => DurableTransfers.Serve("PEER", peer.Client, output, receive));
        try { work(send, replies, deadline.Token); }
        finally
        {
            try
            {
                try { client.Client?.Shutdown(SocketShutdown.Send); }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
                await server.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                client.Close();
                foreach (var stream in new[] { send, replies, receive, output })
                    try { stream.Dispose(); } catch (IOException) { } catch (ObjectDisposedException) { }
            }
        }
    }
}
