// Licensed under the MIT license.
using System.Net;
using System.Net.Sockets;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass, DoNotParallelize]
public sealed class TransferSweepTests
{
    private static TransferLatency Clear() => new()
    {
        Sent = 24, Replies = 24, Median = 3, P95 = 5, P99 = 8, Max = 10, QueuePeak = 2,
        UdpSent = 24, UdpReplies = 24, UdpMedian = 2, UdpP95 = 4, UdpMax = 9,
    };

    [TestMethod]
    public void RecipesBoundBytesAndReverseOrderOnSecondPass()
    {
        foreach (bool full in new[] { false, true })
        {
            var phases = TransferPhase.Plan(full);
            Assert.AreEqual(full ? 72 : 18, phases.Length);
            Assert.AreEqual(full ? 11616 : 1904, phases.Sum(p => p.CapMiB));
            Assert.AreEqual(full ? 660000 : 136000, phases.Sum(p => p.DurationMs));
            CollectionAssert.AreEqual(Enumerable.Range(1, phases.Length).ToArray(), phases.Select(p => p.Step).ToArray());
            CollectionAssert.AreEqual(full ? new[] { true, false, false, true } : new[] { true, false },
                phases.GroupBy(p => (p.Pass, p.Forward)).Select(g => g.Key.Forward).ToArray());
            foreach (var group in phases.GroupBy(p => (p.Pass, p.Forward)))
            {
                Assert.AreEqual("Idle", group.First().Mode);
                Assert.AreEqual("Live", group.Last().Mode);
                string[] expected = full ? [
                    "Idle", "1.2.8", "Precise", "Open", "Stream", "Fixed", "Fixed", "Fixed", "Fixed",
                    "Idle", "Adaptive", "Balanced", "Latency", "Idle", "Switch 1.2.8", "Switch Balanced", "Switch Latency", "Live",
                ] : [
                    "Idle", "1.2.8", "Precise", "Stream", "Fixed", "Balanced", "Latency", "Switch Balanced", "Live",
                ];
                if (group.Key.Pass == 2)
                {
                    Array.Reverse(expected, 1, 4);
                    Array.Reverse(expected, 10, 3);
                    Array.Reverse(expected, 14, 3);
                }
                CollectionAssert.AreEqual(expected, group.Select(p => p.Mode).ToArray());
                int[] targets = full ? [6, 8, 10, 12] : [8];
                if (group.Key.Pass == 2) Array.Reverse(targets);
                CollectionAssert.AreEqual(targets, group.Where(p => p.Mode == "Fixed").Select(p => p.Target).ToArray());
                foreach (var phase in group)
                {
                    Assert.AreEqual(phase.Mode == "Idle", phase.Limit == 0);
                    Assert.AreEqual(TransferWire.Chunk, phase.Chunk);
                    if (phase.Mode == "Fixed") Assert.AreEqual(phase.Target * phase.DurationMs / 1000, phase.CapMiB);
                    Assert.AreEqual(0L, phase.Limit % phase.Chunk);
                }
            }
        }
    }

    [TestMethod]
    public void ControllerRequiresRepeatedCalmAndReducesOnCongestionOrMissingFeedback()
    {
        var g = new TrialGovernor(Clear());
        g.Observe(Clear());
        g.Observe(Clear() with { QueuePeak = 10 });
        g.Observe(Clear());
        Assert.AreEqual(8d, g.Rate);
        g.Observe(Clear());
        Assert.AreEqual(10d, g.Rate);
        Assert.AreEqual(1, g.Raises);
        foreach (var signal in new[]
        {
            Clear() with { QueuePeak = 20 }, Clear() with { P95 = 14 }, Clear() with { Max = 29 },
            Clear() with { Replies = 5 }, Clear() with { Missed = 1 }, Clear() with { UdpMissed = 1 },
            Clear() with { UdpReplies = 2 }, Clear() with { UdpP95 = 13 },
        })
        {
            var trial = new TrialGovernor(Clear());
            trial.Observe(signal);
            Assert.AreEqual(5.2, trial.Rate, 0.0001);
            Assert.AreEqual(1, trial.Cuts);
        }
        for (int i = 0; i < 100; i++) g.Observe(Clear());
        Assert.AreEqual(96d, g.High);
        for (int i = 0; i < 100; i++) g.Observe(new TransferLatency());
        Assert.AreEqual(1d, g.Low);
        var blind = new TrialGovernor(new TransferLatency());
        blind.Observe(Clear());
        Assert.IsTrue(blind.Rate < 8);
        Assert.AreEqual(1, blind.Blind);
        var mixed = new TrialGovernor(Clear());
        mixed.Observe(Clear() with { Missed = 1, UdpMissed = 1, QueuePeak = 50 });
        Assert.AreEqual(1, mixed.TcpPressure);
        Assert.AreEqual(1, mixed.UdpPressure);
        Assert.AreEqual(1, mixed.QueuePressure);
        Assert.AreEqual(1, mixed.Cuts);
    }

