// Licensed under the MIT license.
using System.Reflection;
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
            Assert.IsTrue(rate.Rate is >= 16 and <= 64);
            if (now == 0) Assert.AreEqual(16d, rate.Rate);
            if (now == 1000) Assert.AreEqual(20d, rate.Rate);
        }
        Assert.AreEqual(64d, rate.Rate);
        rate.Idle();
        Assert.AreEqual(12001d, rate.Reserve(12001, Slice, 0, tcp, udp));
        Assert.AreEqual(16d, rate.Rate);
    }

    [TestMethod, DoNotParallelize]
    public void FileSlotsReopenBeforeClipboardPacingEnds()
    {
        var input = typeof(LinkMetrics).GetField("lastInput", BindingFlags.NonPublic | BindingFlags.Static)!;
        object? previous = input.GetValue(null);
        try
        {
            LinkMetrics.Input(PackageType.Keyboard);
            Assert.AreEqual(1, TransferPacing.Slots);
            Assert.IsTrue(LinkMetrics.FileBusyRemaining is > 0 and <= 350);
            input.SetValue(null, Environment.TickCount64 - 350);
            Assert.IsFalse(LinkMetrics.FileBusy);
            Assert.AreEqual(4, TransferPacing.Slots);
            Assert.IsTrue(LinkMetrics.Busy);
            input.SetValue(null, Environment.TickCount64 - 650);
            Assert.IsFalse(LinkMetrics.Busy);
        }
        finally { input.SetValue(null, previous); }
    }

    [TestMethod]
    public void SustainedPressureNeedsMoreThan25MillisecondsAboveBaseline()
    {
        var tcp = new ProbeHistory(3200);
        Add(tcp, 0, 8);
        Add(tcp, 500, 33);
        Add(tcp, 1000, 33);
        Assert.IsFalse(tcp.Feedback(1000, 500).Slow);
        Add(tcp, 1500, 34);
        Assert.IsFalse(tcp.Feedback(1500, 1000).Slow);
        Add(tcp, 2000, 34);
        Assert.IsTrue(tcp.Feedback(2000, 1500).Slow);
    }

    [TestMethod]
    public void IsolatedWifiSpikeDoesNotCutButFreshEmergencyCutsOnce()
    {
        var tcp = new ProbeHistory(3200);
        var udp = new ProbeHistory(750);
        var rate = new FilePacing();
        for (int now = 0; now <= 2000; now += 500)
        {
            Add(tcp, now);
            Add(udp, now, now == 500 ? 119 : now == 1500 ? 120 : 5);
            rate.Reserve(now, Slice, 16, tcp, udp);
            Assert.AreEqual(now < 1500 ? 16d : 8d, rate.Rate);
        }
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
        Assert.AreEqual(8d, rate.Rate);
        for (int n = 1; n <= 16; n++)
        {
            var now = 1000 + n * 500;
            Add(tcp, now);
            rate.Reserve(now, Slice, 0, tcp, null);
            if (n < 3) Assert.AreEqual(8d, rate.Rate);
        }
        Assert.IsTrue(rate.Rate > 16);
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
            Add(tcp, now, 40);
            rate.Reserve(now, Slice, 0, tcp, null);
        }
        Assert.IsTrue(rate.Rate < 16);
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
        double beforeRepeatedLoss = 0;
        udp.Begin(0);
        Assert.AreEqual(0, udp.Feedback(750, 250).Misses);
        Assert.AreEqual(1, udp.Feedback(751, 251).Misses);
        for (int now = 1000; now <= 4500; now += 500)
        {
            Add(tcp, now);
            if (now % 1000 == 0) Add(udp, now);
            if (now >= 2000) udp.Begin(now);
            rate.Reserve(now, Slice, 0, tcp, udp);
            if (now <= 3000) Assert.IsTrue(rate.Rate >= 16);
            if (now == 3000) beforeRepeatedLoss = rate.Rate;
        }
        Assert.IsTrue(rate.Rate < beforeRepeatedLoss);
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
        Assert.AreEqual(64d, rate.Rate);
    }

    [TestMethod]
    public void BriefIdleKeepsRecentBackoffButLongIdleStartsFresh()
    {
        var tcp = new ProbeHistory(3200);
        var rate = new FilePacing();
        Add(tcp, 1000, 120);
        rate.Reserve(1000, Slice, 0, tcp, null);
        Assert.AreEqual(8d, rate.Rate);
        rate.Idle();
        Assert.AreEqual(1300d, rate.Reserve(1300, Slice, 0, tcp, null));
        Assert.AreEqual(8d, rate.Rate);
        rate.Idle();
        Add(tcp, 3000);
        Assert.AreEqual(3000d, rate.Reserve(3000, Slice, 0, tcp, null));
        Assert.AreEqual(16d, rate.Rate);
    }

    [TestMethod]
    public void ChargeBytesOnceForOverlappingSendersAndAvoidBurstsAfterStalls()
    {
        var tcp = new ProbeHistory(3200);
        Add(tcp, 100);
        var rate = new FilePacing();
        Assert.AreEqual(100d, rate.Reserve(100, Slice / 2, 0, tcp, null));
        Assert.AreEqual(101.953125, rate.Reserve(100, Slice, 0, tcp, null));
        Assert.AreEqual(105.859375, rate.Reserve(100, Slice, 0, tcp, null));
        Assert.AreEqual(490d, rate.Reserve(490, Slice, 0, tcp, null));
        Assert.AreEqual(491.953125, rate.Reserve(490, Slice, 0, tcp, null));
    }

    [TestMethod]
    public void SharedFileCeilingIs64MiBPerSecondAndLegacyBudgetStaysSeparate()
    {
        var shared = new TransferPacing.Budget();
        for (int i = 0; i < 1024; i++)
            Assert.AreEqual(100.25 + i * 1000d / 1024, shared.ReserveAdapter(Slice, 100.25));
        Assert.AreEqual(1100.25, shared.ReserveAdapter(Slice / 2, 100.25));
        Assert.AreEqual(1100.73828125, shared.ReserveAdapter(Slice, 100.25));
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
        Assert.AreEqual(8d, rate.Rate);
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
