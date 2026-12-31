// Licensed under the MIT license.
using System.Net.Sockets;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;
using Network = MouseWithoutBorders.UnitTests.Core.SetupLoopbackTests.Network;

namespace MouseWithoutBorders.UnitTests.Core;

// Real member channels. Keep the simulated data links down during partitions
// and admission so that a periodic exchange cannot mask a bad initial snapshot.
[TestClass]
[DoNotParallelize]
public sealed class ScreenEdgeSyncTests
{
    private const int Sky = 0x2ba6ff, Rose = 0xff5287, Amber = 0xffa926;

    private static void Check(Network pcs, int level, bool glow, int rgb, params int[] members)
    {
        foreach (int i in members)
        {
            var current = pcs[i].Edges;
            Assert.AreEqual(level, current.Level, $"Resistance on PC {i}");
            Assert.AreEqual(glow, current.Glow, $"Glow on PC {i}");
            Assert.AreEqual(rgb, current.Rgb, $"Color on PC {i}");
            Assert.AreEqual(current, pcs.SavedEdges(i), $"Serialized edge preferences on PC {i}");
        }
    }

    [TestMethod]
    public async Task ManualPairingDiscoveryAndRejoiningAdoptTheExistingGroupsPreferences()
    {
        using var pcs = new Network(3, testEdges: true);
        pcs[0].EditEdges(level: 2, now: 100);
        pcs[0].EditEdges(glow: false, rgb: Sky, now: 110);
        pcs[1].EditEdges(level: 3, rgb: Rose, now: 300);
        pcs[2].EditEdges(level: 1, rgb: Amber, now: 400);
        await pcs.Join(1);
        Check(pcs, 2, false, Sky, 0, 1);
        // The already paired group searches for the new PC.
        await pcs.Compare(2, 1, approve: true);
        Check(pcs, 2, false, Sky, 0, 1, 2);

        await pcs.Apply(0, new(["lenovo", "net", "", ""], false));
        Assert.IsFalse(pcs[2].Book.Grouped);
        pcs[2].EditEdges(level: 3, rgb: Amber, now: 500);
        Check(pcs, 2, false, Sky, 0, 1);
        pcs[2].Reconnect();
        await pcs.Idle();
        Assert.IsTrue(pcs[2].Book.Grouped);
        Check(pcs, 2, false, Sky, 0, 1, 2);
    }

