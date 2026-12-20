// Licensed under the MIT license.
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class NetworkRecoveryTests
{
    private static DATA Checkpoint(int id, int flags = WM.WM_MOUSEMOVE) =>
        new() { Id = id, Type = PackageType.Mouse, Md = new MOUSEDATA { X = 40, Y = 70, dwFlags = flags } };

    [TestMethod]
    public async Task UiCanStopInputBeforeQueuedCursorHideRuns()
    {
        var state = new CursorHideRequest();
        var input = new PacketWindow();
        var queued = new List<Action>();
        int releases = 0, hides = 0;
        var owner = new object();
        await Task.Run(() =>
        {
            lock (input.Gate)
            {
                input.Held.Track(Checkpoint(12, WM.WM_LBUTTONDOWN), owner);
                for (int i = 0; i < 1000; i++) state.Post(queued.Add, () => hides++);
            }
        }).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(1, queued.Count);

        // Simulate reconnect before the main window can run the posted callback.
        lock (input.Gate)
        {
            for (int i = 0; i < 2; i++)
                if (input.Held.OwnedBy(owner)) input.Held.Release(_ => Assert.Fail(), _ => releases++);
        }
        Assert.AreEqual(1, releases);
        state.Visible = true; // New switch. The stale request must not hide it.
        state.Post(queued.Add, () => hides++);
        queued[0]();
        Assert.AreEqual(0, hides);
        queued[1]();
        Assert.AreEqual(1, hides);
    }

    [TestMethod]
    public async Task OneSidedProbeLossStillAllowsNegotiatedIncomingPositions()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var server = await listener.AcceptSocketAsync();
        byte[] a = RandomNumberGenerator.GetBytes(32), b = RandomNumberGenerator.GetBytes(32);
        var received = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var source = new LiteMotion(client.Client, a, b, (_, _) => { });
        using var target = new LiteMotion(server, b, a, (_, point) => received.TrySetResult(point.X));
        source.Configure(target.Port);
        target.Configure(source.Port);

        // Only the source probes. The target has no outbound echo and must
        // stay on TCP for sending, while still accepting authenticated motion.
        for (int i = 0; i < 100 && !source.Ready; i++) { source.Tick(); await Task.Delay(30); }
        Assert.IsTrue(source.Ready);
        Assert.IsFalse(target.Ready);
        Assert.IsTrue(target.CanReceive);
        Assert.IsFalse(target.Move(42, new MOUSEDATA { X = 127 }));
        Assert.IsTrue(source.Move(42, new MOUSEDATA { X = 431 }));
        Assert.AreEqual(431, await received.Task.WaitAsync(TimeSpan.FromSeconds(3)));
        target.Configure(0);
        Assert.IsFalse(target.CanReceive);
        Assert.IsFalse(target.Ready);
    }

    [TestMethod]
    public void EarlyMotionWaitsForMatchingCheckpointAndKeepsOnlyFreshestPosition()
    {
        var order = new MotionOrder();
        var tcp = new object();
        Assert.IsTrue(order.Position(tcp, 0, default, 0));
        Assert.IsFalse(order.Checkpoint(tcp, Checkpoint(10), 1, out _));
        Assert.IsFalse(order.Position(tcp, 11, new MOUSEDATA { X = 111 }, 2));
        Assert.IsFalse(order.Position(tcp, 11, new MOUSEDATA { X = 112 }, 3));
        Assert.IsTrue(order.Checkpoint(tcp, Checkpoint(11), 21, out var point));
        Assert.AreEqual(112, point.X);
        Assert.AreEqual(1L, order.Recovered);
        Assert.AreEqual(1L, order.Skipped);
        Assert.IsFalse(order.Position(tcp, 10, default, 22)); // Behind.
        Assert.IsFalse(order.Position(tcp, 12, default, 23));
        Assert.IsFalse(order.Checkpoint(tcp, Checkpoint(12), 144, out _)); // Expired.
        Assert.AreEqual(3L, order.Skipped);
        Assert.IsTrue(order.Position(tcp, 12, default, 145));
    }

    [TestMethod]
    public void EarlyMotionNeverCrossesClickKeyOrStreamChange()
    {
        var order = new MotionOrder();
        var tcp = new object();
        Assert.IsFalse(order.Position(tcp, 12, default, 0));
        Assert.IsFalse(order.Checkpoint(tcp, Checkpoint(11, WM.WM_LBUTTONDOWN), 1, out _));
        Assert.IsFalse(order.Checkpoint(tcp, Checkpoint(12), 2, out _));
        Assert.IsFalse(order.Position(tcp, 14, default, 3));
        Assert.IsFalse(order.Checkpoint(tcp, new DATA { Type = PackageType.Keyboard, Id = 13 }, 4, out _));
        Assert.IsFalse(order.Checkpoint(tcp, Checkpoint(14), 5, out _));
        Assert.IsFalse(order.Position(tcp, 15, default, 6));
        Assert.IsFalse(order.Checkpoint(new object(), Checkpoint(15), 7, out _));
        Assert.IsFalse(order.Position(tcp, 15, default, 8));
        Assert.AreEqual(0L, order.Recovered);
    }

    [TestMethod]
    public void RetryOnlyTheMissingPeerWithBackoffAndCancelOnReconnect()
    {
        var retries = new PeerRetries();
        retries.Lost("Laptop", 0);
        retries.Lost("LAPTOP", 100);
        retries.Lost("Studio", 2500);
        Assert.AreEqual(0, retries.Due(999).Length);
        CollectionAssert.AreEqual(new[] { "Laptop" }, retries.Due(1500));
        Assert.AreEqual(0, retries.Due(3499).Length);
        retries.Forget("studio");
        CollectionAssert.AreEqual(new[] { "Laptop" }, retries.Due(4000));
        Assert.AreEqual(0, retries.Due(7999).Length);
        retries.Forget("laptop");
        Assert.AreEqual(0, retries.Due(90000).Length);
        retries.Lost("Laptop", 100000);
        for (int i = 1; i <= 8; i++) Assert.AreEqual(1, retries.Due(100000 + i * 61000).Length);
        Assert.AreEqual(0, retries.Due(1000000).Length);
    }

    [TestMethod]
    public void NetworkRemembersBriefStallsLossAndFallbackForTheNextUiSample()
    {
        var peak = new QueuePeaks();
        peak.Record(1000, 102);
        peak.Record(1100, 2);
        Assert.AreEqual(102, peak.Read(60500));
        Assert.AreEqual(0, peak.Read(61000));
        Assert.AreEqual("Variable", FrmMatrix.ConnectionQuality(3, 4, 0, 102, 5, 0, false));
        Assert.AreEqual("Variable", FrmMatrix.ConnectionQuality(3, 4, 0, 4, 125, 0, false));
        Assert.AreEqual("Variable", FrmMatrix.ConnectionQuality(3, 4, 0, 4, 5, 8, false));
        Assert.AreEqual("Variable", FrmMatrix.ConnectionQuality(3, 4, 0, 4, 5, 0, true));
        Assert.AreEqual("Good", FrmMatrix.ConnectionQuality(3, 4, 0, 4, 5, null, false));
        Assert.AreEqual("Slow", FrmMatrix.ConnectionQuality(80, 4, 0, 4, 5, 0, false));
        Assert.AreEqual("TCP 1 s ago", FrmMatrix.LastMovement(-1000, 2100));
        Assert.AreEqual("UDP now", FrmMatrix.LastMovement(2000, 2100));
    }
}