    [TestMethod]
    public void V2SeparatesLatencyPreferenceFromBalancedAndCapsReengagement()
    {
        var balanced = new TrialGovernor(Clear());
        var latency = new TrialGovernor(Clear(), latencyFirst: true);
        var sample = Clear() with { P95 = 27, P99 = 29, Max = 31 };
        foreach (var g in new[] { balanced, latency })
        {
            g.Update(sample, sample);
            Assert.AreEqual(8d, g.Rate);
            g.Update(sample, sample);
        }
        Assert.AreEqual(9.2, balanced.Rate, 0.0001);
        Assert.AreEqual(6.8, latency.Rate, 0.0001);
        Assert.AreEqual(2, latency.TcpPressure);
        Assert.AreEqual(0, balanced.TcpPressure);
        for (int i = 0; i < 100; i++) balanced.Update(Clear(), Clear());
        Assert.AreEqual(96d, balanced.High);
        balanced.Engage();
        latency.Engage();
        Assert.AreEqual(8d, balanced.Rate);
        Assert.AreEqual(6.8, latency.Rate, 0.0001);
        balanced.Update(Clear(), Clear());
        Assert.AreEqual(8d, balanced.Rate);
    }

    [TestMethod]
    public void V2AllowsIdleLossAndIsolatedMissButRespondsToRepeatedExcess()
    {
        var idle = Clear() with { UdpSent = 281, UdpReplies = 273, UdpMissed = 8, P95 = 29, P99 = 39, Max = 43 };
        var g = new TrialGovernor(idle);
        var noisy = Clear() with { UdpSent = 60, UdpReplies = 58, UdpMissed = 2, P95 = 42, P99 = 45, Max = 50 };
        g.Update(noisy, Clear());
        g.Update(Clear() with { UdpMissed = 1, UdpReplies = 23 }, Clear());
        Assert.AreEqual(0, g.UdpPressure);
        Assert.AreEqual(0, g.TcpPressure);
        Assert.AreEqual(1, g.Raises);
        var lost = noisy with { UdpReplies = 57, UdpMissed = 3 };
        g.Update(lost, Clear());
        Assert.AreEqual(0, g.Cuts);
        g.Update(lost, Clear());
        Assert.AreEqual(2, g.UdpPressure);
        Assert.AreEqual(1, g.Cuts);
        Assert.AreEqual(0, g.Emergency);
        var tcpOnly = new TrialGovernor(Clear() with { UdpSent = 0, UdpReplies = 0, UdpP95 = -1 });
        tcpOnly.Update(lost, lost);
        Assert.AreEqual(0, tcpOnly.UdpPressure);
    }

    [TestMethod]
    public void V2RequiresConsecutivePressureAndDelaysFurtherCutsAndRecovery()
    {
        foreach (var signal in new[]
        {
            Clear() with { QueuePeak = 15 }, Clear() with { Median = 14, P95 = 17, P99 = 22, Max = 28 },
            Clear() with { P95 = 33, P99 = 40, Max = 44 }, Clear() with { UdpP95 = 35, UdpMax = 40 },
            Clear() with { UdpMedian = 13, UdpP95 = 17, UdpMax = 22 }, Clear() with { UdpReplies = 0 },
            Clear() with { Replies = 5 },
        })
        {
            var g = new TrialGovernor(Clear());
            g.Update(signal, Clear());
            g.Update(Clear(), Clear());
            g.Update(signal, Clear());
            Assert.AreEqual(0, g.Cuts);
            g.Update(signal, Clear());
            Assert.AreEqual(1, g.Cuts);
            g.Update(signal, Clear());
            g.Update(signal, Clear());
            Assert.AreEqual(1, g.Cuts);
            g.Update(signal, Clear());
            Assert.AreEqual(2, g.Cuts);
            for (int i = 0; i < 3; i++) g.Update(Clear(), Clear());
            Assert.AreEqual(0, g.Raises);
            g.Update(Clear(), Clear());
            Assert.AreEqual(1, g.Raises);
        }
        var blind = new TrialGovernor(new TransferLatency());
        for (int i = 0; i < 100; i++) blind.Update(Clear(), Clear());
        Assert.AreEqual(100, blind.Blind);
        Assert.AreEqual(2d, blind.Low);
    }

