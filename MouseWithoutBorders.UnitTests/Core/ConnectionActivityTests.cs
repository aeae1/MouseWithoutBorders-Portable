// Licensed under the MIT license.
using System.Reflection;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class ConnectionActivityTests
{
    [TestMethod]
    public void StandbyPromotionAndLateAddressFailuresDoNotReportAnOutage()
    {
        var log = new ConnectionActivity();
        using var outbound = new TcpSk(true, null, SocketStatus.Connected, "Laptop") { MachineId = 12 };
        using var inbound = new TcpSk(false, null, SocketStatus.Connected, "LAPTOP") { MachineId = 12 };
        var first = new LiteLink(null, outbound, new PacketWindow(), 0);
        var standby = new LiteLink(null, inbound, first.Received, 0);
        log.RoutesChanged([], [first], false);
        outbound.Status = SocketStatus.Error;
        log.RoutesChanged([first], [standby], false);
        Assert.IsFalse(log.Failure([standby], "Laptop", "Connection timed out"));
        Assert.AreEqual(1, log.Snapshot().Length);

        // Teardown can clear the socket name before the hub hears about it.
        inbound.MachineName = "$*NotUsed*$";
        inbound.Status = SocketStatus.NA;
        log.RoutesChanged([standby], [], false);
        var entries = log.Snapshot();
        Assert.AreEqual(2, entries.Length);
        Assert.AreEqual("Connection lost", entries[0].Message);
        Assert.AreEqual("LAPTOP", entries[0].Name);
        Assert.AreEqual("Connected", entries[1].Message);
        CollectionAssert.AreEqual(new[] { "Disconnected", "Connected" },
            log.Transitions().Select(e => e.Description).ToArray());
    }

    [TestMethod]
    public void RetryBurstsDoNotDisplaceTheFiftyNewestRealTransitions()
    {
        var log = new ConnectionActivity();
        for (int i = 0; i < 30; i++)
        {
            using var socket = new TcpSk(true, null, SocketStatus.Connected, $"PC-{i}") { MachineId = 12 };
            var link = new LiteLink(null, socket, new PacketWindow(), 0);
            log.RoutesChanged([], [link], false);
            log.RoutesChanged([link], [], i % 2 == 0);
        }
        for (int i = 0; i < 75; i++)
            log.Failure([], $"Offline-{i}", "Cannot resolve address");
        log.Record("LOCAL", "Could not open network sockets");
        var history = log.Transitions();
        Assert.AreEqual(50, history.Length);
        for (int i = 0; i < history.Length; i++)
        {
            Assert.AreEqual($"PC-{29 - i / 2}", history[i].Name);
            Assert.AreEqual(i % 2 == 0 ? "Disconnected" : "Connected", history[i].Description);
        }
        history[0] = history[^1];
        Assert.AreEqual("PC-29", log.Transitions()[0].Name);
        Assert.AreEqual("Could not open network sockets", log.Snapshot()[0].Message);
    }

    [TestMethod]
    public void MiniLogReportsDetailedCountersAndGroupedErrorsWithoutPollutingHistory()
    {
        var log = new ConnectionActivity();
        using var socket = new TcpSk(true, null, SocketStatus.Connected, "LAPTOP") { MachineId = 12 };
        var counters = new PacketWindow { UdpSent = 14, UdpReceived = 22, DisabledPositions = 2, DragCombined = 27 };
        var link = new LiteLink(null, socket, counters, 3);
        var samples = (ProbeHistory)typeof(LiteLink).GetField("timing", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(link)!;
        double now = ProbeHistory.Clock;
        Assert.IsTrue(samples.Reply(samples.Begin(now - 10), now, out _));
        log.RoutesChanged([], [link], false);
        log.Failure([link], "OFFLINE", "Cannot resolve address");
        log.Failure([link], "OFFLINE", "Cannot resolve address");

        var report = new StringBuilder();
        DiagnosticLog.AppendNetwork(report, [link], log.Snapshot(), automaticUdp: true, relative: false);
        string text = report.ToString();
        foreach (var fact in new[] { "LAPTOP", "Reconnects 3", "P95", "P99", "Queue", "TCP fallbacks",
            "UDP moves 14 sent, 22 received", "2 disabled", "TCP drag receive    27 moves combined", "Peak delivery", "Last move sent none", "UDP probe loss unavailable",
            "OFFLINE", "Cannot resolve address (×2)" })
            StringAssert.Contains(text, fact);
        Assert.AreEqual(1, log.Transitions().Length);
        Assert.AreEqual("Connected", log.Transitions()[0].Message);

        socket.Status = SocketStatus.Error;
        report.Clear();
        DiagnosticLog.AppendNetwork(report, [link], log.Snapshot(), automaticUdp: false, relative: false);
        StringAssert.Contains(report.ToString(), "No connected computers.");
        StringAssert.Contains(report.ToString(), "Cannot resolve address");
    }

    [TestMethod]
    public void RetriesGroupByComputerUntilItsStateChanges()
    {
        var log = new ConnectionActivity();
        Assert.IsTrue(log.Failure([], "Laptop", "Connection timed out"));
        log.Record("Studio", ConnectionActivity.KeyMismatch);
        log.Record("LAPTOP", "Connection timed out");
        var snapshot = log.Snapshot();
        Assert.AreEqual(2, snapshot.Length);
        Assert.AreEqual(2, snapshot[0].Count);
        Assert.AreEqual("Studio", snapshot[1].Name);
        StringAssert.Contains(snapshot[1].Description, "Security keys");
        log.Record("Laptop", ConnectionActivity.Connected);
        log.Record("Laptop", "Connection timed out");
        Assert.AreEqual(4, log.Snapshot().Length);
        Assert.AreEqual(1, log.Snapshot()[0].Count);
        Assert.AreEqual(2, snapshot.Length);
    }

    [TestMethod]
    public void OnlyFiftyNewestEventsSurviveAndSnapshotsAreIndependent()
    {
        var log = new ConnectionActivity();
        for (int i = 0; i < 60; i++) log.Record($"PC-{i}", "Connected");
        log.Record("$*NotUsed*$", "Timed out");
        log.Record("BAD\nNAME", "Timed out");
        var copy = log.Snapshot();
        Assert.AreEqual(50, copy.Length);
        Assert.AreEqual("PC-59", copy[0].Name);
        Assert.AreEqual("PC-10", copy[^1].Name);
        copy[0] = copy[^1];
        Assert.AreEqual("PC-59", log.Snapshot()[0].Name);
    }

    [TestMethod]
    public void NetworkPickerKeepsOfflineComputersAndDoesNotDuplicateLiveOnes()
    {
        using var socket = new TcpSk(true, null, SocketStatus.Connected, "LAPTOP") { MachineId = 12 };
        var link = new LiteLink(null, socket, new PacketWindow(), 0);
        string[] matrix = ["DESKTOP", " Studio ", "Laptop", ""];
        var choices = FrmMatrix.NetworkPeers([link], matrix, "Desktop");
        Assert.AreEqual(2, choices.Length);
        Assert.AreEqual((ID)12, choices[0].Peer);
        Assert.AreEqual("LAPTOP", choices[0].ToString());
        Assert.AreEqual("Studio (offline)", choices[1].ToString());
        socket.Status = SocketStatus.Error;
        var offline = FrmMatrix.NetworkPeers([link], matrix, "Desktop");
        Assert.AreEqual(2, offline.Length);
        Assert.IsTrue(offline.All(c => c.Peer == ID.NONE));
        Assert.AreEqual("Laptop (offline)", offline[1].ToString());
    }
}
