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
        Sent = 24, Replies = 24, P95 = 5, P99 = 8, Max = 10, QueuePeak = 2,
        UdpSent = 24, UdpReplies = 24, UdpP95 = 4, UdpMax = 9,
    };

    [TestMethod]
    public void RecipesBoundBytesAndReverseOrderOnSecondPass()
    {
        foreach (bool full in new[] { false, true })
        {
            var phases = TransferPhase.Plan(full);
            Assert.AreEqual(full ? 56 : 16, phases.Length);
            Assert.AreEqual(full ? 10864 : 1768, phases.Sum(p => p.CapMiB));
            CollectionAssert.AreEqual(Enumerable.Range(1, phases.Length).ToArray(), phases.Select(p => p.Step).ToArray());
            CollectionAssert.AreEqual(full ? new[] { true, false, false, true } : new[] { true, false },
                phases.Where(p => p.Mode == "Idle").Select(p => p.Forward).ToArray());
            foreach (var group in phases.GroupBy(p => (p.Pass, p.Forward)))
            {
                Assert.AreEqual("Idle", group.First().Mode);
                Assert.AreEqual("Adaptive", group.Last().Mode);
                Assert.AreEqual(1, group.Count(p => p.Mode == "1.2.8"));
                Assert.AreEqual(full ? 1 : 0, group.Count(p => p.Mode == "Small"));
                int[] targets = full ? [2, 5, 10, 16, 24, 40, 64, 96] : [5, 16, 40];
                if (group.Key.Pass == 2) Array.Reverse(targets);
                CollectionAssert.AreEqual(targets, group.Where(p => p.Mode == "Fixed").Select(p => p.Target).ToArray());
                foreach (var phase in group)
                {
                    Assert.AreEqual(phase.Mode == "Idle", phase.Limit == 0);
                    Assert.AreEqual(phase.Mode == "Small" ? 512 * 1024 : TransferWire.Chunk, phase.Chunk);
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
    public async Task LoopbackChecksBothDirectionsDiskAndSmallChunks()
    {
        TransferPhase[] plan =
        [
            new(1, 1, true, "Idle", 0, 10, 0),
            new(2, 1, true, "Disk", 0, 10000, 4),
            new(3, 1, false, "Idle", 0, 10, 0),
            new(4, 1, false, "Small", 0, 10000, 1, 512 * 1024),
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
            var sweep = new TransferSweepStream(io, io, initiator, CancellationToken.None,
                () => begin++, () => end++, _ => Clear() with { Median = initiator ? 1 : 2 },
                () => 0, _ => { }, rows.Add);
            sweep.Run(plan);
            Assert.AreEqual(2, begin);
            Assert.AreEqual(begin, end);
            return rows;
        }
        var both = await Task.WhenAll(Task.Run(() => Run(a, true)), Task.Run(() => Run(b, false)));
        CollectionAssert.AreEqual(both[0], both[1]);
        CollectionAssert.AreEqual(new[] { 0, 1, 0, 2 }, both[0].Select(r => r.Chunks).ToArray());
        foreach (var row in both[0])
        {
            var p = plan[row.Step - 1];
            Assert.AreEqual(p.Forward ? 1d : 2d, row.Latency.Median);
            Assert.IsTrue(TransferSweepStream.Matches(p, row, p.Limit));
            Assert.IsFalse(TransferSweepStream.Matches(p, row with { Rate = double.NaN }, p.Limit));
            Assert.IsFalse(TransferSweepStream.Matches(p, row with { Step = 42 }, p.Limit));
            Assert.IsFalse(TransferSweepStream.Matches(p, row with { Latency = Clear() with { Missed = 1 } }, p.Limit));
        }
    }
}