    [TestMethod]
    public void V2EmergencyUsesFreshProbesAndDoesNotRepeatAnOldSpike()
    {
        foreach (var spike in new[]
        {
            Clear() with { Max = 180 }, Clear() with { QueuePeak = 40 }, Clear() with { Missed = 1, Replies = 23 },
            Clear() with { P95 = 85, P99 = 95, Max = 110 }, Clear() with { UdpP95 = 85, UdpMax = 99 },
            Clear() with { UdpMissed = 4, UdpReplies = 20 },
        })
        {
            var g = new TrialGovernor(Clear());
            g.Update(spike, spike);
            Assert.AreEqual(4d, g.Rate);
            g.Update(spike, Clear());
            g.Update(spike, Clear());
            Assert.AreEqual(1, g.Emergency);
            Assert.AreEqual(1, g.Cuts);
            g.Update(spike, spike);
            Assert.AreEqual(2, g.Emergency);
            Assert.AreEqual(2d, g.Rate);
        }
    }

    [TestMethod]
    public void PreciseGapsRiseImmediatelyDecayInStepsAndResetBetweenBursts()
    {
        var pacer = new TrialPacer();
        Assert.AreEqual(4, pacer.Smoothed(0, 2000));
        Assert.AreEqual(100, pacer.Smoothed(100, 2001));
        Assert.AreEqual(100, pacer.Smoothed(4, 2250));
        Assert.AreEqual(50, pacer.Smoothed(4, 2251));
        Assert.AreEqual(25, pacer.Smoothed(4, 2501));
        Assert.AreEqual(30, pacer.Smoothed(30, 2502));
        Assert.AreEqual(4, pacer.Smoothed(4, 3503));
        pacer.Smoothed(100, 3504);
        pacer.Reserve(3504, 2, TrialPacer.Slice);
        pacer.Reset();
        Assert.AreEqual(4, pacer.Smoothed(4, 3505));
        Assert.AreEqual(0d, pacer.Reserve(3505, 8, TrialPacer.Slice));
    }

    [TestMethod]
    public void PacedModesWaitForReservedDeadlineWithoutChargingMissedTime()
    {
        foreach (bool high in new[] { false, true })
        {
            using var clock = new TransferClock(high);
            foreach (string mode in new[] { "Precise", "Balanced", "Latency", "Fixed" })
            {
                var pacer = new TrialPacer();
                double start = ProbeHistory.Clock;
                pacer.Reserve(start, 2, TrialPacer.Slice);
                pacer.Wait(mode, 8, TrialPacer.Slice, 12, default, clock);
                Assert.IsTrue(ProbeHistory.Clock >= start + 31.25);
                Assert.IsTrue(pacer.RequestedMs is >= 0 and <= 31.25);
                Assert.ThrowsException<OperationCanceledException>(() =>
                    pacer.Wait(mode, 8, TrialPacer.Slice, 12, new CancellationToken(true), clock));
            }
        }
    }

    [TestMethod]
    public void PacerKeepsFractionalSpacingAndCapsCatchUpAfterStall()
    {
        var pacer = new TrialPacer();
        Assert.AreEqual(0d, pacer.Reserve(10, 2, TrialPacer.Slice));
        Assert.AreEqual(31.25, pacer.Reserve(10, 2, TrialPacer.Slice));
        Assert.AreEqual(0d, pacer.Reserve(1000, 2, TrialPacer.Slice));
        Assert.AreEqual(15.25, pacer.Reserve(1000, 2, TrialPacer.Slice));
        Assert.ThrowsException<OperationCanceledException>(() =>
            pacer.Wait("Open", 0, TrialPacer.Slice, 0, new CancellationToken(true)));
    }

    [TestMethod]
    public void ScratchDisappearsOnNormalAndExceptionalExit()
    {
        foreach (bool fail in new[] { false, true })
        {
            string path = "";
            try
            {
                using var stream = TransferSweepStream.Scratch();
                path = stream.Name;
                stream.WriteByte(42);
                if (fail) throw new OperationCanceledException();
            }
            catch (OperationCanceledException) when (fail) { }
            Assert.IsTrue(path.Length > 0);
            Assert.IsFalse(File.Exists(path));
        }
    }

