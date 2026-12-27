// Licensed under the MIT license.
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using SocketStatus = MouseWithoutBorders.Class.SocketStatus;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class TransferProbesTests
{
    [TestMethod]
    public void CountsUniqueRoundTripsAndReportsTailsInSendingOrder()
    {
        var series = new TransferProbes.Series();
        for (int i = 1; i <= 100; ++i)
        {
            double start = 25 * i;
            int id = series.Add(start, true, 0);
            Assert.IsTrue(series.Sending(id, start + 0.5));
            series.Reply(id, false, start + i);
            series.Reply(id, false, start + 200); // Duplicate.
            if (i % 2 == 0) series.Reply(id, true, start + 2);
        }
        var v = TransferProbes.Series.Summarize(series.Copy(3000, 0), 3000, true);
        Assert.AreEqual(100, v.Sent);
        Assert.AreEqual(100, v.Replies);
        Assert.AreEqual(0, v.Missed);
        Assert.AreEqual(50d, v.Median);
        Assert.AreEqual(95d, v.P95);
        Assert.AreEqual(99d, v.P99);
        Assert.AreEqual(100d, v.Max);
        Assert.AreEqual(1d, v.Jitter);
        Assert.AreEqual(0.5, v.QueuePeak);
        Assert.AreEqual(100, v.UdpSent);
        Assert.AreEqual(50, v.UdpReplies);
        Assert.AreEqual(50, v.UdpMissed);
        Assert.AreEqual(2d, v.UdpP95);
    }

    [TestMethod]
    public void LiveWindowExcludesPendingLossAndFinalDrainExcludesPreviousStages()
    {
        var series = new TransferProbes.Series();
        int old = series.Add(0, false, 90);
        int first = series.Add(400, true, 0);
        series.Add(750, false, 3); // Dropout after UDP was available.
        int last = series.Add(975, true, 1);
        series.Reply(first, true, 405);
        var live = TransferProbes.Series.Summarize(series.Copy(1000, 600), 1000, false);
        Assert.AreEqual(3, live.Sent);
        Assert.AreEqual(2, live.Missed);
        Assert.AreEqual(1, live.UdpMissed);
        Assert.AreEqual(3d, live.QueuePeak);
        series.Reply(last, false, 1111);
        var final = TransferProbes.Series.Summarize(series.Copy(1300, 0), 1300, true);
        Assert.AreEqual(4, final.Sent);
        Assert.AreEqual(3, final.Missed);
        Assert.AreEqual(3, final.UdpSent);
        Assert.AreEqual(2, final.UdpMissed);
        Assert.AreEqual(136d, final.Max);
        series.Reset();
        series.Add(1600, false, 0);
        Assert.IsFalse(series.Sending(old, 1610));
        series.Reply(last, false, 1611);
        var fresh = TransferProbes.Series.Summarize(series.Copy(1700, 0), 1700, true);
        Assert.AreEqual(0, fresh.UdpSent);
        Assert.AreEqual(1, fresh.Missed);
        Assert.AreEqual(-1d, fresh.P95);
    }

    [TestMethod]
    public void ProbesYieldToInputAndNeverFillTheReliableQueue()
    {
        var q = new InputQueue(8);
        var probe = new DATA { Type = PackageType.Hi };
        Assert.IsTrue(q.Probe(probe));
        Assert.IsTrue(q.Probe(probe));
        Assert.IsFalse(q.Probe(probe));
        for (int i = 0; i < 6; i++)
            Assert.IsTrue(q.Push(new DATA { Type = PackageType.Keyboard, Id = i }));
        for (int i = 0; i < 8; i++)
        {
            Assert.IsTrue(q.Take(0, out var item));
            if (i >= 2) Assert.AreEqual(i - 2, item.Packet.Id);
        }
        q.Stop();
        Assert.IsFalse(q.Probe(probe));
    }

    [TestMethod]
    public void OnlyTheMatchingSessionCanEchoOnEitherPairedSocket()
    {
        using var one = new TcpSk(true, null, SocketStatus.Connected, "Peer") { MachineId = 57 };
        using var two = new TcpSk(false, null, SocketStatus.Connected, "Peer") { MachineId = 57 };
        var primary = new LiteLink(null, one, new PacketWindow(), 0);
        var alternate = new LiteLink(null, two, primary.Received, 0);
        Assert.IsFalse(TransferProbes.Datagram(primary, 42, 1, false));
        using var probes = new TransferProbes(primary, 42);
        Assert.IsTrue(TransferProbes.Datagram(alternate, 42, 1, false));
        Assert.IsFalse(TransferProbes.Datagram(alternate, 43, 1, false));
        Assert.IsFalse(TransferProbes.Datagram(primary, 42, 0, false));
        Assert.IsFalse(TransferProbes.Control(primary, new MOUSEDATA { dwFlags = LiteLink.Ping }));
        var echo = new MOUSEDATA { dwFlags = TransferProbes.Response, X = 42, Y = 1 };
        Assert.IsTrue(TransferProbes.BeforeSend(alternate, echo));
        probes.Dispose();
        Assert.IsFalse(TransferProbes.BeforeSend(alternate, echo));
        Assert.IsFalse(TransferProbes.Datagram(primary, 42, 1, false));
    }

    // Both links use the same temporary local machine ID in this process.
    // Pump only encrypted Hi frames. Never call the OS input dispatcher.
    [TestMethod, Timeout(30000)]
    public void EncryptedLoopbackMeasuresBothChannelsWithoutSendingMouseInput()
    {
        var settings = Setting.Values;
        var key = Encryption.MyKey;
        uint magic = Encryption.MagicNumber;
        int packageId = Package.PackageID;
        var sent = Package.PackageSent;
        string folder = Directory.CreateTempSubdirectory("transfer-probes-").FullName;
        try
        {
            string prefs = Path.Combine(folder, "prefs.json");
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
            using var client = new TcpClient(AddressFamily.InterNetwork);
            client.Connect((IPEndPoint)listener.LocalEndpoint);
            using var server = listener.AcceptSocket();
            client.NoDelay = server.NoDelay = true;
            client.ReceiveTimeout = server.ReceiveTimeout = 5000;
            client.SendTimeout = server.SendTimeout = 5000;
            using var a = new TcpSk(true, client.Client, SocketStatus.Connected, "B") { MachineId = 42 };
            using var b = new TcpSk(false, server, SocketStatus.Connected, "A") { MachineId = 42 };
            var owner = (SocketStuff)RuntimeHelpers.GetUninitializedObject(typeof(SocketStuff));
            typeof(SocketStuff).GetField("Hub", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(owner, new LiteHub());
            foreach (var tcp in new[] { a, b }) owner.TcpSend(tcp, new DATA { Type = PackageType.Hello, Des = (ID)42 });
            foreach (var tcp in new[] { a, b })
            {
                Assert.AreEqual(PackageType.Hello, SocketStuff.TcpReceiveData(tcp, out _).Type);
                tcp.Link = new LiteLink(owner, tcp, new PacketWindow(), 0);
            }
            static void Pump(TcpSk tcp)
            {
                if (tcp.BackingSocket.Available < Package.PACKAGE_SIZE) return;
                var data = SocketStuff.TcpReceiveData(tcp, out _);
                Assert.AreEqual(PackageType.Hi, data.Type);
                tcp.Link.Control(data);
            }
            void Until(Func<bool> condition) => Assert.IsTrue(SpinWait.SpinUntil(() =>
            {
                Pump(a);
                Pump(b);
                return condition();
            }, 7000));
            try
            {
                a.Link.Start();
                b.Link.Start();
                Until(() => a.Link.UdpReady && b.Link.UdpReady);
                using var first = new TransferProbes(a.Link, 123);
                using var second = new TransferProbes(b.Link, 123);
                first.Begin();
                Until(() => first.Snapshot() is { Replies: >= 6, UdpReplies: >= 6 });
                first.End();
                Assert.AreEqual(0, second.Snapshot().Sent);
                second.Begin();
                Until(() => second.Snapshot() is { Replies: >= 6, UdpReplies: >= 6 });
                second.End();
                foreach (var tcp in new[] { a, b })
                {
                    Assert.IsFalse(tcp.Link.SentInput);
                    Assert.AreEqual(0L, tcp.Link.UdpSent);
                    Assert.AreEqual(0L, tcp.Link.UdpReceived);
                    Assert.IsTrue(tcp.Link.UdpReady);
                }
            }
            finally { a.Link.Stop(); b.Link.Stop(); }
        }
        finally
        {
            Package.PackageSent = sent;
            Package.PackageID = packageId;
            Encryption.MyKey = key;
            Encryption.MagicNumber = magic;
            Setting.Values = settings;
            Directory.Delete(folder, true);
        }
    }
}
