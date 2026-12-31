// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class TrayActivityTests
{
    private const long MB = 1024 * 1024;
    private static readonly TransferProgress Send = new("a", "net", true, "Transferring", 200 * MB, 50 * MB, 10 * MB);
    private static readonly TransferProgress Receive = new("b", "laptop", false, "Transferring", 500 * MB, 350 * MB, 5 * MB);

    [TestMethod]
    public void TwoDirectionsUseCombinedSpeedAndLatestFinishWithPerFileMetrics()
    {
        var view = new TrayActivitySampler().Summarize([Send, Receive], 0);
        Assert.AreEqual(TransferSignal.Active, view.Signal);
        Assert.AreEqual("15 MB/s · ETA 30s", view.ButtonText);
        Assert.AreEqual(2, view.Lines.Length);
        Assert.AreEqual(new TransferLine("Sending to net", "", "150 MB left", "10 MB/s", "ETA ~15s", 25, true, false, false), view.Lines[0]);
        Assert.AreEqual(new TransferLine("Receiving from laptop", "", "150 MB left", "5 MB/s", "ETA ~30s", 70, false, false, false), view.Lines[1]);
    }

    [TestMethod]
    [DataRow(59, "59s")]
    [DataRow(60, "1m")]
    [DataRow(61, "1m 1s")]
    [DataRow(3599, "59m 59s")]
    [DataRow(3600, "1h")]
    [DataRow(3601, "1h 1m")]
    [DataRow(86400, "1d")]
    public void EtaKeepsUsefulPrecisionAcrossUnitBoundaries(int seconds, string expected)
    {
        var transfer = Send with { Bytes = MB, Length = MB * (1 + seconds), Speed = MB };
        var view = new TrayActivitySampler().Summarize([transfer], 0);
        Assert.AreEqual("1 MB/s · ETA " + expected, view.ButtonText);
        Assert.AreEqual("ETA ~" + expected, view.Lines[0].Eta);
    }

    [TestMethod]
    public void FailureDoesNotHideLiveTransferAndQueueFollowsItsDirection()
    {
        var sampler = new TrayActivitySampler();
        var failed = Receive with { State = "Error" };
        var queued = Send with { Id = "c", State = "Queued", Peer = "NET" };
        var other = queued with { Id = "d", Sending = false };
        var view = sampler.Summarize([queued, other, Send, failed], 0);
        Assert.AreEqual(TransferSignal.Failed, view.Signal);
        Assert.AreEqual("10 MB/s · ETA 15s", view.ButtonText);
        Assert.AreEqual("Transfer from laptop failed", view.Lines[0].Title);
        Assert.IsTrue(view.Lines[0].Failed);
        Assert.AreEqual(1, view.Lines[1].Queued);
        Assert.AreEqual(1, view.More);
        Assert.AreEqual("", sampler.Summarize([failed], 500).ButtonText);
        Assert.AreEqual("Transfer failed", sampler.Summarize([], 1000, failedDrop: true).Lines[0].Title);
        Assert.AreSame(TransferActivitySnapshot.Empty, sampler.Summarize([], 1500));
    }

    [TestMethod]
    public void StaleSpeedExpiresAndResumingAfterPauseStartsFresh()
    {
        var sampler = new TrayActivitySampler();
        sampler.Summarize([Send], 0);
        var stalled = sampler.Summarize([Send], 3000);
        Assert.AreEqual("Waiting for data", stalled.ButtonText);
        Assert.AreEqual("", stalled.Lines[0].Eta);
        Assert.AreEqual(TransferSignal.Active, stalled.Signal);
        Assert.AreEqual("10 MB/s", sampler.Summarize([Send with { Bytes = 51 * MB }], 3500).Lines[0].Speed);
        var inactive = sampler.Summarize([Send with { State = "Paused" }, Receive with { State = "Interrupted" }], 4000);
        Assert.AreEqual(TransferSignal.Idle, inactive.Signal);
        Assert.AreEqual("", inactive.ButtonText);
        Assert.IsTrue(inactive.Lines[0].Muted);
        Assert.AreEqual("Waiting for connection", inactive.Lines[1].Status);
        Assert.AreEqual("10 MB/s", sampler.Summarize([Send], 9000).Lines[0].Speed);
    }

    [TestMethod]
    public void CheckingPreparingAndUnknownSpeedsHaveNoInventedEta()
    {
        var sampler = new TrayActivitySampler();
        foreach (var value in new[] { double.NaN, double.PositiveInfinity, -1, 0 })
        {
            var view = sampler.Summarize([Send with { Speed = value }], 0);
            Assert.AreEqual("Estimating…", view.ButtonText);
            Assert.AreEqual("", view.Lines[0].Eta);
        }
        var checking = sampler.Summarize([Receive with { State = "Verifying" }], 500);
        Assert.AreEqual("Verifying…", checking.ButtonText);
        Assert.AreEqual("500 MB transferred", checking.Lines[0].Remaining);
        Assert.AreEqual(100, checking.Lines[0].Percent);
        Assert.AreEqual("", checking.Lines[0].Speed);
        Assert.AreEqual(0, sampler.Summarize([Send with { Length = 0 }], 1000).Lines[0].Percent);
        Assert.AreEqual(99, sampler.Summarize([Send with { Bytes = long.MaxValue - 1, Length = long.MaxValue }], 1500).Lines[0].Percent);
        var preparing = sampler.Summarize([new(null, "laptop", true, "Preparing")], 2000);
        Assert.AreEqual("Preparing…", preparing.ButtonText);
        Assert.AreEqual("", preparing.Lines[0].Remaining);
    }

    [TestMethod]
    public void FinishedCancelledAndHiddenJobsDoNotSignalAndInterruptedIsNotFailure()
    {
        var items = new List<TransferProgress>();
        foreach (var state in new[] { "Completed", "Cancelled", "Skipped" })
            TransferProgress.Add(items, new TransferJob { State = state, Error = "Previous attempt" });
        TransferProgress.Add(items, new TransferJob { State = "Error", Hidden = true });
        TransferProgress.Add(items, new TransferJob { IsDirectory = true });
        Assert.AreEqual(0, items.Count);
        TransferProgress.Add(items, new TransferJob { State = "Waiting", Error = "Offline", Peer = "net" });
        var view = new TrayActivitySampler().Summarize(items, 0);
        Assert.AreEqual("Waiting for connection", view.Lines[0].Status);
        Assert.AreEqual(TransferSignal.Idle, view.Signal);
    }

    [TestMethod]
    public void LegacyFileFailuresAreAcknowledgedOnceAndCancellationIsQuiet()
    {
        using var cancelled = new FileTransferSession("a.txt", 64, false);
        using var failed = new FileTransferSession("b.txt", 64, true) { Peer = "net" };
        var sessions = new ClipboardTransfers();
        var items = new List<TransferProgress>();
        sessions.AddTransfers([cancelled, failed]);
        sessions.ReadProgress(items);
        Assert.AreEqual(2, items.Count);
        cancelled.Cancel();
        cancelled.Fail(new OperationCanceledException());
        failed.Fail(new IOException("Disconnected"));
        foreach (var entry in sessions.Entries.Values) entry.Refresh();
        items.Clear();
        sessions.ReadProgress(items);
        Assert.AreEqual(1, items.Count);
        Assert.AreEqual("Error", items[0].State);
        Assert.AreEqual("net", items[0].Peer);
        sessions.Remember();
        items.Clear();
        sessions.ReadProgress(items);
        Assert.AreEqual(0, items.Count);
    }
}
