// Licensed under the MIT license.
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