    [TestMethod]
    public async Task EncryptedLoopbackChecksBothDirectionsDiskAndSmallChunks()
    {
        TransferPhase[] plan =
        [
            new(1, 1, true, "Idle", 0, 10, 0),
            new(2, 1, true, "Disk", 0, 10000, 4),
            new(3, 1, false, "Idle", 0, 10, 0),
            new(4, 1, false, "Small", 0, 10000, 1, 512 * 1024),
            new(5, 1, false, "1.2.8", 0, 10000, 4),
            new(6, 1, false, "Precise", 0, 10000, 4),
            new(7, 1, false, "Stream", 0, 10000, 4),
            new(8, 1, false, "Balanced", 0, 10000, 4),
            new(9, 1, false, "Switch 1.2.8", 0, 10000, 4),
        ];
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var a = new TcpClient();
        await a.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var b = await listener.AcceptTcpClientAsync();
        List<TransferTrial> Run(TcpClient client, bool initiator)
        {
            using var io = client.GetStream();
            client.NoDelay = true;
            io.ReadTimeout = io.WriteTimeout = 10000;
            var rows = new List<TransferTrial>();
            int begin = 0, end = 0;
            using var output = Encryption.GetEncryptedStream(new NetworkStream(client.Client));
            using var input = Encryption.GetDecryptedStream(new NetworkStream(client.Client));
            var sweep = new TransferSweepStream(input, output, initiator, CancellationToken.None,
                () => begin++, () => end++, _ => Clear() with { Median = initiator ? 1 : 2 },
                () => 12, _ => { }, rows.Add);
            sweep.Run(plan);
            Assert.AreEqual(plan.Count(p => p.Forward == initiator), begin);
            Assert.AreEqual(begin, end);
            return rows;
        }
        var key = Encryption.MyKey;
        List<TransferTrial>[] both;
        try
        {
            Encryption.InitEncryption();
            Encryption.MyKey = Encryption.CreateRandomKey();
            both = await Task.WhenAll(Task.Run(() => Run(a, true)), Task.Run(() => Run(b, false)));
        }
        finally { Encryption.MyKey = key; }
        CollectionAssert.AreEqual(both[0], both[1]);
        foreach (var paced in both[0].Where(r => r.Mode is "1.2.8" or "Precise"))
        {
            Assert.AreEqual(64, paced.Gap12);
            Assert.IsFalse(TransferSweepStream.Matches(plan[paced.Step - 1], paced with { Gap4 = 1 }, paced.Bytes));
        }
        Assert.AreEqual(0d, both[0].Single(r => r.Mode == "Stream").HashMs);
        Assert.IsTrue(both[0].Single(r => r.Mode == "Balanced").EndRate >= 2);
        var switched = both[0].Single(r => r.Mode == "Switch 1.2.8");
        Assert.IsTrue(switched.Switches > 0 && switched.ActiveMs > 0 && switched.ActiveBytes > 0);
        Assert.AreEqual(switched.ActiveBytes, (long)switched.Gap12 * TrialPacer.Slice);
        Assert.IsFalse(TransferSweepStream.Matches(plan[^1], switched with { ActiveBytes = switched.Bytes + 1 }, switched.Bytes));
        Assert.IsFalse(TransferSweepStream.Matches(plan[^1], switched with { Onset = Clear() }, switched.Bytes));
        CollectionAssert.AreEqual(new[] { 0, 1, 0, 2, 1, 1, 1, 1, 1 }, both[0].Select(r => r.Chunks).ToArray());
        foreach (var row in both[0])
        {
            var p = plan[row.Step - 1];
            Assert.AreEqual(p.Forward ? 1d : 2d, row.Latency.Median);
            Assert.IsTrue(TransferSweepStream.Matches(p, row, p.Limit));
            Assert.IsFalse(TransferSweepStream.Matches(p, row with { Rate = double.NaN }, p.Limit));
            Assert.IsFalse(TransferSweepStream.Matches(p, row with { RequestedMs = double.PositiveInfinity }, p.Limit));
            Assert.IsFalse(TransferSweepStream.Matches(p, row with { Emergency = -1 }, p.Limit));
            Assert.IsFalse(TransferSweepStream.Matches(p, row with { Step = 42 }, p.Limit));
            Assert.IsFalse(TransferSweepStream.Matches(p, row with { Latency = Clear() with { Missed = 1 } }, p.Limit));
        }
    }

    [TestMethod]
    public void DroppedDiskTransferDoesNotAcknowledgeOrRecordAnIncompleteBlock()
    {
        using var input = new MemoryStream();
        using var output = new MemoryStream();
        TransferWire.Write(input, new TransferMessage { Op = "Stage", Offer = 1 });
        TransferWire.Write(input, new TransferMessage { Op = "Block", Offer = 1,
            Size = TransferWire.Chunk, Hash = new string('A', 64) });
        input.Write(new byte[8192]);
        input.Position = 0;
        var rows = new List<TransferTrial>();
        var sweep = new TransferSweepStream(input, output, false, CancellationToken.None,
            () => Assert.Fail(), () => Assert.Fail(), _ => Clear(), () => 4, _ => { }, rows.Add);
        Assert.ThrowsException<EndOfStreamException>(() =>
            sweep.Run([new TransferPhase(1, 1, true, "Disk", 0, 500, 4)]));
        Assert.AreEqual(0, rows.Count);
        output.Position = 0;
        Assert.AreEqual("Ready", TransferWire.Read(output).Op);
        Assert.AreEqual(output.Length, output.Position);
    }
}
