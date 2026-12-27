// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class FilePacingTests
{
    private const int Slice = 65536;
    private static void Add(ProbeHistory history, double now, double latency = 5)
    {
        int id = history.Begin(now - latency);
        Assert.IsTrue(history.Reply(id, now, out _));
    }

    [TestMethod]
    public void RealHeartbeatCadenceCanGrowWithoutLabTrafficAndIsBounded()
    {
        var tcp = new ProbeHistory(3200);
        var udp = new ProbeHistory(750);
        var rate = new FilePacing();
        for (int now = 0; now <= 12000; now += 50)
        {
            if (now % 450 == 0) Add(tcp, now);
            if (now % 300 == 0) Add(udp, now);
            rate.Reserve(now, Slice, 0, tcp, udp);
            Assert.IsTrue(rate.Rate is >= 8 and <= 15.625);
        }
        Assert.AreEqual(15.625, rate.Rate);
        rate.Idle();
        Assert.AreEqual(12001d, rate.Reserve(12001, Slice, 0, tcp, udp));
        Assert.AreEqual(8d, rate.Rate);
    }

    [TestMethod]
    public void SingleOutlierHalvesOnceAndGoodTrafficRecovers()
    {
        var tcp = new ProbeHistory(3200);
        var rate = new FilePacing();
        Add(tcp, 100);
        rate.Reserve(100, Slice, 0, tcp, null);
        Add(tcp, 1000, 720);
        rate.Reserve(1000, Slice, 0, tcp, null);
        Assert.AreEqual(4d, rate.Rate);
        for (int n = 1; n <= 16; n++)
        {
            var now = 1000 + n * 500;
            Add(tcp, now);
            rate.Reserve(now, Slice, 0, tcp, null);
            if (n < 3) Assert.AreEqual(4d, rate.Rate);
        }
        Assert.IsTrue(rate.Rate > 8);
    }

    [TestMethod]
    public void StaleRepliesCannotDriveGrowthAndSlowWindowsReduceRate()
    {
        var tcp = new ProbeHistory(3200);
        var rate = new FilePacing();
        Add(tcp, 0);
        rate.Reserve(0, Slice, 0, tcp, null);
        for (int now = 500; now <= 2500; now += 500)
        {
            Add(tcp, now, 28);
            rate.Reserve(now, Slice, 0, tcp, null);
        }
        Assert.IsTrue(rate.Rate < 8);
        for (int now = 3000; now <= 10000; now += 500)
            rate.Reserve(now, Slice, 0, tcp, null);
        Assert.IsTrue(rate.Rate is >= 2 and <= 5);
        Assert.AreEqual(13000d, rate.Reserve(13000, Slice, 0, null, null));
        Assert.IsTrue(rate.Rate <= 5);
    }

    [TestMethod]
    public void IgnoreOneMissingUdpReplyButReactToRepeatedLoss()
    {
        var tcp = new ProbeHistory(3200);
        var udp = new ProbeHistory(750);
        var rate = new FilePacing();
        udp.Begin(0);
        Assert.AreEqual(0, udp.Feedback(750, 250).Misses);
        Assert.AreEqual(1, udp.Feedback(751, 251).Misses);
        for (int now = 1000; now <= 4500; now += 500)
        {
            Add(tcp, now);
            if (now % 1000 == 0) Add(udp, now);
            if (now >= 2000) udp.Begin(now);
            rate.Reserve(now, Slice, 0, tcp, udp);
            if (now < 3000) Assert.IsTrue(rate.Rate >= 8);
        }
        Assert.IsTrue(rate.Rate < 10);
        udp.Reset();
        Assert.AreEqual(default(ProbeHistory.Load), udp.Feedback(5100, 4600));
    }

    [TestMethod]
    public void BlockedUdpCannotHoldBackHealthyTcp()
    {
        var tcp = new ProbeHistory(3200);
        var udp = new ProbeHistory(750);
        var rate = new FilePacing();
        for (int now = 0; now <= 12000; now += 50)
        {
            if (now % 450 == 0) Add(tcp, now);
            if (now % 300 == 0) udp.Begin(now);
            rate.Reserve(now, Slice, 0, tcp, udp);
        }
        Assert.IsTrue(udp.Feedback(12000, 11500).Misses >= 2);
        Assert.AreEqual(15.625, rate.Rate);
    }

    [TestMethod]
    public void BriefIdleKeepsRecentBackoffButLongIdleStartsFresh()
    {
        var tcp = new ProbeHistory(3200);
        var rate = new FilePacing();
        Add(tcp, 1000, 110);
        rate.Reserve(1000, Slice, 0, tcp, null);
        Assert.AreEqual(4d, rate.Rate);
        rate.Idle();
        Assert.AreEqual(1300d, rate.Reserve(1300, Slice, 0, tcp, null));
        Assert.AreEqual(4d, rate.Rate);
        rate.Idle();
        Add(tcp, 3000);
        Assert.AreEqual(3000d, rate.Reserve(3000, Slice, 0, tcp, null));
        Assert.AreEqual(8d, rate.Rate);
    }

    [TestMethod]
    public void ChargeBytesOnceForOverlappingSendersAndAvoidBurstsAfterStalls()
    {
        var tcp = new ProbeHistory(3200);
        Add(tcp, 100);
        var rate = new FilePacing();
        Assert.AreEqual(100d, rate.Reserve(100, Slice / 2, 0, tcp, null));
        Assert.AreEqual(103.90625, rate.Reserve(100, Slice, 0, tcp, null));
        Assert.AreEqual(111.71875, rate.Reserve(100, Slice, 0, tcp, null));
        Assert.AreEqual(490d, rate.Reserve(490, Slice, 0, tcp, null));
        Assert.IsTrue(rate.Reserve(490, Slice, 0, tcp, null) > 493);
        var shared = new TransferPacing.Budget();
        Assert.AreEqual(100.25, shared.SharedDeadline(Slice, 100.25));
        Assert.AreEqual(104.25, shared.SharedDeadline(Slice / 2, 100.25));
        Assert.AreEqual(106.25, shared.SharedDeadline(Slice, 100.25));
    }

    [TestMethod]
    public void QueueEmergencyLimitsNextSliceEvenBeforeNextReview()
    {
        var tcp = new ProbeHistory(3200);
        Add(tcp, 0);
        var rate = new FilePacing();
        rate.Reserve(0, Slice, 0, tcp, null);
        double slot = rate.Reserve(1, Slice, 100, tcp, null);
        Assert.AreEqual(slot + 100, rate.Reserve(2, Slice, 0, tcp, null));
        Add(tcp, 500);
        rate.Reserve(500, Slice, 0, tcp, null);
        Assert.AreEqual(4d, rate.Rate);
    }

    [TestMethod]
    public void HistoryWrapAndMissingProbesDoNotManufactureFreshReplies()
    {
        var probes = new ProbeHistory(750);
        for (int i = 1; i <= 600; i++) Add(probes, i * 300);
        var load = probes.Feedback(180000, 179500);
        Assert.AreEqual(5, load.Replies);
        Assert.AreEqual(5d, load.NewPeak);
        Assert.IsTrue(load.Fresh && !load.Slow);
        Assert.IsFalse(probes.Feedback(180001, 180000).Fresh);
        Assert.AreEqual(default(ProbeHistory.Load), probes.Feedback(250000, 249500));
    }
}