    [TestMethod]
    public async Task LiveEditsPropagateWithoutRevokingSessionsOrInvalidatingALayoutDraft()
    {
        using var pcs = new Network(3, testEdges: true);
        await pcs.Join(1);
        await pcs.Join(2);
        var host = pcs[0];
        var draft = host.Snapshot();
        var session = host.Session;
        using var transfer = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        var handle = transfer.SafeHandle;
        Assert.IsTrue(host.AdmitTransfer(session, "net", transfer));
        pcs.EdgePeersOnline = true;
        pcs[1].EditEdges(level: 1);
        pcs[1].EditEdges(glow: false);
        pcs[1].EditEdges(level: 3);
        pcs[1].EditEdges(rgb: Rose);
        await pcs.Until(() => host.Edges.Rgb == Rose && pcs[2].Edges.Rgb == Rose &&
            host.Edges.Level == 3 && pcs[2].Edges.Level == 3 && !host.Edges.Glow && !pcs[2].Edges.Glow);
        Check(pcs, 3, false, Rose, 0, 1, 2);
        Assert.AreSame(session, host.Session);
        Assert.IsFalse(session.Revoked || handle.IsClosed);
        Assert.AreEqual(draft.Revision, host.Snapshot().Revision);
        await pcs.Apply(0, new(draft.Slots, true), revision: draft.Revision);
        Check(pcs, 3, false, Rose, 0, 1, 2);
        Assert.IsFalse(session.Revoked || handle.IsClosed);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public async Task LastOfflineEditWinsPerFieldRegardlessOfWhichPeerDialsFirst(int first)
    {
        using var pcs = new Network(2, testEdges: true);
        pcs[0].EditEdges(level: 1, now: 100);
        await pcs.Join(1);
        pcs[0].EditEdges(level: 3, rgb: Sky, now: 300);
        pcs[1].EditEdges(level: 2, now: 200);
        pcs[1].EditEdges(glow: false, rgb: Rose, now: 400);
        Check(pcs, 3, true, Sky, 0);
        Check(pcs, 2, false, Rose, 1);
        pcs.EdgePeersOnline = true;
        await pcs[first].SyncEdgesAsync().WaitAsync(pcs.Token);
        await pcs.Until(() => pcs[0].Edges.Rgb == Rose && !pcs[0].Edges.Glow && pcs[1].Edges.Level == 3);
        Check(pcs, 3, false, Rose, 0, 1);
    }

    [TestMethod]
    public async Task ConcurrentEqualTimeEditsConvergeWithoutOscillating()
    {
        using var pcs = new Network(2, testEdges: true);
        await pcs.Join(1);
        pcs[0].EditEdges(rgb: Rose, now: 300);
        pcs[1].EditEdges(rgb: Sky, now: 300);
        pcs.EdgePeersOnline = true;
        await Task.WhenAll(pcs[0].SyncEdgesAsync(), pcs[1].SyncEdgesAsync()).WaitAsync(pcs.Token);
        await pcs.Until(() => pcs[0].Edges.Rgb == pcs[1].Edges.Rgb);
        int chosen = pcs[0].Edges.Rgb;
        Assert.IsTrue(chosen == Rose || chosen == Sky);
        await pcs[1].SyncEdgesAsync().WaitAsync(pcs.Token);
        await pcs[0].SyncEdgesAsync().WaitAsync(pcs.Token);
        Check(pcs, 0, false, chosen, 0, 1);
    }

    [TestMethod]
    public async Task FourPcsCoalesceCompetingEditsThenStopExchangingSettings()
    {
        using var pcs = new Network(4, testEdges: true);
        pcs[0].EditEdges(level: 1, now: 50);
        for (int i = 1; i < 4; i++) await pcs.Join(i);
        var members = Enumerable.Range(0, 4).ToArray();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int dials = 0;
        long lastDial = Environment.TickCount64;
        pcs.BeforeDial = (_, _) =>
        {
            Interlocked.Increment(ref dials);
            Interlocked.Exchange(ref lastDial, Environment.TickCount64);
            started.TrySetResult();
            return release.Task;
        };
        pcs.EdgePeersOnline = true;
        const int rounds = 20, firstColor = 0x850000;
        try
        {
            foreach (int i in members) pcs[i].EditEdges(rgb: firstColor + i, now: 100 + i);
            await started.Task.WaitAsync(pcs.Token);
            // Hold old outbound requests while every PC changes both fields.
            // Distinct times make the winner independent of thread scheduling.
            await Task.WhenAll(members.Select(i => Task.Run(() =>
            {
                for (int n = 1; n <= rounds; n++)
                {
                    int id = 4 * n + i;
                    pcs[i].EditEdges(level: 1 + id % 3, rgb: firstColor + id, now: 100 + id);
                }
            }, pcs.Token))).WaitAsync(pcs.Token);
        }
        finally { release.TrySetResult(); }

        const int finalId = rounds * 4 + 3;
        const int level = 1 + finalId % 3, color = firstColor + finalId;
        // Waiting only for the values is insufficient. A slow handshake
        // or a queued pass can still be finishing from the burst above.
        await pcs.Until(() => members.All(i => pcs[i].Edges.Level == level && pcs[i].Edges.Rgb == color &&
                !pcs[i].EdgeExchangePending)
            && Environment.TickCount64 - Interlocked.Read(ref lastDial) >= 1200);
        Check(pcs, level, true, color, members);
        int settled = Volatile.Read(ref dials);
        Assert.IsTrue(settled is > 0 and <= 48, $"Unexpected dial count for the burst: {settled}");
        // Simulate many successive maintenance ticks. A received update
        // must never acquire a fresh timestamp or trigger a reply loop.
        for (int pass = 0; pass < 32; pass++)
            await Task.WhenAll(members.Select(i => pcs[i].SyncEdgesAsync(force: false))).WaitAsync(pcs.Token);
        await Task.Delay(600, pcs.Token);
        int extra = Volatile.Read(ref dials) - settled;
        if (Environment.GetEnvironmentVariable("RUNNER_TEMP") is string dir &&
            Environment.GetEnvironmentVariable("MWB_SETTINGS_PREVIEWS") != null)
            File.WriteAllText(Path.Combine(dir, "mwb-settings-stage-edge-sync.txt"),
                $"4 PCs, 84 edits, {settled} connections through convergence, {extra} additional connections over 32 maintenance passes.");
        Assert.AreEqual(0, extra, "A settled group kept dialing peers.");
        Check(pcs, level, true, color, members);
    }

    [TestMethod]
    public async Task FailedWritesKeepTheSavedOptionsAndRetryAfterRecovery()
    {
        using var pcs = new Network(2, testEdges: true);
        pcs[0].EditEdges(level: 1, rgb: Sky);
        await pcs.Join(1);
        pcs.ReadOnly = 1;
        Assert.ThrowsException<UnauthorizedAccessException>(() => pcs[1].EditEdges(rgb: Rose));
        pcs[0].EditEdges(rgb: Amber);
        pcs.EdgePeersOnline = true;
        await pcs[0].SyncEdgesAsync().WaitAsync(pcs.Token);
        Check(pcs, 1, true, Sky, 1);
        Check(pcs, 1, true, Amber, 0);
        pcs.ReadOnly = -1;
        await pcs[0].SyncEdgesAsync().WaitAsync(pcs.Token);
        await pcs.Until(() => pcs[1].Edges.Rgb == Amber);
        Check(pcs, 1, true, Amber, 0, 1);
    }

    [TestMethod]
    public async Task StaleOfflineMembershipCannotSendAColorAfterRemovalEvenWithTheSameKey()
    {
        using var pcs = new Network(3, testEdges: true);
        pcs[0].EditEdges(level: 2, rgb: Sky, now: 100);
        await pcs.Join(1);
        await pcs.Join(2);
        pcs.Offline = 2;
        pcs[2].EditEdges(rgb: Rose, now: 900);
        await pcs.Apply(0, new(["lenovo", "net", "", ""], false));
        Assert.AreEqual(pcs[2].Book.Key, pcs[0].Book.Key);
        Assert.IsTrue(pcs[2].Book.Grouped);
        pcs.Offline = -1;
        pcs.EdgePeersOnline = true;
        await pcs[2].SyncEdgesAsync().WaitAsync(pcs.Token);
        Check(pcs, 2, true, Sky, 0, 1);
        Check(pcs, 2, true, Rose, 2);
    }

    [TestMethod]
    public async Task ARecoveredMergeUsesTheContactedGroupsOptions()
    {
        using var pcs = new Network(4, testEdges: true);
        pcs[0].EditEdges(level: 1, rgb: Amber, now: 100);
        await pcs.Join(1);
        await pcs.Apply(2, new(pcs[2].Snapshot().Slots, false, pcs[0].Book.Key));
        pcs[2].EditEdges(level: 3, rgb: Rose, now: 800);
        await pcs.Join(3, 2);
        pcs.RejectFinalWrite = 3;
        await pcs.Join(2, 0);
        Assert.IsNotNull(pcs[3].Book.Pending);
        Check(pcs, 3, true, Rose, 3);
        pcs.RejectFinalWrite = -1;
        await pcs[3].RecoverAsync().WaitAsync(pcs.Token);
        await pcs.Idle();
        Assert.IsNull(pcs[3].Book.Pending);
        Check(pcs, 1, true, Amber, 0, 1, 2, 3);
    }
}
