// Licensed under the MIT license.
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class ClipboardStressTests
{
    [TestMethod, Timeout(30000)]
    public void OfflineBatteryVerifiesEachOutcomeAndStopsAtTheExpectedByte()
    {
        var rows = new List<ClipboardStress.Result>();
        ClipboardStress.Run(rows.Add, CancellationToken.None);
        Assert.AreEqual(ClipboardStress.Count, rows.Count);
        Assert.AreEqual(36, rows.Count);
        foreach (var row in rows)
        {
            Assert.IsTrue(row.Passed, $"{row.Scenario} ({row.Route}) failed with {row.Outcome}");
            Assert.IsTrue((row.Bytes > 0 || row.Route == "Local") && double.IsFinite(row.ElapsedMs) && row.ElapsedMs >= 0);
            Assert.IsTrue(row.Route is "Inline" or "Persistent" or "Background" or "Local");
            Assert.IsFalse(string.IsNullOrWhiteSpace(row.Outcome));
            Assert.IsFalse(row.Outcome.Contains("MWB-CLIP", StringComparison.Ordinal));
        }
        Assert.IsTrue(ClipboardRun.Simulation + rows.Count - 1 <= ClipboardRun.Last);
        for (int i = 0; i < rows.Count; i++)
        {
            var wire = ClipboardStress.Pack(rows[i]);
            var remote = ClipboardStress.Unpack(i, wire.Count, wire.Duration);
            Assert.AreEqual(rows[i] with { ElapsedMs = remote.ElapsedMs }, remote);
            Assert.AreEqual(rows[i].ElapsedMs, remote.ElapsedMs, .001);
            wire = ClipboardStress.Pack(rows[i] with { Passed = false, Outcome = "PRIVATE-HOST" });
            remote = ClipboardStress.Unpack(i, wire.Count, wire.Duration);
            Assert.IsFalse(remote.Passed);
            Assert.AreEqual(rows[i].Bytes, remote.Bytes);
            Assert.IsFalse(remote.Outcome.Contains("PRIVATE-HOST"));
        }
        Assert.ThrowsException<InvalidOperationException>(() => ClipboardStress.Unpack(-1, 0, 0));
        Assert.ThrowsException<InvalidOperationException>(() => ClipboardStress.Unpack(rows.Count, 0, 0));
        Assert.ThrowsException<InvalidOperationException>(() => ClipboardStress.Unpack(0, int.MinValue, 0));
        Assert.ThrowsException<InvalidOperationException>(() => ClipboardStress.Unpack(0, 10, -1));
        var results = rows.ToDictionary(row => row.Scenario);
        int Bytes(string name) => results[name].Bytes;
        int frame = Bytes("256 KiB/s limit");
        Assert.IsTrue(frame > 3 * 64 * 1024);
        Assert.IsTrue(results["256 KiB/s limit"].ElapsedMs >= frame * 1000.0 / (256 * 1024) - 50);
        Assert.AreEqual(frame, Bytes("One-shot short reads"));
        Assert.AreEqual(frame, Bytes("Local copy at final byte"));
        Assert.AreEqual(Bytes("Bursts and pauses"), Bytes("Busy clipboard"));
        Assert.AreEqual(Bytes("Bursts and pauses"), Bytes("Local copy during retry"));
        Assert.IsTrue(Bytes("Rich Unicode snapshot") <= 65536);
        Assert.AreEqual(65536, Bytes("65,535 packed bytes"));
        Assert.AreEqual(65536, Bytes("65,536 packed bytes"));
        Assert.IsTrue(Bytes("65,537 packed bytes") > 65537);
        Assert.AreEqual(frame, Bytes("Invalid padding"));
        Assert.AreEqual(frame - 1, Bytes("Missing final byte"));
        Assert.AreEqual(frame + Package.PACKAGE_SIZE, Bytes("Lost reply and replay"));
        int replacement = Bytes("Two copies in one stream") - frame;
        Assert.IsTrue(replacement > TransferHeader.Size);
        Assert.AreEqual(frame / 2 + replacement, Bytes("Drop halfway through"));
        Assert.IsTrue(Bytes("Cancel during a read") < frame);
        Assert.AreEqual((int)Package.PACKAGE_SIZE, Bytes("Corrupt control frame"));
        Assert.AreEqual((int)Package.PACKAGE_SIZE, Bytes("Wrong reply ID"));
        Assert.AreEqual(Package.PACKAGE_SIZE + TransferHeader.Size, Bytes("Unexpected file"));

        int slice = ClipboardInline.Slice;
        Assert.AreEqual(slice, Bytes("Skipped slice"));
        Assert.AreEqual(2 * slice, Bytes("Damaged slice"));
        Assert.AreEqual(Bytes("Bursts and pauses"), Bytes("Oversize clear and replay"));
        Assert.IsTrue(Bytes("Abort after clear") > Bytes("Bursts and pauses"));
        Assert.IsTrue(Bytes("8.8M formatted text") > 0);
        Assert.AreEqual(0, Bytes("Above formatting allowance"));
        Assert.AreEqual(0, Bytes("Copy during capture retry"));
        Assert.IsTrue(results["Simultaneous copies"].Passed);
        int newBody = Bytes("Replace between slices") - 2 * slice;
        Assert.IsTrue(newBody > slice);
        Assert.AreEqual(newBody + slice + 13, Bytes("Drop during a slice"));
        Assert.AreEqual(newBody + Bytes("Bursts and pauses"), Bytes("Sharing off then on"));
        Assert.AreEqual(newBody + frame, Bytes("Replace at final byte"));
        Assert.AreEqual(newBody + Package.PACKAGE_SIZE + TransferHeader.Size + 64 * 1024,
            Bytes("New inline copy arrives"));
    }

    [TestMethod, Timeout(5000)]
    public void CancellationDoesNotPublishPartialOrAdditionalResults()
    {
        using var source = new CancellationTokenSource();
        int reported = 0;
        void Report(ClipboardStress.Result row)
        {
            Assert.IsTrue(row.Passed);
            reported++;
            source.Cancel();
        }
        Assert.ThrowsException<OperationCanceledException>(() => ClipboardStress.Run(Report, source.Token));
        Assert.AreEqual(1, reported);
        Assert.ThrowsException<OperationCanceledException>(() => ClipboardStress.Run(Report, source.Token));
        Assert.AreEqual(1, reported);
    }

    [TestMethod, Timeout(5000)]
    public void ReporterErrorsStopTheRunWithoutBecomingClipboardFailures()
    {
        int reports = 0;
        var error = new InvalidOperationException();
        var caught = Assert.ThrowsException<InvalidOperationException>(() => ClipboardStress.Run(
            _ => { reports++; throw error; }, CancellationToken.None));
        Assert.AreSame(error, caught);
        Assert.AreEqual(1, reports);
    }
}
