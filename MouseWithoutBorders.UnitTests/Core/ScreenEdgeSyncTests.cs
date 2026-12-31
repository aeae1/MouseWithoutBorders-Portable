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

    private static void CheckAll(Network pcs, EdgeOptions expected, params int[] members)
    {
        foreach (int i in members)
        {
            Assert.AreEqual(expected, pcs[i].Edges, $"All six preferences and versions on PC {i}");
            Assert.AreEqual(expected, pcs.SavedEdges(i), $"Saved preferences on PC {i}");
        }
    }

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
        pcs[0].EditEdges(level: 2, now: 100, activation: 2, wrap: true, corners: true);
        pcs[0].EditEdges(glow: false, rgb: Sky, now: 110);
        var expected = pcs[0].Edges;
        pcs[1].EditEdges(level: 3, rgb: Rose, now: 300, activation: 3);
        pcs[2].EditEdges(level: 1, rgb: Amber, now: 400, activation: 3);
        await pcs.Join(1);
        CheckAll(pcs, expected, 0, 1);
        // The already paired group searches for the new PC.
        await pcs.Compare(2, 1, approve: true);
        CheckAll(pcs, expected, 0, 1, 2);

        await pcs.Apply(0, new(["lenovo", "net", "", ""], false));
        Assert.IsFalse(pcs[2].Book.Grouped);
        pcs[2].EditEdges(level: 3, rgb: Amber, now: 500, activation: 1, wrap: false, corners: false);
        CheckAll(pcs, expected, 0, 1);
        pcs[2].Reconnect();
        await pcs.Idle();
        Assert.IsTrue(pcs[2].Book.Grouped);
        CheckAll(pcs, expected, 0, 1, 2);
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
        pcs[1].EditEdges(rgb: Rose, activation: 3, wrap: true, corners: true);
        var expected = pcs[1].Edges;
        await pcs.Until(() => host.Edges == expected && pcs[2].Edges == expected);
        Check(pcs, 3, false, Rose, 0, 1, 2);
        Assert.AreSame(session, host.Session);
        Assert.IsFalse(session.Revoked || handle.IsClosed);
        Assert.AreEqual(draft.Revision, host.Snapshot().Revision);
        await pcs.Apply(0, new(draft.Slots, true), revision: draft.Revision);
        CheckAll(pcs, expected, 0, 1, 2);
        Assert.IsFalse(session.Revoked || handle.IsClosed);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public async Task LastOfflineEditWinsPerFieldRegardlessOfWhichPeerDialsFirst(int first)
    {
        using var pcs = new Network(2, testEdges: true);
        pcs[0].EditEdges(level: 1, now: 100, wrap: true);
        await pcs.Join(1);
        pcs[0].EditEdges(level: 3, rgb: Sky, now: 300, activation: 2, corners: true);
        pcs[1].EditEdges(level: 2, now: 200, activation: 3, wrap: false);
        pcs[1].EditEdges(glow: false, rgb: Rose, now: 400);
        Check(pcs, 3, true, Sky, 0);
        Check(pcs, 2, false, Rose, 1);
        var expected = pcs[0].Edges with
        {
            Glow = false, GlowEdit = pcs[1].Edges.GlowEdit,
            Rgb = Rose, ColorEdit = pcs[1].Edges.ColorEdit,
            Wrap = false, WrapEdit = pcs[1].Edges.WrapEdit,
        };
        Assert.AreEqual(2, expected.Activation);
        Assert.IsTrue(expected.Corners);
        pcs.EdgePeersOnline = true;
        await pcs[first].SyncEdgesAsync().WaitAsync(pcs.Token);
        await pcs.Until(() => pcs[0].Edges.Rgb == Rose && !pcs[0].Edges.Glow && pcs[1].Edges.Level == 3);
        CheckAll(pcs, expected, 0, 1);
    }

    [TestMethod]
    public async Task ConcurrentEqualTimeEditsConvergeWithoutOscillating()
    {
        using var pcs = new Network(2, testEdges: true);
        await pcs.Join(1);
        pcs[0].EditEdges(rgb: Rose, now: 300, activation: 2, wrap: true);
        pcs[1].EditEdges(rgb: Sky, now: 300, activation: 3, corners: true);
        bool firstWins = pcs[0].Book.Device.CompareTo(pcs[1].Book.Device) > 0;
        pcs.EdgePeersOnline = true;
        await Task.WhenAll(pcs[0].SyncEdgesAsync(), pcs[1].SyncEdgesAsync()).WaitAsync(pcs.Token);
        await pcs.Until(() => pcs[0].Edges.Rgb == pcs[1].Edges.Rgb);
        var chosen = pcs[0].Edges;
        Assert.AreEqual(firstWins ? Rose : Sky, chosen.Rgb);
        Assert.AreEqual(firstWins ? 2 : 3, chosen.Activation);
        Assert.IsTrue(chosen.Wrap && chosen.Corners);
        await pcs[1].SyncEdgesAsync().WaitAsync(pcs.Token);
        await pcs[0].SyncEdgesAsync().WaitAsync(pcs.Token);
        CheckAll(pcs, chosen, 0, 1);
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
            // Hold old outbound requests while every PC changes all six fields.
            // Stagger the final writes so every PC contributes to the result.
            await Task.WhenAll(members.Select(i => Task.Run(() =>
            {
                for (int n = 1; n <= rounds; n++)
                {
                    int id = 4 * n + i;
                    bool odd = (n + i) % 2 != 0;
                    pcs[i].EditEdges(level: 1 + id % 3, now: 100 + id, wrap: odd,
                        activation: n < rounds || i == 0 ? 1 + (id + 2) % 3 : null,
                        glow: n < rounds || i <= 1 ? odd : null,
                        rgb: n < rounds || i <= 2 ? firstColor + id : null,
                        corners: n < rounds || i <= 2 ? !odd : null);
                }
            }, pcs.Token))).WaitAsync(pcs.Token);
        }
        finally { release.TrySetResult(); }

        EdgeVersion Stamp(int i) => new(100 + rounds * 4 + i, pcs[i].Book.Device);
        var expected = new EdgeOptions(3, true, firstColor + rounds * 4 + 2, Stamp(3), Stamp(1), Stamp(2),
            Activation: 2, Wrap: true, Corners: true, ActivationEdit: Stamp(0), WrapEdit: Stamp(3), CornersEdit: Stamp(2));
        // Waiting only for the values is insufficient. A slow handshake
        // or a queued pass can still be finishing from the burst above.
        await pcs.Until(() => members.All(i => pcs[i].Edges == expected && !pcs[i].EdgeExchangePending)
            && Environment.TickCount64 - Interlocked.Read(ref lastDial) >= 1200);
        CheckAll(pcs, expected, members);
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
                $"4 PCs, 84 edits to six settings, {settled} connections through convergence, {extra} additional connections over 32 maintenance passes.");
        Assert.AreEqual(0, extra, "A settled group kept dialing peers.");
        CheckAll(pcs, expected, members);
    }

    [TestMethod]
    public async Task OnlyTheCurrentControlledMemberCanTightenTheRuleBeforeSettingsArrive()
    {
        using var pcs = new Network(3, testEdges: true);
        await pcs.Join(1);
        await pcs.Join(2);
        var local = pcs[0];
        var original = MachineStuff.desMachineID;
        const ID first = (ID)42, second = (ID)43;
        using var remote = new MouseWithoutBorders.Class.TcpSk(true, null, MouseWithoutBorders.Class.SocketStatus.Connected,
            pcs[1].Book.Name) { MachineId = (uint)first };
        using var other = new MouseWithoutBorders.Class.TcpSk(true, null, MouseWithoutBorders.Class.SocketStatus.Connected,
            pcs[2].Book.Name) { MachineId = (uint)second };
        using var outside = new MouseWithoutBorders.Class.TcpSk(true, null, MouseWithoutBorders.Class.SocketStatus.Connected,
            "outsider") { MachineId = (uint)first };
        var link = new LiteLink(null, remote, new PacketWindow(), 0);
        var otherLink = new LiteLink(null, other, new PacketWindow(), 0);
        var unknown = new LiteLink(null, outside, new PacketWindow(), 0);
        try
        {
            MachineStuff.desMachineID = first;
            pcs[1].EditEdges(activation: 2, now: 200);
            pcs[2].EditEdges(activation: 3, now: 100);
            var ctrl = EdgeAccess.Notice(pcs[1].Edges);
            var shift = EdgeAccess.Notice(pcs[2].Edges);
            local.ReceiveModeNotice(otherLink, shift);
            local.ReceiveModeNotice(unknown, ctrl);
            Assert.IsTrue(local.PermitsEdge(0));
            local.ReceiveModeNotice(link, ctrl);
            Assert.IsFalse(local.PermitsEdge(0));
            Assert.IsFalse(local.PermitsEdge(2));
            Assert.IsTrue(local.PermitsEdge(1));
            Assert.AreEqual(1, local.Edges.Activation, "A fast notice must not save a preference.");
            MachineStuff.desMachineID = second;
            Assert.IsTrue(local.PermitsEdge(0));
            local.ReceiveModeNotice(otherLink, shift);
            Assert.IsFalse(local.PermitsEdge(1), "A previous PC's fast clock must not suppress the current PC's notice.");
            Assert.IsTrue(local.PermitsEdge(2));
            local.ForgetModeNotice(link);
            Assert.IsFalse(local.PermitsEdge(0));
            local.ForgetModeNotice(otherLink);
            Assert.IsTrue(local.PermitsEdge(0));
            MachineStuff.desMachineID = first;
            local.ReceiveModeNotice(link, ctrl);
            pcs.EdgePeersOnline = true;
            await pcs[1].SyncEdgesAsync().WaitAsync(pcs.Token);
            await pcs.Until(() => local.Edges.Activation == 2);
            Assert.IsTrue(local.PermitsEdge(0), "Normal saved rules now take over from the notice.");
            Assert.IsFalse(EdgeAccess.Allows(local.Edges.Activation, 0));
        }
        finally { MachineStuff.desMachineID = original; }
    }

    [TestMethod]
    public async Task EachNewSwitchRuleGetsOneAttemptDuringBackoff()
    {
        using var pcs = new Network(2, testEdges: true);
        await pcs.Join(1);
        var host = pcs[0];
        int dials = 0;
        pcs.BeforeDial = (from, _) =>
        {
            if (from == 0) Interlocked.Increment(ref dials);
            throw new SocketException((int)SocketError.HostUnreachable);
        };
        pcs.EdgePeersOnline = true;
        await host.SyncEdgesAsync().WaitAsync(pcs.Token);
        int expected = 1;
        foreach (int mode in new[] { 2, 3, 1 })
        {
            // This cosmetic edit starts a batch but cannot bypass backoff.
            host.EditEdges(rgb: Sky + mode);
            host.EditEdges(activation: mode);
            await pcs.Until(() => !host.EdgeExchangePending).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(++expected, Volatile.Read(ref dials), "A new switch rule was held by the old failure.");

            // The fresh attempt failed too. A duplicate or another setting
            // must not trigger a stream of new attempts during the cooldown.
            host.EditEdges(activation: mode, rgb: Rose + mode);
            await pcs.Until(() => !host.EdgeExchangePending).WaitAsync(TimeSpan.FromSeconds(5));
            await host.SyncEdgesAsync(force: false).WaitAsync(pcs.Token);
            Assert.AreEqual(expected, Volatile.Read(ref dials));
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OlderFailedExchangeCannotDelayOrLoseANewerActivation(bool forced)
    {
        using var pcs = new Network(2, testEdges: true);
        await pcs.Join(1);
        var host = pcs[0];
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int dials = 0;
        pcs.BeforeDial = async (from, _) =>
        {
            // Only a new outgoing attempt by the editor can deliver the edit.
            if (from != 0) throw new SocketException((int)SocketError.HostUnreachable);
            if (Interlocked.Increment(ref dials) != 1) return;
            started.TrySetResult();
            await resume.Task;
            throw new SocketException((int)SocketError.HostUnreachable);
        };
        pcs.EdgePeersOnline = true;
        Task first = forced ? host.SyncEdgesAsync() : Task.CompletedTask;
        if (!forced) host.EditEdges(rgb: Sky);
        try
        {
            await started.Task.WaitAsync(pcs.Token);
            host.EditEdges(activation: 2);
            host.EditEdges(activation: 3);
            host.EditEdges(activation: 1, rgb: Amber);
            Assert.AreEqual(1, Volatile.Read(ref dials), "Concurrent exchanges overlapped.");
        }
        finally { resume.TrySetResult(); }
        await first.WaitAsync(pcs.Token);
        var expected = host.Edges;
        await pcs.Until(() => pcs[1].Edges == expected && !host.EdgeExchangePending)
            .WaitAsync(TimeSpan.FromSeconds(5));
        CheckAll(pcs, expected, 0, 1);
        Assert.AreEqual(2, Volatile.Read(ref dials), "Expected one follow-up carrying the latest snapshot.");
    }

    [TestMethod]
    public async Task FailedWritesKeepTheSavedOptionsAndRetryAfterRecovery()
    {
        using var pcs = new Network(2, testEdges: true);
        pcs[0].EditEdges(level: 1, rgb: Sky);
        await pcs.Join(1);
        pcs.ReadOnly = 1;
        var original = pcs[1].Edges;
        Assert.ThrowsException<UnauthorizedAccessException>(() => pcs[1].EditEdges(rgb: Rose, activation: 3, corners: true));
        pcs[0].EditEdges(rgb: Amber, activation: 2, wrap: true, corners: true);
        var expected = pcs[0].Edges;
        pcs.EdgePeersOnline = true;
        await pcs[0].SyncEdgesAsync().WaitAsync(pcs.Token);
        CheckAll(pcs, original, 1);
        CheckAll(pcs, expected, 0);
        pcs.ReadOnly = -1;
        await pcs[0].SyncEdgesAsync().WaitAsync(pcs.Token);
        await pcs.Until(() => pcs[1].Edges.Rgb == Amber);
        CheckAll(pcs, expected, 0, 1);
    }

    [TestMethod]
    public async Task StaleOfflineMembershipCannotSendAColorAfterRemovalEvenWithTheSameKey()
    {
        using var pcs = new Network(3, testEdges: true);
        pcs[0].EditEdges(level: 2, rgb: Sky, now: 100);
        await pcs.Join(1);
        await pcs.Join(2);
        pcs.Offline = 2;
        var expected = pcs[0].Edges;
        pcs[2].EditEdges(rgb: Rose, now: 900, activation: 3, wrap: true, corners: true);
        var stale = pcs[2].Edges;
        await pcs.Apply(0, new(["lenovo", "net", "", ""], false));
        Assert.AreEqual(pcs[2].Book.Key, pcs[0].Book.Key);
        Assert.IsTrue(pcs[2].Book.Grouped);
        pcs.Offline = -1;
        pcs.EdgePeersOnline = true;
        await pcs[2].SyncEdgesAsync().WaitAsync(pcs.Token);
        CheckAll(pcs, expected, 0, 1);
        CheckAll(pcs, stale, 2);
    }

    [TestMethod]
    public async Task ARecoveredMergeUsesTheContactedGroupsOptions()
    {
        using var pcs = new Network(4, testEdges: true);
        pcs[0].EditEdges(level: 1, rgb: Amber, now: 100, activation: 3, wrap: true);
        var target = pcs[0].Edges;
        await pcs.Join(1);
        await pcs.Apply(2, new(pcs[2].Snapshot().Slots, false, pcs[0].Book.Key));
        pcs[2].EditEdges(level: 3, rgb: Rose, now: 800, activation: 2, corners: true);
        var original = pcs[2].Edges;
        await pcs.Join(3, 2);
        pcs.RejectFinalWrite = 3;
        await pcs.Join(2, 0);
        Assert.IsNotNull(pcs[3].Book.Pending);
        Assert.AreEqual(target, pcs[3].Book.Pending?.Edges);
        CheckAll(pcs, original, 3);
        pcs.RejectFinalWrite = -1;
        await pcs[3].RecoverAsync().WaitAsync(pcs.Token);
        await pcs.Idle();
        Assert.IsNull(pcs[3].Book.Pending);
        CheckAll(pcs, target, 0, 1, 2, 3);
    }
}
